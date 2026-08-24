using System;
using Avalonia;

namespace DesktopPet.Core.Animation;

/// <summary>
/// Drives playback of sprite animation clips: frame timing, looping,
/// one-shot completion, priority-based interruption, and a one-deep queue
/// for deferred requests. Clip switches are always a hard cut — never a
/// blend between two frames.
/// </summary>
public interface IAnimationController
{
    string? CurrentClipName { get; }
    Rect CurrentFrameRect { get; }

    /// <summary>Extra scale multiplier for the current clip, compensating for source sprites with different amounts of padding around the character.</summary>
    double CurrentRenderScale { get; }

    /// <summary>Source-pixel transparent margin below the current clip's character, so the renderer can shift the frame down onto the ground line.</summary>
    double CurrentBottomPadding { get; }

    bool IsPlaying { get; }

    /// <summary>
    /// How far through the current clip's frames playback has got, 0 to 1. Lets a state read the
    /// pose it is interrupting so it can pick up from there instead of restarting.
    /// </summary>
    double CurrentProgress { get; }

    /// <summary>Raised once, the tick a non-looping clip reaches its final frame.</summary>
    event Action<string>? AnimationCompleted;

    /// <summary>
    /// Requests a clip to play. If a higher-priority clip is currently
    /// active and not finished, the request is queued instead of applied
    /// immediately. Equal-or-higher priority requests preempt at once.
    /// Intended for ad-hoc/cosmetic requests that should respect priority.
    /// </summary>
    void Play(string clipName, bool forceRestart = false);

    /// <summary>
    /// Immediately switches to a clip, bypassing the priority queue. The
    /// finite state machine already resolves priority at the state level
    /// before calling this, so by the time a state's Enter() runs, the
    /// decision to switch is final — it must never get stuck queued behind
    /// a looping clip that never "finishes".
    /// </summary>
    void PlayAuthoritative(string clipName);

    /// <summary>
    /// Immediately switches to a clip already at its finished, held-last-frame state — for
    /// resuming a non-looping clip's end pose without replaying its whole playback (e.g. going
    /// back to "fully submerged" after a HidePeek interlude, instead of re-playing the descent).
    /// </summary>
    void PlayAuthoritativeAtEnd(string clipName);

    /// <summary>
    /// Immediately switches to a clip, entering it partway through rather than at frame zero.
    /// Submerge and Emerge are the same dive filmed in opposite directions, so cutting between
    /// them normally throws the sprite to the far end of the descent — fully under when it was
    /// barely wet, or high and dry when it was almost gone. Handing over the matching point in
    /// the other clip keeps the water line moving continuously through the switch.
    /// </summary>
    /// <param name="progress">0 for the first frame, 1 for the last; clamped.</param>
    void PlayAuthoritativeAt(string clipName, double progress);

    void Update(double deltaSeconds);
}
