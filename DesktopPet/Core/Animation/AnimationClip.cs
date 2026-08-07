using System.Collections.Generic;
using Avalonia;

namespace DesktopPet.Core.Animation;

/// <summary>
/// A fully resolved, ready-to-play animation clip: a sequence of source
/// rectangles into the shared sprite atlas, plus playback metadata. Built
/// once at startup from <see cref="Configuration.AnimationClipConfig"/>.
/// </summary>
public sealed class AnimationClip
{
    public required string Name { get; init; }
    public required IReadOnlyList<Rect> FrameRects { get; init; }
    public required double Fps { get; init; }
    public required bool Loop { get; init; }
    public required int Priority { get; init; }
    public double RenderScale { get; init; } = 1.0;
    public double BottomPadding { get; init; } = 0;

    public double FrameDurationSeconds => Fps > 0 ? 1.0 / Fps : 0.1;
    public double TotalDurationSeconds => FrameRects.Count * FrameDurationSeconds;
}
