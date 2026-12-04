using System;
using System.Collections.Generic;
using System.Linq;
using DesktopPet.Core.Configuration;
using DesktopPet.Core.StateMachine;
using DesktopPet.Helpers;
using Microsoft.Extensions.Logging;

namespace DesktopPet.Core.Behaviour;

/// <summary>
/// The autonomous decision-maker: picks the next action from a weighted,
/// cooldown-gated table whenever the current one finishes, forces sleep on
/// prolonged mouse inactivity, and — taking priority over both — makes the
/// pet actively flee the cursor once it gets close, force-transitioning to
/// <see cref="PetStateId.Hiding"/> once the cursor is close enough (inside
/// the fixed hitbox) that fleeing wouldn't help.
/// </summary>
public sealed class BehaviourEngine : IBehaviourEngine
{
    /// <summary>
    /// The only behaviour names behaviour.json may use. Public because ConfigValidator checks
    /// the table against it at load time — a second copy of this list somewhere else is exactly
    /// the kind of thing that drifts.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, PetStateId> NameToState = new Dictionary<string, PetStateId>(StringComparer.OrdinalIgnoreCase)
    {
        ["Idle"] = PetStateId.Idle,
        ["IdleAlt"] = PetStateId.IdleAlt,
        ["Walk"] = PetStateId.Walking,
    };

    /// <summary>The cursor must have been within hideDistance and motionless this long before a peek is even eligible.</summary>
    private const double HidePeekIdleThresholdSeconds = 2.0;
    private const double HidePeekMinCooldownSeconds = 3.0;
    private const double HidePeekMaxCooldownSeconds = 6.0;
    private const double HidePeekMinDurationSeconds = 1.2;
    private const double HidePeekMaxDurationSeconds = 2.5;

    /// <summary>
    /// How long it will sit perfectly still with the cursor parked on top before giving up on
    /// waiting it out and creeping away instead. Counts real time hidden, not motionless-cursor
    /// time like the peek does — being jostled is more reason to leave, not less.
    /// </summary>
    private const double HideSneakDelaySeconds = 4.0;

    /// <summary>Fraction of walk speed used while submerged and slipping away. It's sneaking, not bolting.</summary>
    private const double HideSneakSpeedFactor = 0.4;

    /// <summary>
    /// How long the real cursor must sit perfectly still before it stops counting as a threat at
    /// all. An abandoned pointer is furniture, not a hand: without this, one left parked on the
    /// pet's route pins it there for as long as the machine is on. Well under the sleep timer, so
    /// a forgotten cursor becomes scenery long before the pet nods off beside it.
    /// </summary>
    private const double CursorIgnoredAfterIdleSeconds = 5.0;

    /// <summary>
    /// While running from the cursor the pet stops every so often to turn and look at what it is
    /// running from, then carries on. Short enough that the glance reads as checking over its
    /// shoulder rather than giving up, and it never abandons the escape: the run resumes on its
    /// own and only leaving the flee radius ends it.
    /// </summary>
    private const double FleeGlanceMinCooldownSeconds = 1.1;
    private const double FleeGlanceMaxCooldownSeconds = 2.6;
    private const double FleeGlanceMinDurationSeconds = 0.35;
    private const double FleeGlanceMaxDurationSeconds = 0.8;

    /// <summary>How close to a wall counts as "already touching it" when deciding whether flee is boxed in.</summary>
    private const double EdgeEpsilon = 2.0;
    private const double JumpDurationSeconds = 1.0;
    private const double DiveDurationSeconds = 1.2;

    /// <summary>Distance before an open monitor seam at which the pet launches a parabolic jump onto the neighboring screen.</summary>
    private const double SeamJumpTriggerDistance = 28.0;
    private const double SeamJumpCooldownSeconds = 1.2;
    private const double SeamJumpMaxDurationSeconds = 1.4;

    private readonly PetStateMachine _stateMachine;
    private readonly IConfigurationService _config;
    private readonly Random _random;
    private readonly ILogger<BehaviourEngine> _logger;
    private readonly CooldownTracker _cooldowns = new();

    /// <summary>True while proximity (flee or hide) is overriding the normal weighted behaviour.</summary>
    private bool _reactingToProximity;

    /// <summary>Whether the cursor was within hideDistance as of the previous tick, to detect the "just backed off" edge.</summary>
    private bool _wasHiding;

