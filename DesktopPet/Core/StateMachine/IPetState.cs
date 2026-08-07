namespace DesktopPet.Core.StateMachine;

/// <summary>
/// A single state in the pet's finite state machine. Implementations should
/// stay small and focused — one behaviour concern per state.
/// </summary>
public interface IPetState
{
    PetStateId Id { get; }

    /// <summary>Higher values may preempt a lower-priority state that hasn't finished yet.</summary>
    int Priority { get; }

    void Enter(PetContext context, StateParameters parameters);
    void Update(PetContext context, double deltaSeconds);
    void Exit(PetContext context);
    bool IsFinished(PetContext context);
}
