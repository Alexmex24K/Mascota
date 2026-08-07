namespace DesktopPet.Core.StateMachine;

/// <summary>Per-frame snapshot of the real mouse cursor relative to the pet.</summary>
public readonly record struct CursorSnapshot(double X, double Y, double DistanceToPet, bool IsWithinFleeRange, bool IsWithinHideRange);
