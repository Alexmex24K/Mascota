namespace DesktopPet.Core.StateMachine;

/// <summary>
/// Optional parameters passed into a state on entry — how long an ambient
/// state should hold, or which way a walk should head. Not every state
/// uses every field.
/// </summary>
public sealed class StateParameters
{
    public static readonly StateParameters None = new();

    public double Duration { get; init; }

    /// <summary>-1 = left, 0 = keep current facing, 1 = right.</summary>
    public int Direction { get; init; }

    /// <summary>Screen X to head for, when the state travels to a specific place rather than in a direction (<see cref="States.GoingHomeState"/>).</summary>
    public double TargetX { get; init; }

    /// <summary>Screen Y (of the feet) to head for, paired with <see cref="TargetX"/>.</summary>
    public double TargetY { get; init; }
}
