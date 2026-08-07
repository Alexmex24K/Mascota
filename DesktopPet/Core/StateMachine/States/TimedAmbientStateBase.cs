namespace DesktopPet.Core.StateMachine.States;

/// <summary>
/// Base for ambient states that play a looping clip for a duration decided
/// by the behaviour engine (Idle, Sitting, Sleeping, MagicIdle, Excited).
/// </summary>
public abstract class TimedAmbientStateBase : IPetState
{
    private double _duration;

    public abstract PetStateId Id { get; }
    public abstract int Priority { get; }
    protected abstract string ClipName { get; }

    public virtual void Enter(PetContext context, StateParameters parameters)
    {
        _duration = parameters.Duration > 0 ? parameters.Duration : 3.0;
        context.Animation.PlayAuthoritative(ClipName);
    }

    public virtual void Update(PetContext context, double deltaSeconds)
    {
    }

    public virtual void Exit(PetContext context)
    {
    }

    public bool IsFinished(PetContext context) => context.StateElapsedSeconds >= _duration;
}
