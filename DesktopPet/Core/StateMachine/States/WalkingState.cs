namespace DesktopPet.Core.StateMachine.States;

/// <summary>
/// Directed locomotion. The single "Walk" clip is direction-agnostic — the
/// renderer mirrors it horizontally based on <see cref="Physics.PhysicsBody.FacingDirection"/>,
/// which a screen-edge bounce flips automatically, so turning around never
/// requires swapping animation clips.
/// </summary>
public sealed class WalkingState : IPetState
{
    private double _duration;

    public PetStateId Id => PetStateId.Walking;
    public int Priority => 50;

    public void Enter(PetContext context, StateParameters parameters)
    {
        _duration = parameters.Duration > 0 ? parameters.Duration : 3.0;

        var direction = parameters.Direction != 0 ? parameters.Direction : context.Body.FacingDirection;
        context.Body.FacingDirection = direction;
        context.Body.DesiredVelocityX = direction * context.Settings.WalkSpeed;
        context.Animation.PlayAuthoritative("Walk");
    }

    public void Update(PetContext context, double deltaSeconds)
    {
        context.Body.DesiredVelocityX = context.Body.FacingDirection * context.Settings.WalkSpeed;
    }

    public void Exit(PetContext context)
    {
        context.Body.DesiredVelocityX = 0;
    }

    public bool IsFinished(PetContext context) => context.StateElapsedSeconds >= _duration;
}
