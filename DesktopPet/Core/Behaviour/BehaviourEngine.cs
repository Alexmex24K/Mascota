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
/// pet actively flee the cursor once it gets close, freezing in place once
/// the cursor is close enough that fleeing wouldn't help (the corresponding
/// "hide" visual swap itself lives in <see cref="UI.PetCanvas"/>, since
/// it's a hard sprite switch, not a state).
/// </summary>
public sealed class BehaviourEngine : IBehaviourEngine
{
    private static readonly IReadOnlyDictionary<string, PetStateId> NameToState = new Dictionary<string, PetStateId>(StringComparer.OrdinalIgnoreCase)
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

    /// <summary>How close to a wall counts as "already touching it" when deciding whether flee is boxed in.</summary>
    private const double EdgeEpsilon = 2.0;
    private const double JumpDurationSeconds = 1.0;
    private const double DiveDurationSeconds = 1.2;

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

    /// <summary>True while frozen in place for the now-playing bubble, waiting to resume <see cref="_resumeStateId"/>.</summary>
    private bool _pausedForBubble;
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

        if (_wasHiding && !isHidingNow)
        {
            // The cursor just backed off enough to stop hiding — play the emerge clip once
            // before handing control back to whatever's next (flee-continue or idle/walk).
            _wasHiding = false;
            _reactingToProximity = false;
            _hidePeekRemainingSeconds = 0;
            _stateMachine.ForceTransition(PetStateId.Emerging);
            _logger.LogDebug("Cursor backed off — emerging");
            return;
        }

        _wasHiding = isHidingNow;

        if (isHidingNow)
        {
            // Too close to outrun — stop dead and let the render layer swap to the hidden sprite.
            context.Body.DesiredVelocityX = 0;
            _reactingToProximity = true;
            UpdateHidePeek(context, deltaSeconds);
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

            if (_stateMachine.CurrentStateId != PetStateId.Walking)
            {
                _stateMachine.ForceTransition(PetStateId.Walking, new StateParameters { Duration = double.MaxValue, Direction = direction });
                _logger.LogDebug("Cursor nearby: fleeing");
            }

            // Re-aim every tick so it keeps fleeing FROM the cursor's current position, live,
            // rather than committing to whatever direction was away from it when this started.
            context.Body.FacingDirection = direction;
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

    /// <summary>True when fleeing in <paramref name="fleeDirection"/> would immediately run into a screen edge already reached.</summary>
    private static bool IsAtEdge(PetContext context, int fleeDirection)
    {
        var bounds = context.Bounds;
        return fleeDirection < 0
            ? context.Body.X <= bounds.Left + EdgeEpsilon
            : context.Body.X >= bounds.Right - EdgeEpsilon;
    }

    /// <summary>Reacts to a click with a brief idle-variety pose, if nothing higher-priority is in progress.</summary>
    public void NotifyClicked()
    {
        _stateMachine.RequestTransition(PetStateId.IdleAlt, new StateParameters { Duration = 1.0 });
    }

    public void PauseForBubble()
    {
        var current = _stateMachine.CurrentStateId;

        // Only pause the ordinary idle/walk behaviour — never interrupt sleep, an escape
        // maneuver, or an active flee/hide reaction for something as low-stakes as a bubble.
        if (_pausedForBubble || _reactingToProximity || current is not (PetStateId.Idle or PetStateId.IdleAlt or PetStateId.Walking))
        {
            return;
        }

        _pausedForBubble = true;
        _resumeStateId = current;
        _resumeDirection = _stateMachine.Context.Body.FacingDirection;

        // Unbounded duration, the same trick Sleeping/fleeing use — it must never "finish" and
        // let the weighted table quietly reclaim it while paused; only ResumeFromBubble does.
        _stateMachine.ForceTransition(PetStateId.Idle, new StateParameters { Duration = double.MaxValue });
        _logger.LogDebug("Resting for now-playing bubble (was {State})", current);
    }

    public void ResumeFromBubble()
    {
        if (!_pausedForBubble)
        {
            return;
        }

        _pausedForBubble = false;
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
    /// While already hiding, occasionally swaps the depth-indexed submerge frame for the
    /// "peek" pose instead — but only once the cursor has sat still for a while, and never
    /// blended with it, just an alternating hard either/or exactly like flee vs. hide itself.
    /// </summary>
    private void UpdateHidePeek(PetContext context, double deltaSeconds)
    {
        if (context.CursorIdleSeconds < HidePeekIdleThresholdSeconds)
        {
            _hidePeekRemainingSeconds = 0;
            return;
        }

        if (_hidePeekRemainingSeconds > 0)
        {
            _hidePeekRemainingSeconds -= deltaSeconds;
            return;
        }

        _hidePeekCooldownSeconds -= deltaSeconds;
        if (_hidePeekCooldownSeconds <= 0)
        {
            _hidePeekRemainingSeconds = HidePeekMinDurationSeconds + _random.NextDouble() * (HidePeekMaxDurationSeconds - HidePeekMinDurationSeconds);
            _hidePeekCooldownSeconds = HidePeekMinCooldownSeconds + _random.NextDouble() * (HidePeekMaxCooldownSeconds - HidePeekMinCooldownSeconds);
            _logger.LogDebug("Hide-peek: showing peek pose for {Duration:0.0}s", _hidePeekRemainingSeconds);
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
            _logger.LogWarning("Unknown behaviour name '{Name}' in behaviour.json — skipping", chosen.Name);
            return;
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
