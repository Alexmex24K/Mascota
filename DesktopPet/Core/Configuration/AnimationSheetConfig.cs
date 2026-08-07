using System.Collections.Generic;

namespace DesktopPet.Core.Configuration;

/// <summary>
/// Root document for Config/animations.json — describes the sprite atlas
/// layout and every animation clip sliced out of it. No frame geometry is
/// ever hardcoded in engine code; it is all read from here.
/// </summary>
public sealed class AnimationSheetConfig
{
    public string Atlas { get; set; } = string.Empty;
    public int FrameWidth { get; set; }
    public int FrameHeight { get; set; }
    public int Columns { get; set; }
    public int Rows { get; set; }
    public Dictionary<string, AnimationClipConfig> Animations { get; set; } = new();
}

/// <summary>
/// Metadata for a single animation clip: where it lives on the atlas grid
/// and how it should be played back.
/// </summary>
public sealed class AnimationClipConfig
{
    public int Row { get; set; }
    public int StartColumn { get; set; }
    public int FrameCount { get; set; } = 1;
    public double Fps { get; set; } = 8;
    public bool Loop { get; set; } = true;

    /// <summary>Higher priority animations can interrupt lower priority ones mid-playback.</summary>
    public int Priority { get; set; }

    /// <summary>Per-clip frame size override, for atlases that mix sprite sources of different native resolutions. Falls back to the sheet-level FrameWidth/FrameHeight when null.</summary>
    public int? FrameWidth { get; set; }
    public int? FrameHeight { get; set; }

    /// <summary>Explicit pixel Y offset, for clips whose row doesn't land on a multiple of the sheet's default frame height. Falls back to Row * frameHeight when null.</summary>
    public int? OffsetY { get; set; }

    /// <summary>Extra multiplier on top of the global sprite scale, to equalize on-screen character size across source sprites with different amounts of padding.</summary>
    public double RenderScale { get; set; } = 1.0;

    /// <summary>
    /// Transparent margin (in source pixels, at this clip's own frame size) between the
    /// character's actual bottom and the frame's bottom edge. The renderer shifts the
    /// drawn frame down by this much so the character's feet land on the ground line
    /// instead of leaving a visible gap above it.
    /// </summary>
    public double BottomPadding { get; set; } = 0;
}
