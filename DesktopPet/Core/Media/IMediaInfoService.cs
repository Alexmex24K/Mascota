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

    /// <summary>Connects to the system media session manager. Safe to call once at startup; failures are logged, not thrown.</summary>
    Task StartAsync();
}
