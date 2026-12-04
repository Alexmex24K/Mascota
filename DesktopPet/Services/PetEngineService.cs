using System;
using DesktopPet.Core.Animation;
using DesktopPet.Core.Behaviour;
using DesktopPet.Core.Configuration;
using DesktopPet.Core.Input;
using DesktopPet.Core.Particles;
using DesktopPet.Core.Physics;
using DesktopPet.Core.StateMachine;
using Microsoft.Extensions.Logging;

namespace DesktopPet.Services;

/// <summary>
/// The single per-frame orchestrator: reads the cursor, resolves the
/// current screen's bounds, steps physics, updates the state machine,
/// behaviour engine, animation controller and particle system, in that
/// order, exactly once per tick. The UI layer only ever calls <see cref="Tick"/>
/// and then reads state back out for rendering — it contains no simulation
/// logic of its own.
/// </summary>
public sealed class PetEngineService
{
    private readonly IPhysicsSimulator _physics;
    private readonly IBehaviourEngine _behaviour;
    private readonly ICursorTracker _cursorTracker;
    private readonly IScreenBoundsProvider _boundsProvider;
    private readonly IConfigurationService _config;
    private readonly LivingMotionAnimator _livingMotion;
    private readonly ILogger<PetEngineService> _logger;

    public PhysicsBody Body { get; }
    public IAnimationController Animation { get; }
    public IParticleSystem Particles { get; }
    public PetStateMachine StateMachine { get; }
    public IBehaviourEngine Behaviour { get; }
    public PhysicsBounds CurrentBounds { get; private set; }
    public LivingMotionSample LivingMotion { get; private set; }

    private (double X, double Y)? _lastCursorPos;
    private double _cursorIdleSeconds;

    /// <summary>Pixels of cursor movement below which the mouse is considered "still" for the inactivity timer, to absorb sensor jitter.</summary>
    private const double CursorStillThreshold = 1.5;

    /// <summary>
    /// Half-width/half-height of the fixed hide hitbox, in on-screen pixels — the Idle clip's
    /// own frame size at the current sprite scale, computed once at startup rather than off
    /// whatever clip happens to be playing, so the box never changes shape while hiding/diving
    /// shrink or hide the visible sprite. Constant for the app's whole lifetime (sprite scale
    /// and the Idle clip's frame size are both fixed at load time).
    /// </summary>
    private readonly double _hideBoxHalfWidth;
    private readonly double _hideBoxHalfHeight;

    public PetEngineService(
        PhysicsBody body,
        IAnimationController animation,
        IParticleSystem particles,
        PetStateMachine stateMachine,
        IPhysicsSimulator physics,
        IBehaviourEngine behaviour,
        ICursorTracker cursorTracker,
        IScreenBoundsProvider boundsProvider,
        IConfigurationService config,
        LivingMotionAnimator livingMotion,
        SpriteAtlas atlas,
        ILogger<PetEngineService> logger)
    {
        Body = body;
        Animation = animation;
        Particles = particles;
        StateMachine = stateMachine;
        Behaviour = behaviour;
        _physics = physics;
        _behaviour = behaviour;
        _cursorTracker = cursorTracker;
        _boundsProvider = boundsProvider;
        _config = config;
        _livingMotion = livingMotion;
        _logger = logger;

        var idleFrame = atlas.GetClip("Idle").FrameRects[0];
        var scale = config.Settings.SpriteScale;
        _hideBoxHalfWidth = idleFrame.Width * scale / 2.0;
        _hideBoxHalfHeight = idleFrame.Height * scale / 2.0;
    }

    public void Initialize(double startX, double startY)
    {
        Body.X = startX;
        Body.Y = startY;
        CurrentBounds = _boundsProvider.GetBounds(startX, startY);
        StateMachine.Context.Bounds = CurrentBounds;
        _logger.LogInformation("Pet engine initialized at ({X}, {Y})", startX, startY);
    }

    public void Tick(double deltaSeconds)
    {
        CurrentBounds = _boundsProvider.GetBounds(Body.X, Body.Y);
        StateMachine.Context.Bounds = CurrentBounds;

        var (cursorX, cursorY) = _cursorTracker.GetCursorPosition();
        var settings = _config.Settings;

        // Body.Y is the feet/ground point, so measuring proximity straight off it means the
        // cursor has to be almost on the tentacles before flee/hide ever triggers. Lifting the
        // reference point a little puts it closer to the body, so getting near the character in
        // general is what matters, not specifically brushing its very bottom edge.
        var anchorY = Body.Y - settings.ProximityAnchorLift;
        var dx = cursorX - Body.X;
        var dy = cursorY - anchorY;
        var distance = Math.Sqrt(dx * dx + dy * dy);

        // Hiding uses a fixed rectangular hitbox (the Idle sprite's own footprint) instead of a
        // radius, so it never changes shape as the visible sprite shrinks/hides during Hiding or
        // Diving — flee keeps its wider circular radius, since it needs to notice the cursor
        // approaching from any direction well before it reaches the body.
        var isWithinHideRange = Math.Abs(dx) <= _hideBoxHalfWidth && Math.Abs(dy) <= _hideBoxHalfHeight;
        StateMachine.Context.Cursor = new CursorSnapshot(cursorX, cursorY, distance, distance <= settings.FleeDistance, isWithinHideRange);

        if (_lastCursorPos is { } last && Math.Abs(cursorX - last.X) < CursorStillThreshold && Math.Abs(cursorY - last.Y) < CursorStillThreshold)
        {
            _cursorIdleSeconds += deltaSeconds;
        }
        else
        {
            _cursorIdleSeconds = 0;
        }

        _lastCursorPos = (cursorX, cursorY);
        StateMachine.Context.CursorIdleSeconds = _cursorIdleSeconds;

        _physics.Step(Body, CurrentBounds, deltaSeconds);
        StateMachine.Update(deltaSeconds);
        _behaviour.Update(deltaSeconds);
        Animation.Update(deltaSeconds);
        Particles.Update(deltaSeconds);
        LivingMotion = _livingMotion.Sample(deltaSeconds, StateMachine.CurrentStateId);
    }

    public void NotifyClicked() => _behaviour.NotifyClicked();

    /// <summary>Moves the pet onto the center ground line of <paramref name="bounds"/> when the user assigns it to a specific monitor.</summary>
    public void MoveToBounds(PhysicsBounds bounds)
    {
        if (Body.X >= bounds.Left && Body.X <= bounds.Right)
        {
            return;
        }

        Body.X = (bounds.Left + bounds.Right) / 2.0;
        Body.Y = bounds.GroundY - _config.Settings.GroundOffset;
        Body.VelocityX = 0;
        Body.VelocityY = 0;
        Body.DesiredVelocityX = 0;
        Body.IsGrounded = true;
        CurrentBounds = bounds;
        StateMachine.Context.Bounds = bounds;
        _logger.LogInformation("Moved pet onto assigned monitor at ({X:0}, {Y:0})", Body.X, Body.Y);
    }
}