    private double _hidePeekCooldownSeconds = HidePeekMinCooldownSeconds;
    private double _hidePeekRemainingSeconds;

    /// <summary>Unbroken seconds spent submerged under the cursor, counting toward <see cref="HideSneakDelaySeconds"/>.</summary>
    private double _hiddenSeconds;

    /// <summary>True once it has stopped waiting the cursor out and started creeping clear of it.</summary>
    private bool _isSneakingAway;

    private double _fleeGlanceCooldownSeconds = FleeGlanceMinCooldownSeconds;
    private double _fleeGlanceRemainingSeconds;
    private double _seamJumpCooldownSeconds;

    /// <summary>Reference count of active speech bubbles holding the pet still, waiting to resume <see cref="_resumeStateId"/>.</summary>
    private int _bubblePauseCount;
    private PetStateId? _resumeStateId;
    private int _resumeDirection;

    public bool IsHidePeeking => _hidePeekRemainingSeconds > 0;

    public BehaviourEngine(PetStateMachine stateMachine, IConfigurationService config, Random random, ILogger<BehaviourEngine> logger)
    {
        _stateMachine = stateMachine;
        _config = config;
        _random = random;
        _logger = logger;
        _stateMachine.StateFinished += OnStateFinished;
    }

    public void Update(double deltaSeconds)
    {
        _cooldowns.Tick(deltaSeconds);
        if (_seamJumpCooldownSeconds > 0)
        {
            _seamJumpCooldownSeconds = Math.Max(0, _seamJumpCooldownSeconds - deltaSeconds);
        }

        // A trip to the house outranks everything this engine does — not the sleep timer, not
        // fleeing the cursor, not the weighted table. It's a user instruction rather than a mood,
        // and MainWindow is the only thing that ends it.
        if (_stateMachine.CurrentStateId == PetStateId.GoingHome)
        {
            _reactingToProximity = false;
            return;
        }

        var context = _stateMachine.Context;
        var inactivityThreshold = _config.Settings.InactivitySleepSeconds;

        if (_stateMachine.CurrentStateId == PetStateId.Sleeping)
        {
            // Any real mouse movement resets CursorIdleSeconds to 0 the same tick, so this wakes it immediately.
            if (context.CursorIdleSeconds < inactivityThreshold)
            {
                _stateMachine.ForceTransition(PetStateId.Idle, new StateParameters { Duration = 3 });
                _logger.LogInformation("Woke up: mouse moved");
            }

            return;
        }

        if (context.CursorIdleSeconds >= inactivityThreshold)
        {
            _reactingToProximity = false;
            _stateMachine.ForceTransition(PetStateId.Sleeping, new StateParameters { Duration = double.MaxValue });
            _logger.LogInformation("Falling asleep after {Seconds:0}s of mouse inactivity", context.CursorIdleSeconds);
            return;
        }

        var cursor = context.Cursor;

        // Once the pointer has gone still long enough, blank out its proximity flags rather than
        // special-casing each reaction: from here down the whole engine — flee, hide, cornered,
        // the sneak's "am I clear yet" test — simply sees a cursor that isn't nearby, and the
        // existing exits unwind on their own. Any real movement restores it on the very next tick.
        if (context.CursorIdleSeconds >= CursorIgnoredAfterIdleSeconds)
        {
            cursor = cursor with { IsWithinFleeRange = false, IsWithinHideRange = false };
        }

        var isHidingNow = cursor.IsWithinHideRange;

        // Committed maneuvers — a jump/dive already has its landing direction and speed set
        // at entry; let them play out untouched rather than re-evaluating proximity mid-flight.
        if (_stateMachine.CurrentStateId is PetStateId.Emerging or PetStateId.Jumping or PetStateId.Diving)
        {
            return;
        }

        if (_stateMachine.CurrentStateId == PetStateId.Cornered)
        {
            UpdateCornered(context, cursor);
            return;
        }

        // Once it has committed to slipping out from under the cursor it stays submerged until
        // it is genuinely clear, not merely outside the hitbox — otherwise the cursor need only
        // follow it a few pixels to make it surface again, and the escape could never finish.
        // Gated on actually being in Hiding so the claim dies with the state if anything else
        // (sleep, the house, the bubble) takes over in the meantime.
        var isCurrentlyHiding = _stateMachine.CurrentStateId == PetStateId.Hiding;
        var stayHidden = isHidingNow || (isCurrentlyHiding && _isSneakingAway && cursor.IsWithinFleeRange);

        if (_wasHiding && !stayHidden)
        {
            // Out of reach at last — play the emerge clip once before handing control back to
            // whatever's next (flee-continue or idle/walk).
            _wasHiding = false;
            _reactingToProximity = false;
            _hidePeekRemainingSeconds = 0;
            _hiddenSeconds = 0;
            _isSneakingAway = false;

            // The sneak is the only thing here that leaves a standing velocity behind, and
            // neither Emerging nor the ambient states it hands off to ever clear one — without
            // this the pet keeps gliding at creep speed indefinitely after surfacing.
            context.Body.DesiredVelocityX = 0;

            _stateMachine.ForceTransition(PetStateId.Emerging);
            _logger.LogDebug("Clear of the cursor — emerging");
            return;
        }

        _wasHiding = stayHidden;

        if (stayHidden)
        {
            _reactingToProximity = true;

            if (!isCurrentlyHiding)
            {
                _stateMachine.ForceTransition(PetStateId.Hiding, new StateParameters { Duration = double.MaxValue });
                _hiddenSeconds = 0;
                _isSneakingAway = false;
                ResetFleeGlance();
                _logger.LogDebug("Cursor on top of it — hiding");
            }

            UpdateHiddenEscape(context, cursor, deltaSeconds);
            return;
        }

        if (TryJumpAcrossMonitorSeam(context))
        {
            return;
        }

        if (cursor.IsWithinFleeRange)
        {
            var direction = cursor.X >= context.Body.X ? -1 : 1;

            if (IsAtEdge(context, direction))
            {
                // Backed against the wall it would need to flee into — stop, turn to face the
                // cursor, and wait instead of vibrating uselessly against the screen edge.
                context.Body.DesiredVelocityX = 0;
                context.Body.FacingDirection = -direction;
                _reactingToProximity = true;
                _stateMachine.ForceTransition(PetStateId.Cornered);
                _logger.LogDebug("Cornered at screen edge — watching");
                return;
            }

            _reactingToProximity = true;
            UpdateFlee(context, direction, deltaSeconds);
            return;
        }

        if (_reactingToProximity)
        {
            // The cursor backed off — hand control back to ordinary autonomous behaviour.
            // Forced, because the fleeing Walking state was itself force-entered with an
            // unbounded duration, so it never satisfies RequestTransition's "current state
            // finished" check — a lower-priority pick (Idle/IdleAlt) would otherwise be
            // silently blocked and leave the pet walking in a straight line forever.
            _reactingToProximity = false;
            ResetFleeGlance();
            ChooseNextBehaviour(force: true);
        }
    }

