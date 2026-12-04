namespace DesktopPet.Core.StateMachine.States;

/// <summary>
/// A committed escape leap over the cursor when cornered against a screen
/// edge with nowhere left to retreat. Reuses the "Walk" clip and the
/// existing (otherwise-unused) jump physics — the renderer already lifts
/// the sprite based on <see cref="Physics.PhysicsBody.Y"/>, so no dedicated
/// jump art is needed.
/// </summary>
public sealed class JumpingState : IPetState
{
    /// <summary>How soon into the jump grounding is allowed to end it — guards against the first tick or a degenerate zero-gravity config finishing it instantly.</summary>
    private const double MinAirborneSeconds = 0.1;

    private double _maxDuration;

    public PetStateId Id => PetStateId.Jumping;
    public int Priority => 55;

    public void Enter(PetContext context, StateParameters parameters)
    {
        _maxDuration = parameters.Duration > 0 ? parameters.Duration : 1.0;

        var direction = parameters.Direction != 0 ? parameters.Direction : context.Body.FacingDirection;
        context.Body.FacingDirection = direction;

        // Instant launch speed rather than easing up to it mid-air — a jump is a committed,
        // decisive leap, not a gradual acceleration, so it should read as one from frame one.
        context.Body.VelocityX = direction * context.Settings.RunSpeed;
        context.Body.DesiredVelocityX = direction * context.Settings.RunSpeed;
        context.Physics.Jump(context.Body);
        context.Particles.EmitSplashBurst(0, 14, 5);
        context.Animation.PlayAuthoritative("Walk");
    }

    public void Update(PetContext context, double deltaSeconds)
    {
    }

    public void Exit(PetContext context)
    {
        // Ambient states never clear DesiredVelocityX (GUIA §5.6); leaving RunSpeed behind here
        // makes the pet keep sprinting after landing.
        context.Body.DesiredVelocityX = 0;
    }

    // Ends the instant it lands rather than on a fixed timer, so the animation never keeps
    // "jumping" after the physics arc has already put it back on the ground (or the reverse —
    // getting cut off mid-air), with a hard cap as a safety net in case grounding never resolves.
    public bool IsFinished(PetContext context) =>
        (context.StateElapsedSeconds >= MinAirborneSeconds && context.Body.IsGrounded) ||
        context.StateElapsedSeconds >= _maxDuration;
}
