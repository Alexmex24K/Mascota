namespace DesktopPet.Core.StateMachine.States;

/// <summary>
/// Backed against a screen edge with the cursor still nearby and nowhere left
/// to retreat: stopped, resting, facing the cursor. Never finishes on its
/// own — <see cref="Behaviour.BehaviourEngine"/> is the only thing that ever
/// leaves it, either handing back to normal behaviour once the cursor backs
/// off, or forcing a <see cref="PetStateId.Jumping"/>/<see cref="PetStateId.Diving"/>
/// escape once it closes in.
/// </summary>
public sealed class CorneredState : IPetState
{
    public PetStateId Id => PetStateId.Cornered;
    public int Priority => 52;

    public void Enter(PetContext context, StateParameters parameters)
    {
        context.Body.DesiredVelocityX = 0;
        context.Animation.PlayAuthoritative("Idle");
    }

    public void Update(PetContext context, double deltaSeconds)
    {
    }

    public void Exit(PetContext context)
    {
    }

    public bool IsFinished(PetContext context) => false;
}
