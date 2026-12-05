using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Windows.Media.Control;

namespace DesktopPet.Services;

/// <summary>
/// Controls active Windows media playback (Spotify Desktop/Web, YouTube, VLC, etc.) via native
/// WinRT System Media Transport Controls (SMTC), prioritizing actively playing sessions and
/// falling back cleanly to Windows hardware media keys when no SMTC session accepts the command.
/// </summary>
public sealed class WindowsMediaControl
{
    private const byte VkMediaNextTrack = 0xB0;
    private const byte VkMediaPrevTrack = 0xB1;
    private const byte VkMediaPlayPause = 0xB3;
    private const uint KeyEventFKeyUp = 0x0002;

    public async Task<(bool Ok, string Message)> ExecuteAsync(string command)
    {
        var cmd = (command ?? string.Empty).Trim().ToLowerInvariant();
        try
        {
            var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var session = PickBestSession(manager);

            if (session is not null)
            {
                var ok = cmd switch
                {
                    "play" or "resume" => await session.TryPlayAsync(),
                    "pause" or "stop" => await session.TryPauseAsync(),
                    "next" => await session.TrySkipNextAsync(),
                    "prev" or "previous" => await session.TrySkipPreviousAsync(),
                    _ => await session.TryTogglePlayPauseAsync(),
                };

                if (ok)
                {
                    return (true, FriendlySuccess(cmd));
                }
            }
        }
        catch
        {
            // Fall through to hardware media key fallback below.
        }

        // Fallback: send standard Windows media key so browser tabs (Spotify Web / YouTube) still respond.
        var vk = cmd switch
        {
            "next" => VkMediaNextTrack,
            "prev" or "previous" => VkMediaPrevTrack,
            _ => VkMediaPlayPause,
        };
        SendMediaKey(vk);
        return (true, FriendlySuccess(cmd));
    }

    private static GlobalSystemMediaTransportControlsSession? PickBestSession(GlobalSystemMediaTransportControlsSessionManager manager)
    {
        try
        {
            var sessions = manager.GetSessions();
            if (sessions is not null && sessions.Count > 0)
            {
                var playing = sessions.FirstOrDefault(s =>
                {
                    try
                    {
                        return s.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                    }
                    catch
                    {
                        return false;
                    }
                });
                if (playing is not null)
                {
                    return playing;
                }

                return manager.GetCurrentSession() ?? sessions[0];
            }
        }
        catch
        {
        }

        return manager.GetCurrentSession();
    }

    private static string FriendlySuccess(string cmd) => cmd switch
    {
        "play" or "resume" => "Reproduccion reanudada.",
        "pause" or "stop" => "Musica en pausa.",
        "next" => "Pasando a la siguiente cancion.",
        "prev" or "previous" => "Volviendo a la cancion anterior.",
        _ => "Estado de reproduccion alternado.",
    };

    private static void SendMediaKey(byte vk)
    {
        keybd_event(vk, 0, 0, UIntPtr.Zero);
        keybd_event(vk, 0, KeyEventFKeyUp, UIntPtr.Zero);
    }

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
}
