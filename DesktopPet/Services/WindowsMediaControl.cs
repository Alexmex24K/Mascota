using System;
using System.Threading.Tasks;
using Windows.Media.Control;

namespace DesktopPet.Services;

/// <summary>
/// Controls active Windows media playback (Spotify Desktop/Web, YouTube, VLC, etc.) via native
/// WinRT System Media Transport Controls (SMTC).
/// </summary>
public sealed class WindowsMediaControl
{
    public async Task<(bool Ok, string Message)> ExecuteAsync(string command)
    {
        try
        {
            var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var session = manager.GetCurrentSession();
            if (session is null)
            {
                return (false, "No hay ningun reproductor multimedia activo ahora mismo.");
            }

            switch (command.Trim().ToLowerInvariant())
            {
                case "play":
                case "resume":
                    await session.TryPlayAsync();
                    return (true, "Reproduccion reanudada.");

                case "pause":
                case "stop":
                    await session.TryPauseAsync();
                    return (true, "Musica en pausa.");

                case "next":
                    await session.TrySkipNextAsync();
                    return (true, "Pasando a la siguiente cancion.");

                case "prev":
                case "previous":
                    await session.TrySkipPreviousAsync();
                    return (true, "Volviendo a la cancion anterior.");

                default:
                    await session.TryTogglePlayPauseAsync();
                    return (true, "Estado de reproduccion alternado.");
            }
        }
        catch (Exception ex)
        {
            return (false, $"No pude controlar la reproduccion: {ex.Message}");
        }
    }
}
