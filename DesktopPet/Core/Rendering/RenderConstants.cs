namespace DesktopPet.Core.Rendering;

/// <summary>
/// Shared layout constants that both the follower window (positioning
/// itself in screen space) and the canvas (drawing in window-local space)
/// must agree on.
/// </summary>
public static class RenderConstants
{
    /// <summary>Fraction down the window where the ground line sits, leaving room above for the jump arc.</summary>
    public const double GroundAnchorRatio = 0.82;
}
