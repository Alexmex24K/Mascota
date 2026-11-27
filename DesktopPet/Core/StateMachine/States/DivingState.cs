namespace DesktopPet.Core.StateMachine.States;

/// <summary>
/// A committed escape dash past the cursor while hidden, when cornered
/// against a screen edge with nowhere left to retreat. Purely horizontal —
/// no jump — plays "Submerge" already at its held, fully-hidden last frame
/// for the whole dash, the same clip <see cref="HidingState"/> uses for the
/// passive cursor-proximity hide.
/// </summary>
public sealed class DivingState : IPetState
{
    private double _duration;
    private double _bubbleCooldown;

    public PetStateId Id => PetStateId.Diving;
    public int Priority => 55;

    public void Enter(PetContext context, StateParameters parameters)
    {
        _duration = parameters.Duration > 0 ? parameters.Duration : 1.2;
        _bubbleCooldown = 0.15;

        var direction = parameters.Direction != 0 ? parameters.Direction : context.Body.FacingDirection;
        context.Body.FacingDirection = direction;
        context.Body.DesiredVelocityX = direction * context.Settings.RunSpeed;
        context.Particles.EmitSplashBurst(0, 14, 8);

        // Already fully hidden the instant the dash starts (it's only entered once the cursor
        // was already within hideDistance) — jump straight to Submerge's held last frame rather
        // than playing the gradual descent, which would look like it surfaces mid-dash.
        context.Animation.PlayAuthoritativeAtEnd("Submerge");
    }

    public void Update(PetContext context, double deltaSeconds)
    {
        _bubbleCooldown -= deltaSeconds;
        if (_bubbleCooldown <= 0)
        {
            context.Particles.EmitBubble(-context.Body.FacingDirection * 8, 12);
            _bubbleCooldown = 0.14;
        }
    }

    public void Exit(PetContext context)
    {
        context.Body.DesiredVelocityX = 0;
    }

    public bool IsFinished(PetContext context) => context.StateElapsedSeconds >= _duration;
}
