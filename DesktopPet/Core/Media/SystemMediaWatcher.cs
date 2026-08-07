using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Microsoft.Extensions.Logging;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace DesktopPet.Core.Media;

/// <inheritdoc cref="IMediaInfoService"/>
public sealed class SystemMediaWatcher : IMediaInfoService
{
    /// <summary>
    /// Real cover art from every streaming source is comfortably larger than this in both
    /// dimensions; a generic app/tab icon fallback (what shows up instead when a browser tab
    /// hasn't set real Media Session artwork) is reliably favicon/taskbar-icon sized. Rejecting
    /// anything this small catches that case without needing to identify the source app at all.
    /// </summary>
    private const int MinRealArtworkPixels = 100;

    private readonly ILogger<SystemMediaWatcher> _logger;

    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _currentSession;
    private string? _lastTrackKey;
    private bool _lastTrackHadThumbnail;

    public event Action<MediaTrackInfo>? TrackChanged;

    public SystemMediaWatcher(ILogger<SystemMediaWatcher> logger)
    {
        _logger = logger;
    }

    public async Task StartAsync()
    {
        try
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            _manager.CurrentSessionChanged += OnCurrentSessionChanged;
            AttachSession(_manager.GetCurrentSession());
            _logger.LogInformation("System media session watcher started");
        }
        catch (Exception ex)
        {
            // No SMTC support (older Windows) or the API is otherwise unavailable — the bubble
            // simply never appears; everything else about the pet works fine without it.
            _logger.LogWarning(ex, "Could not start the system media session watcher");
        }
    }

    private void OnCurrentSessionChanged(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args)
    {
        AttachSession(sender.GetCurrentSession());
    }

    private void AttachSession(GlobalSystemMediaTransportControlsSession? session)
    {
        if (_currentSession is not null)
        {
            _currentSession.MediaPropertiesChanged -= OnMediaPropertiesChanged;
        }

        _currentSession = session;

        if (_currentSession is not null)
        {
            _currentSession.MediaPropertiesChanged += OnMediaPropertiesChanged;
            _ = RefreshAsync(_currentSession);
        }
    }

    private void OnMediaPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args)
    {
        _ = RefreshAsync(sender);
    }

    private async Task RefreshAsync(GlobalSystemMediaTransportControlsSession session)
    {
        try
        {
            var props = await session.TryGetMediaPropertiesAsync();
            var title = props.Title?.Trim() ?? string.Empty;
            if (title.Length == 0)
            {
                return;
            }

            var artist = props.Artist?.Trim() ?? string.Empty;
            var album = props.AlbumTitle?.Trim() ?? string.Empty;
            var key = title + "␟" + artist;
            var sameTrackAsBefore = key == _lastTrackKey;

            _logger.LogDebug(
                "Media properties changed: app={App} title={Title} hasThumbnail={HasThumb} sameTrackAsBefore={Same} lastHadThumbnail={LastHad}",
                session.SourceAppUserModelId, title, props.Thumbnail is not null, sameTrackAsBefore, _lastTrackHadThumbnail);

            if (sameTrackAsBefore && _lastTrackHadThumbnail)
            {
                // Nothing meaningful changed — some sources refire this event on play/pause/seek too.
                return;
            }

            Bitmap? thumbnail = props.Thumbnail is null ? null : await DecodeThumbnailAsync(props.Thumbnail);

            if (sameTrackAsBefore && thumbnail is null)
            {
                // Same track, still no artwork — nothing new worth showing again.
                return;
            }

            // Either a genuinely new track, or the same track whose artwork just became available —
            // browsers in particular often report a track with no artwork the instant playback
            // starts, then follow up moments later once the page's own script populates it.
            _lastTrackKey = key;
            _lastTrackHadThumbnail = thumbnail is not null;
            TrackChanged?.Invoke(new MediaTrackInfo(title, artist, album, thumbnail));
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to read current media properties");
        }
    }

    private async Task<Bitmap?> DecodeThumbnailAsync(IRandomAccessStreamReference streamRef)
    {
        try
        {
            using var stream = await streamRef.OpenReadAsync();
            var reader = new DataReader(stream);
            await reader.LoadAsync((uint)stream.Size);
            var bytes = new byte[stream.Size];
            reader.ReadBytes(bytes);
            reader.Dispose();

            using var memory = new MemoryStream(bytes);
            var bitmap = new Bitmap(memory);

            if (bitmap.PixelSize.Width < MinRealArtworkPixels || bitmap.PixelSize.Height < MinRealArtworkPixels)
            {
                // Too small to be real cover art — almost certainly a generic app/tab icon a
                // browser falls back to when the page hasn't set proper Media Session artwork.
                // Showing nothing reads better than blowing up a blurry favicon to fill the frame.
                _logger.LogDebug("Rejecting undersized media thumbnail: {W}x{H}", bitmap.PixelSize.Width, bitmap.PixelSize.Height);
                bitmap.Dispose();
                return null;
            }

            _logger.LogDebug("Accepted media thumbnail: {W}x{H}", bitmap.PixelSize.Width, bitmap.PixelSize.Height);
            return bitmap;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to decode media thumbnail");
            return null;
        }
    }
}
