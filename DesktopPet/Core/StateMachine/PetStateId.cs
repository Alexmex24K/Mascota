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

    /// <summary>
    /// Submerged and frozen, the cursor resting on top of it (inside the fixed hide hitbox).
    /// Plays "Submerge" once as a real timed animation, then just holds the last frame — never
    /// "finishes" on its own; only <see cref="Behaviour.BehaviourEngine"/> force-transitions out
    /// of it (to <see cref="Emerging"/>) once the cursor leaves. Not part of the weighted table.
    /// </summary>
    Hiding,

    /// <summary>Only entered via a forced transition after prolonged mouse inactivity — not part of the normal weighted behaviour table.</summary>
    Sleeping,

    /// <summary>
    /// Walking to the house button in the functions drawer, on its way to being put away.
    /// Fully committed: <see cref="Behaviour.BehaviourEngine"/> steps aside entirely for it, so
    /// neither the sleep timer nor the cursor can interrupt the trip. Never finishes on its own —
    /// <see cref="UI.MainWindow"/> owns the arrival, plays the fade-out, and forces the way out.
    /// </summary>
    GoingHome,
}