    /// <summary>
    /// While cornered: keep facing the cursor and wait. Backs off to normal behaviour once the
    /// cursor leaves fleeDistance, or commits to a jump-over/dive-under escape once it closes
    /// all the way to hideDistance — there's nowhere left to retreat, so freezing/hiding in
    /// place (what normally happens at hideDistance) would just leave it trapped.
    /// </summary>
    private void UpdateCornered(PetContext context, CursorSnapshot cursor)
    {
        if (!cursor.IsWithinFleeRange)
        {
            _reactingToProximity = false;
            ChooseNextBehaviour(force: true);
            return;
        }

        var towardCursor = cursor.X >= context.Body.X ? 1 : -1;
        context.Body.FacingDirection = towardCursor;

        if (!cursor.IsWithinHideRange)
        {
            return;
        }

        _reactingToProximity = false;

        if (_random.Next(2) == 0)
        {
            _stateMachine.ForceTransition(PetStateId.Jumping, new StateParameters { Duration = JumpDurationSeconds, Direction = towardCursor });
            _logger.LogDebug("Cornered — jumping over the cursor");
        }
        else
        {
            _stateMachine.ForceTransition(PetStateId.Diving, new StateParameters { Duration = DiveDurationSeconds, Direction = towardCursor });
            _logger.LogDebug("Cornered — diving under the cursor");
        }
    }

