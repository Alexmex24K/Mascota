using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using Avalonia;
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

    /// <summary>
    /// Browsers in particular often report a track before its page script has populated
    /// artwork, then never fire MediaPropertiesChanged again once it does — this is how long
    /// to wait before forcing one extra look, instead of relying solely on that follow-up event.
    /// </summary>
    private static readonly TimeSpan ArtRecheckDelay = TimeSpan.FromMilliseconds(1500);

    private readonly AlbumArtLookup _artLookup;
    private readonly ILogger<SystemMediaWatcher> _logger;

    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _currentSession;
    private string? _lastTrackKey;
    private bool _lastTrackHadThumbnail;
    private CancellationTokenSource? _pendingArtRecheckCts;

    /// <summary>Last playback status seen, so only the edge into playing counts as music starting.</summary>
    private GlobalSystemMediaTransportControlsSessionPlaybackStatus _lastStatus =
        GlobalSystemMediaTransportControlsSessionPlaybackStatus.Closed;

    /// <summary>
    /// The track currently being worked on, claimed before the first await. Sources fire
    /// MediaPropertiesChanged several times for a single song, and each notification starts this
    /// method again without waiting for the last one — harmless when all it did was decode a
    /// thumbnail, ruinous once a catalogue lookup sits in the middle of it.
    /// </summary>
    private string? _inFlightKey;

    public event Action<MediaTrackInfo>? TrackChanged;
    public event Action<MediaTrackInfo>? ArtArrived;
    public event Action<bool>? PlaybackStateChanged;

    public bool IsPlaying => _lastStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;

    public SystemMediaWatcher(AlbumArtLookup artLookup, ILogger<SystemMediaWatcher> logger)
    {
        _artLookup = artLookup;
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
            _currentSession.PlaybackInfoChanged -= OnPlaybackInfoChanged;
        }

        _currentSession = session;
        SetPlaybackStatus(session is null
            ? GlobalSystemMediaTransportControlsSessionPlaybackStatus.Closed
            : ReadPlaybackStatus(session));

        if (_currentSession is not null)
        {
            _currentSession.MediaPropertiesChanged += OnMediaPropertiesChanged;
            _currentSession.PlaybackInfoChanged += OnPlaybackInfoChanged;
            _ = RefreshAsync(_currentSession);
        }
    }

    private GlobalSystemMediaTransportControlsSessionPlaybackStatus ReadPlaybackStatus(GlobalSystemMediaTransportControlsSession session)
    {
        try
        {
            return session.GetPlaybackInfo()?.PlaybackStatus
                ?? GlobalSystemMediaTransportControlsSessionPlaybackStatus.Closed;
        }
        catch
        {
            return GlobalSystemMediaTransportControlsSessionPlaybackStatus.Closed;
        }
    }

    private void SetPlaybackStatus(GlobalSystemMediaTransportControlsSessionPlaybackStatus status)
    {
        var wasPlaying = _lastStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        var nowPlaying = status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        _lastStatus = status;
        if (wasPlaying != nowPlaying)
        {
            PlaybackStateChanged?.Invoke(nowPlaying);
        }
    }

    private void OnMediaPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args)
    {
        _ = RefreshAsync(sender);
    }

    /// <summary>
    /// Catches music starting on a track whose metadata was already sitting there. Pressing play
    /// changes nothing about the properties, so no properties-changed event ever arrives — without
    /// this, a session found paused at launch would stay unannounced until the song changed.
    /// Only the transition into playing is acted on, so pausing and resuming the same track does
    /// not keep re-triggering a lookup.
    /// </summary>
    private void OnPlaybackInfoChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args)
    {
        GlobalSystemMediaTransportControlsSessionPlaybackStatus status;
        try
        {
            status = sender.GetPlaybackInfo()?.PlaybackStatus
                ?? GlobalSystemMediaTransportControlsSessionPlaybackStatus.Closed;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not read the playback status after it changed");
            return;
        }

        var startedPlaying = status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing
            && _lastStatus != GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;

        SetPlaybackStatus(status);

        if (startedPlaying)
        {
            _ = RefreshAsync(sender);
        }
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

            // Windows keeps the last track's metadata on a session long after it stopped, so on
            // launch the pet would announce whatever was played hours ago as if it had just come
            // on. Nothing is worth announcing unless it is actually playing right now.
            if (!IsActuallyPlaying(session))
            {
                _logger.LogDebug("Ignoring '{Title}': the session is not playing", title);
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

            if (key == _inFlightKey)
            {
                // A duplicate notification for the song already being resolved. Letting it through
                // starts a second lookup chain for the same track: the two cancel each other's
                // tokens, and their requests compete for the same cold connections until both blow
                // the per-request deadline — which the circuit breaker then reads as a dead
                // network and shuts art off entirely for the next several minutes.
                _logger.LogDebug("Already resolving {Title}; ignoring duplicate notification", title);
                return;
            }

            _inFlightKey = key;

            try
            {
                await ResolveAndAnnounceAsync(session, props, key, title, artist, album, sameTrackAsBefore);
            }
            finally
            {
                if (_inFlightKey == key)
                {
                    _inFlightKey = null;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to read current media properties");
        }
    }

    private async Task ResolveAndAnnounceAsync(
        GlobalSystemMediaTransportControlsSession session,
        GlobalSystemMediaTransportControlsSessionMediaProperties props,
        string key,
        string title,
        string artist,
        string album,
        bool sameTrackAsBefore)
    {
        {
            Bitmap? thumbnail = props.Thumbnail is null ? null : await DecodeThumbnailAsync(props.Thumbnail);

            if (sameTrackAsBefore && thumbnail is null)
            {
                // Same track, still no artwork — nothing new worth showing again. The recheck
                // scheduled when this track first appeared is still pending and covers this case.
                return;
            }

            // Either a genuinely new track, or the same track whose artwork just became available —
            // browsers in particular often report a track with no artwork the instant playback
            // starts, then follow up moments later once the page's own script populates it.
            // A track change (this branch) always supersedes whatever recheck was pending for
            // the previous track — a skip-ahead before that delay elapsed must not let a
            // late-arriving thumbnail for the old track land on top of what's playing now.
            _pendingArtRecheckCts?.Cancel();
            var trackCts = new CancellationTokenSource();
            _pendingArtRecheckCts = trackCts;

            _lastTrackKey = key;

            if (thumbnail is null && _artLookup.IsAvailable)
            {
                // Wait for the catalogues rather than announcing a coverless bubble and dropping
                // the picture in afterwards. The wait is self-limiting — every request inside is
                // on an 800ms leash, so the whole chain cannot exceed a few seconds — and in the
                // ordinary case it resolves fast enough that the bubble simply appears complete.
                // Coming up empty here is the one sanctioned way to end up with no cover at all:
                // no network, or every source tried and none of them had it.
                thumbnail = await _artLookup.TryGetArtAsync(title, artist, trackCts.Token);
            }

            _lastTrackHadThumbnail = thumbnail is not null;
            TrackChanged?.Invoke(new MediaTrackInfo(title, artist, album, thumbnail));

            if (thumbnail is null)
            {
                ScheduleArtRecheck(session, key, title, artist, album, trackCts.Token);
            }
        }
    }

    /// <summary>
    /// Whether the session is playing at this instant. Anything else — paused, stopped, or a
    /// session that has closed but whose metadata lingers — means there is no music to announce,
    /// however recent the track on it looks.
    /// </summary>
    private bool IsActuallyPlaying(GlobalSystemMediaTransportControlsSession session)
    {
        try
        {
            return session.GetPlaybackInfo()?.PlaybackStatus
                == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        }
        catch (Exception ex)
        {
            // A source that will not report its status is not grounds for going silent forever;
            // treat it the way this watcher behaved before the check existed.
            _logger.LogDebug(ex, "Could not read the playback status; assuming it is playing");
            return true;
        }
    }

    private void ScheduleArtRecheck(GlobalSystemMediaTransportControlsSession session, string key, string title, string artist, string album, CancellationToken token)
    {
        _ = RecheckArtAsync(session, key, title, artist, album, token);
    }

    /// <summary>
    /// Forces one extra look at the session's properties after <see cref="ArtRecheckDelay"/>,
    /// in case artwork populated in the meantime without the source ever firing
    /// MediaPropertiesChanged again. Re-validates against <see cref="_lastTrackKey"/> after every
    /// await — if the track moved on while this was waiting, its result is discarded rather than
    /// overwriting whatever's playing now.
    /// </summary>
    private async Task RecheckArtAsync(GlobalSystemMediaTransportControlsSession session, string key, string title, string artist, string album, CancellationToken token)
    {
        try
        {
            await Task.Delay(ArtRecheckDelay, token);
        }
        catch (TaskCanceledException)
        {
            return;
        }

        if (token.IsCancellationRequested || key != _lastTrackKey)
        {
            return;
        }

        try
        {
            var props = await session.TryGetMediaPropertiesAsync();
            if (token.IsCancellationRequested || key != _lastTrackKey)
            {
                return;
            }

            var thumbnail = props.Thumbnail is null ? null : await DecodeThumbnailAsync(props.Thumbnail);
            if (thumbnail is null)
            {
                _logger.LogDebug("Forced art recheck found nothing for {Title}", title);
                return;
            }

            if (token.IsCancellationRequested || key != _lastTrackKey)
            {
                return;
            }

            _lastTrackHadThumbnail = true;
            _logger.LogDebug("Forced art recheck found artwork for {Title}", title);

            // The player's own artwork, so it supersedes anything a catalogue guessed — but the
            // bubble is already up by now, so this slots the picture in rather than re-announcing.
            ArtArrived?.Invoke(new MediaTrackInfo(title, artist, album, thumbnail));
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Forced art recheck failed");
        }
    }

    /// <summary>
    /// Largest difference allowed between the lightest and darkest pixel around the image's outer
    /// ring before it still counts as photographic. Measured on real material: an actual cover
    /// spans 45 levels around its border, while a browser's own icon pasted onto a flat backdrop
    /// spans exactly 0. Eight leaves the two cases far apart.
    /// </summary>
    private const int FlatBorderTolerance = 8;

    /// <summary>
    /// Recognises the icon a browser substitutes when a page never set real Media Session
    /// artwork. Size alone cannot catch it — Chrome hands over a 150x150 opaque PNG either way,
    /// the same dimensions as the genuine covers it also serves — so this looks at the one thing
    /// that reliably differs: an icon is a shape centred on a flat backdrop, so its outer ring is
    /// a single uniform colour, whereas a photograph's border varies all the way around.
    ///
    /// Erring toward rejection is deliberate and close to free. A wrongly rejected cover simply
    /// sends the track to the catalogue lookup, which fetches the real one; a wrongly accepted
    /// logo is what the user actually sees.
    /// </summary>
    private static bool LooksLikeAppLogo(Bitmap bitmap)
    {
        var width = bitmap.PixelSize.Width;
        var height = bitmap.PixelSize.Height;
        if (width < 8 || height < 8)
        {
            return false;
        }

        var stride = width * 4;
        var byteCount = stride * height;
        var buffer = Marshal.AllocHGlobal(byteCount);

        try
        {
            bitmap.CopyPixels(new PixelRect(0, 0, width, height), buffer, byteCount, stride);
            var pixels = new byte[byteCount];
            Marshal.Copy(buffer, pixels, 0, byteCount);

            var min = new int[3] { 255, 255, 255 };
            var max = new int[3] { 0, 0, 0 };

            void Sample(int x, int y)
            {
                var offset = (y * stride) + (x * 4);
                for (var channel = 0; channel < 3; channel++)
                {
                    var value = pixels[offset + channel];
                    if (value < min[channel]) min[channel] = value;
                    if (value > max[channel]) max[channel] = value;
                }
            }

            for (var x = 0; x < width; x++)
            {
                Sample(x, 0);
                Sample(x, height - 1);
            }

            for (var y = 0; y < height; y++)
            {
                Sample(0, y);
                Sample(width - 1, y);
            }

            var widestSpread = 0;
            for (var channel = 0; channel < 3; channel++)
            {
                widestSpread = Math.Max(widestSpread, max[channel] - min[channel]);
            }

            return widestSpread <= FlatBorderTolerance;
        }
        catch
        {
            // Never let a pixel-format surprise cost us a perfectly good thumbnail.
            return false;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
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

            if (LooksLikeAppLogo(bitmap))
            {
                _logger.LogDebug("Rejecting media thumbnail that looks like an app logo, not cover art");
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
