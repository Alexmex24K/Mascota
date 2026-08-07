namespace DesktopPet.Core.StateMachine;

/// <summary>Every finite state the pet's behaviour can occupy.</summary>
public enum PetStateId
{
    Idle,

    /// <summary>A second resting pose, picked at random alongside <see cref="Idle"/> by the weighted behaviour table for idle variety.</summary>
    IdleAlt,

    Walking,

    /// <summary>Cornered against a screen edge with the cursor still in fleeDistance — stopped, facing the cursor, watching. Only entered via a forced transition.</summary>
    Cornered,

    /// <summary>A committed escape leap over the cursor, only entered from <see cref="Cornered"/> once the cursor closes to hideDistance.</summary>
    Jumping,

    /// <summary>A committed escape dash past the cursor while hidden underwater, only entered from <see cref="Cornered"/> once the cursor closes to hideDistance.</summary>
    Diving,

    /// <summary>Only entered via a forced transition the instant the cursor backs out of hideDistance — not part of the normal weighted behaviour table.</summary>
    Emerging,

    /// <summary>Only entered via a forced transition after prolonged mouse inactivity — not part of the normal weighted behaviour table.</summary>
    Sleeping,
}