    /// <summary>
    /// When the pet is allowed to roam across monitors ("All screens") and walks right up to an
    /// open vertical seam joining another display, launch a parabolic leap over the border onto
    /// the neighboring screen instead of simply sliding flat across it.
    /// </summary>
    private bool TryJumpAcrossMonitorSeam(PetContext context)
    {
        if (_seamJumpCooldownSeconds > 0 ||
            _stateMachine.CurrentStateId != PetStateId.Walking ||
            !context.Body.IsGrounded)
        {
            return false;
        }

        var bounds = context.Bounds;
        var direction = 0;

        if (!bounds.HasRightWall &&
            context.Body.VelocityX > 5.0 &&
            context.Body.X >= bounds.Right - SeamJumpTriggerDistance)
        {
            direction = 1;
        }
        else if (!bounds.HasLeftWall &&
                 context.Body.VelocityX < -5.0 &&
                 context.Body.X <= bounds.Left + SeamJumpTriggerDistance)
        {
            direction = -1;
        }

        if (direction == 0)
        {
            return false;
        }

        _seamJumpCooldownSeconds = SeamJumpCooldownSeconds;
        _stateMachine.ForceTransition(
            PetStateId.Jumping,
            new StateParameters { Duration = SeamJumpMaxDurationSeconds, Direction = direction });
        _logger.LogDebug("Leaping across monitor seam ({Direction})", direction > 0 ? "right" : "left");
        return true;
    }

    /// <summary>True when fleeing in <paramref name="fleeDirection"/> would immediately run into a hard outer screen edge.</summary>
    private static bool IsAtEdge(PetContext context, int fleeDirection)
    {
        var bounds = context.Bounds;
        return fleeDirection < 0
            ? bounds.HasLeftWall && context.Body.X <= bounds.Left + EdgeEpsilon
            : bounds.HasRightWall && context.Body.X >= bounds.Right - EdgeEpsilon;
    }

    /// <summary>Reacts to a click with a brief idle-variety pose, if nothing higher-priority is in progress.</summary>
    public void NotifyClicked()
    {
        _stateMachine.RequestTransition(PetStateId.IdleAlt, new StateParameters { Duration = 1.0 });
    }

    public void PauseForBubble()
    {
        if (_bubblePauseCount > 0)
        {
            _bubblePauseCount++;
            return;
        }

        var current = _stateMachine.CurrentStateId;

        // Only pause the ordinary idle/walk behaviour — never interrupt sleep, an escape
        // maneuver, or an active flee/hide reaction for something as low-stakes as a bubble.
        if (_reactingToProximity || current is not (PetStateId.Idle or PetStateId.IdleAlt or PetStateId.Walking))
        {
            return;
        }

        _bubblePauseCount = 1;
        _resumeStateId = current;
        _resumeDirection = _stateMachine.Context.Body.FacingDirection;

        // Unbounded duration, the same trick Sleeping/fleeing use — it must never "finish" and
        // let the weighted table quietly reclaim it while paused; only ResumeFromBubble does.
        _stateMachine.ForceTransition(PetStateId.Idle, new StateParameters { Duration = double.MaxValue });
        _logger.LogDebug("Resting for bubble (was {State})", current);
    }

    public void ResumeFromBubble()
    {
        if (_bubblePauseCount <= 0)
        {
            return;
        }

        _bubblePauseCount--;
        if (_bubblePauseCount > 0)
        {
            return;
        }

        var resumeStateId = _resumeStateId;
        _resumeStateId = null;

        // Something more important already took over while the bubble was up (sleep, a
        // proximity reaction) — leave it alone rather than yanking control back.
        if (_stateMachine.CurrentStateId != PetStateId.Idle || _reactingToProximity)
        {
            return;
        }

        if (resumeStateId == PetStateId.Walking)
        {
            _stateMachine.ForceTransition(PetStateId.Walking, new StateParameters { Duration = 4.0, Direction = _resumeDirection });
            _logger.LogDebug("Bubble retracted — resuming walk");
        }
        else
        {
            ChooseNextBehaviour(force: true);
            _logger.LogDebug("Bubble retracted — resuming autonomous behaviour");
        }
    }

