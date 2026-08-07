namespace DesktopPet.Core.StateMachine.States;

/// <summary>
/// Base for narrative one-shot states that finish exactly when their clip's
/// last frame has played (Thinking, LookingAround, Surprised) — never
/// interrupted by an arbitrary timer, so the animation is never cut short
/// or left hanging.
/// </summary>
public abstract class OneShotStateBase : IPetState
{
    public abstract PetStateId Id { get; }
    public abstract int Priority { get; }
    protected abstract string ClipName { get; }

    public virtual void Enter(PetContext context, StateParameters parameters)
    {
        context.Animation.PlayAuthoritative(ClipName);
    }

    public virtual void Update(PetContext context, double deltaSeconds)
    {
    }

    public virtual void Exit(PetContext context)
    {
    }

    public bool IsFinished(PetContext context) =>
        context.Animation.CurrentClipName == ClipName && !context.Animation.IsPlaying;
}
