namespace DesktopPet.Core.StateMachine.States;

/// <summary>
/// A committed escape dash past the cursor while hidden, when cornered
/// against a screen edge with nowhere left to retreat. Purely horizontal —
/// no jump — the render layer (<see cref="UI.PetCanvas"/>) is what actually
/// hard-switches the drawn sprite to the submerged frame while this state
/// is active, the same way it does for the passive cursor-proximity hide.
/// </summary>
public sealed class DivingState : IPetState
{
    private double _duration;

    public PetStateId Id => PetStateId.Diving;
    public int Priority => 55;

    public void Enter(PetContext context, StateParameters parameters)
    {
        _duration = parameters.Duration > 0 ? parameters.Duration : 1.2;

        var direction = parameters.Direction != 0 ? parameters.Direction : context.Body.FacingDirection;
        context.Body.FacingDirection = direction;
        context.Body.DesiredVelocityX = direction * context.Settings.RunSpeed;
        context.Animation.PlayAuthoritative("Submerge");
    }

    public void Update(PetContext context, double deltaSeconds)
    {
    }

    public void Exit(PetContext context)
    {
        context.Body.DesiredVelocityX = 0;
    }

    public bool IsFinished(PetContext context) => context.StateElapsedSeconds >= _duration;
}
