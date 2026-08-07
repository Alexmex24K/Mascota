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
}