    /// <summary>
    /// Running from the cursor, interrupted now and then by a glance back at it. The escape is
    /// only ever ended by leaving the flee radius — the glance is a pause inside the run, not an
    /// alternative to it, so the pet always ends up outside the perimeter however often it stops.
    /// </summary>
    private void UpdateFlee(PetContext context, int fleeDirection, double deltaSeconds)
    {
        if (_fleeGlanceRemainingSeconds > 0)
        {
            _fleeGlanceRemainingSeconds -= deltaSeconds;

            if (_fleeGlanceRemainingSeconds > 0)
            {
                // Planted, facing whatever it is backing away from. Idle rather than Walking:
                // the walk clip would keep its tentacles pumping while the body sits still.
                context.Body.DesiredVelocityX = 0;
                context.Body.FacingDirection = -fleeDirection;

                if (_stateMachine.CurrentStateId != PetStateId.Idle)
                {
                    _stateMachine.ForceTransition(PetStateId.Idle, new StateParameters { Duration = double.MaxValue });
                }

                return;
            }

            _fleeGlanceCooldownSeconds = FleeGlanceMinCooldownSeconds
                + _random.NextDouble() * (FleeGlanceMaxCooldownSeconds - FleeGlanceMinCooldownSeconds);
        }

        if (_stateMachine.CurrentStateId != PetStateId.Walking)
        {
            _stateMachine.ForceTransition(PetStateId.Walking, new StateParameters { Duration = double.MaxValue, Direction = fleeDirection });
            _logger.LogDebug("Cursor nearby: fleeing");
        }

        // Re-aim every tick so it keeps fleeing FROM the cursor's current position, live,
        // rather than committing to whatever direction was away from it when this started.
        context.Body.FacingDirection = fleeDirection;

        _fleeGlanceCooldownSeconds -= deltaSeconds;
        if (_fleeGlanceCooldownSeconds <= 0)
        {
            _fleeGlanceRemainingSeconds = FleeGlanceMinDurationSeconds
                + _random.NextDouble() * (FleeGlanceMaxDurationSeconds - FleeGlanceMinDurationSeconds);
            _logger.LogDebug("Fleeing — glancing back for {Duration:0.0}s", _fleeGlanceRemainingSeconds);
        }
    }

    /// <summary>Clears the glance timers so the next escape starts running rather than mid-pause.</summary>
    private void ResetFleeGlance()
    {
        _fleeGlanceRemainingSeconds = 0;
        _fleeGlanceCooldownSeconds = FleeGlanceMinCooldownSeconds
            + _random.NextDouble() * (FleeGlanceMaxCooldownSeconds - FleeGlanceMinCooldownSeconds);
    }

    /// <summary>
    /// Everything the pet does while submerged with the cursor on top of it. It sits perfectly
    /// still at first, on the theory that whatever is up there will lose interest — and once
    /// <see cref="HideSneakDelaySeconds"/> proves otherwise, it starts creeping out from under it
    /// instead, still submerged, stopping every so often to surface just far enough to look back
    /// at what is chasing it. Movement and peeking deliberately never overlap: a peek that slid
    /// sideways would read as drifting rather than as stopping to check.
    /// </summary>
    private void UpdateHiddenEscape(PetContext context, CursorSnapshot cursor, double deltaSeconds)
    {
        _hiddenSeconds += deltaSeconds;

        if (!_isSneakingAway && _hiddenSeconds >= HideSneakDelaySeconds)
        {
            _isSneakingAway = true;
            _logger.LogDebug("Camped on for {Seconds:0.0}s — creeping out from under the cursor", _hiddenSeconds);
        }

        UpdateHidePeek(context, cursor, deltaSeconds);

        if (!_isSneakingAway || _hidePeekRemainingSeconds > 0)
        {
            // Either still waiting it out, or currently surfaced looking back — both stand still.
            context.Body.DesiredVelocityX = 0;
            return;
        }

        var direction = context.Body.X >= cursor.X ? 1 : -1;

        if (IsAtEdge(context, direction))
        {
            // Pinned against the wall it would have to escape through. Sitting tight beats
            // letting the wall bounce flip it back underneath the cursor.
            context.Body.DesiredVelocityX = 0;
            return;
        }

        context.Body.FacingDirection = direction;
        context.Body.DesiredVelocityX = direction * context.Settings.WalkSpeed * HideSneakSpeedFactor;
    }

