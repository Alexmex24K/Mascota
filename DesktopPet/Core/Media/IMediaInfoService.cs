using System;
using System.Threading.Tasks;

namespace DesktopPet.Core.Media;

/// <summary>
/// Watches whatever the OS reports as the current "now playing" media session
/// (Spotify, a browser tab, Windows Media Player, anything using the standard
/// system media transport controls) and reports each genuinely new track.
/// </summary>
public interface IMediaInfoService
{
    /// <summary>Raised once per new track — never for the same title/artist repeating (pause/resume, seeking, etc.).</summary>
    event Action<MediaTrackInfo>? TrackChanged;

    /// <summary>
    /// Raised when artwork turns up for a track that has already been announced — the player
    /// populated it late, or a catalogue lookup outran its head start but still finished in time
    /// to be worth showing. Deliberately separate from <see cref="TrackChanged"/>: re-announcing
    /// the track restarts the bubble's whole entrance, which is jarring several seconds in, so
    /// this is the signal to swap the picture in place and leave the animation alone.
    /// </summary>
    event Action<MediaTrackInfo>? ArtArrived;

    /// <summary>Raised when system media playback transitions between playing and paused/stopped.</summary>
    event Action<bool>? PlaybackStateChanged;

    /// <summary>True while the active system media session is actively playing audio.</summary>
    bool IsPlaying { get; }

    /// <summary>Connects to the system media session manager. Safe to call once at startup; failures are logged, not thrown.</summary>
    Task StartAsync();
}
