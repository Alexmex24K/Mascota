using DesktopPet.Core.Animation;

namespace DesktopPet.Core.StateMachine.States;

/// <summary>
/// Shared reading of "how far under the water is the pet right now", so that
/// <see cref="HidingState"/> and <see cref="EmergingState"/> can hand the pose back and forth
/// without the sprite jumping.
///
/// Submerge and Emerge are the same dive drawn in opposite directions: Submerge runs from dry
/// (frame 0) to gone (frame 6), Emerge from gone (frame 0) back to dry (frame 5). Cutting from
/// one to the other at frame zero therefore teleports the character to the far end of the
/// descent — the exact jolt you see when the cursor crosses the hitbox edge and back before
/// either clip has finished.
/// </summary>
public static class SubmersionPose
{
    /// <summary>
    /// The pose held while peeking: head and shoulders clear of the surface, most of the body
    /// still under. Read off the artwork rather than derived, since HidePeek is a loop that
    /// hovers at one depth instead of travelling through the dive like the other two.
    /// </summary>
    private const double PeekDepth = 0.2;

    /// <summary>
    /// Current submersion, 0 fully surfaced to 1 fully under, or null when whatever is playing
    /// is not part of the dive at all and there is nothing meaningful to continue from.
    /// </summary>
    public static double? DepthOf(IAnimationController animation)
    {
        return animation.CurrentClipName switch
        {
            "Submerge" => animation.CurrentProgress,
            "Emerge" => 1.0 - animation.CurrentProgress,
            "HidePeek" => PeekDepth,
            _ => null,
        };
    }
}