    /// <summary>
    /// While already hiding, occasionally swaps the animation controller's active clip from the
    /// held "Submerge" end frame to "HidePeek" instead — but only once the cursor has sat still
    /// for a while, and always a hard either/or, never blended, exactly like flee vs. hide itself.
    /// The peek turns to face the cursor, since the whole point of surfacing is to check on it.
    /// Jumps straight back to Submerge's held last frame when the peek ends (or the cursor moves
    /// again mid-peek) rather than replaying the whole submerge descent.
    /// </summary>
    private void UpdateHidePeek(PetContext context, CursorSnapshot cursor, double deltaSeconds)
    {
        if (context.CursorIdleSeconds < HidePeekIdleThresholdSeconds)
        {
            if (_hidePeekRemainingSeconds > 0)
            {
                _hidePeekRemainingSeconds = 0;
                context.Animation.PlayAuthoritativeAtEnd("Submerge");
            }

            return;
        }

        if (_hidePeekRemainingSeconds > 0)
        {
            _hidePeekRemainingSeconds -= deltaSeconds;
            if (_hidePeekRemainingSeconds <= 0)
            {
                context.Animation.PlayAuthoritativeAtEnd("Submerge");
            }

            return;
        }

        _hidePeekCooldownSeconds -= deltaSeconds;
        if (_hidePeekCooldownSeconds <= 0)
        {
            _hidePeekRemainingSeconds = HidePeekMinDurationSeconds + _random.NextDouble() * (HidePeekMaxDurationSeconds - HidePeekMinDurationSeconds);
            _hidePeekCooldownSeconds = HidePeekMinCooldownSeconds + _random.NextDouble() * (HidePeekMaxCooldownSeconds - HidePeekMinCooldownSeconds);
            context.Body.FacingDirection = cursor.X >= context.Body.X ? 1 : -1;
            context.Animation.PlayAuthoritative("HidePeek");
            _logger.LogDebug("Hide-peek: looking back at the cursor for {Duration:0.0}s", _hidePeekRemainingSeconds);
        }
    }

    private void OnStateFinished(PetStateId finishedId)
    {
        if (finishedId == PetStateId.Diving)
        {
            // Surface on the far side of the cursor before resuming normal behaviour.
            _stateMachine.ForceTransition(PetStateId.Emerging);
            return;
        }

        if (finishedId == PetStateId.Jumping)
        {
            // A seam jump launched mid-chase left _reactingToProximity true; ignoring this finish
            // event trapped the pet in Jumping forever (Update returns early while Jumping)
            // sprinting at RunSpeed across the new monitor. Always exit Jumping on landing — if
            // the cursor is still nearby, the next tick re-engages fleeing cleanly.
            _reactingToProximity = false;
            ResetFleeGlance();
            ChooseNextBehaviour(force: true);
            return;
        }

        if (_reactingToProximity)
        {
            // Fleeing/hiding runs with an unbounded duration and is only ever exited by the
            // proximity check above, never by "finishing" — ignore stray finish notifications.
            return;
        }

        ChooseNextBehaviour();
    }

    private void ChooseNextBehaviour(bool force = false)
    {
        var all = _config.Behaviour.Behaviours;
        var candidates = all.Where(b => _cooldowns.IsReady(b.Name)).ToList();
        if (candidates.Count == 0)
        {
            // Everything is cooling down at once — better to repeat something than to freeze.
            candidates = all;
        }

        var chosen = WeightedRandomPicker.Pick(candidates, _random);
        if (chosen is null)
        {
            if (force)
            {
                _stateMachine.ForceTransition(PetStateId.Idle, new StateParameters { Duration = 3 });
            }
            else
            {
                _stateMachine.RequestTransition(PetStateId.Idle, new StateParameters { Duration = 3 });
            }

            return;
        }

        if (!NameToState.TryGetValue(chosen.Name, out var stateId))
        {
            // ConfigValidator drops these rows at load time, so getting here means something
            // put one back at runtime. Returning would be fatal in a quiet way: the caller has
            // already consumed the "behaviour finished" notification, so nothing would ever ask
            // again and the pet would stand still for the rest of the session. Fall through to
            // a normal Idle instead.
            _logger.LogWarning("Unknown behaviour name '{Name}' in behaviour.json — idling instead", chosen.Name);
            stateId = PetStateId.Idle;
        }

        _cooldowns.Start(chosen.Name, chosen.CooldownSeconds);

        var duration = chosen.MinDurationSeconds + _random.NextDouble() * Math.Max(0, chosen.MaxDurationSeconds - chosen.MinDurationSeconds);
        var direction = _random.Next(2) == 0 ? -1 : 1;
        var parameters = new StateParameters { Duration = duration, Direction = direction };

        if (force)
        {
            _stateMachine.ForceTransition(stateId, parameters);
            _logger.LogInformation("Behaviour selected: {Name} ({Duration:0.0}s)", chosen.Name, duration);
        }
        else if (_stateMachine.RequestTransition(stateId, parameters))
        {
            _logger.LogInformation("Behaviour selected: {Name} ({Duration:0.0}s)", chosen.Name, duration);
        }
    }
}
