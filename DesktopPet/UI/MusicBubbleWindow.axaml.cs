using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using DesktopPet.Core.Configuration;
using DesktopPet.Core.Media;
using DesktopPet.Services;
using Microsoft.Extensions.Logging;

namespace DesktopPet.UI;

/// <summary>
/// A second, independent transparent/click-through/always-on-top window
/// (never the app's main window) that shows a pixel-art "now playing" bubble
/// above the pet whenever <see cref="IMediaInfoService"/> reports a new
/// track, growing out of the pet's head and shrinking back into it a few
/// seconds later. Owns no simulation state — just the tiny emerge/hold/retract
/// timer and where to park itself relative to <see cref="PetEngineService"/>.
/// </summary>
public partial class MusicBubbleWindow : Window
{
    private enum BubbleState
    {
        Hidden,
        Emerging,
        Holding,
        Retracting,
    }

    private readonly PetEngineService _engine;
    private readonly IMediaInfoService _mediaService;
    private readonly BubbleCoordinator _bubbles;
    private readonly PetSettings _settings;
    private readonly ILogger<MusicBubbleWindow> _logger;

    private readonly MusicBubbleCanvas _canvas = new();
    private DispatcherTimer? _timer;
    private DateTime _lastTick;
    private IntPtr _hwnd;

    private BubbleState _state = BubbleState.Hidden;
    private double _elapsed;
    private bool _started;

    /// <summary>Title of whatever the bubble is currently showing, so late artwork for a track the user already skipped past is discarded.</summary>
    private string? _shownTitle;

    public MusicBubbleWindow(
        PetEngineService engine,
        IMediaInfoService mediaService,
        BubbleCoordinator bubbles,
        IConfigurationService config,
        ILogger<MusicBubbleWindow> logger)
    {
        _engine = engine;
        _mediaService = mediaService;
        _bubbles = bubbles;
        _settings = config.Settings;
        _logger = logger;

        InitializeComponent();

        var host = this.FindControl<Panel>("BubbleHost")!;
        host.Children.Add(_canvas);

        Width = _settings.MusicBubble.Width;
        _canvas.ArtSize = _settings.MusicBubble.ArtSize;

        _bubbles.DismissMusicRequested += () => Dispatcher.UIThread.Post(Dismiss);

        Opened += OnOpened;
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);

    private void OnOpened(object? sender, EventArgs e)
    {
        var handle = TryGetPlatformHandle();
        _hwnd = handle?.Handle ?? IntPtr.Zero;
        if (_hwnd != IntPtr.Zero)
        {
            Win32WindowInterop.EnsureLayered(_hwnd);
            Win32WindowInterop.HideFromAltTab(_hwnd);
            Win32WindowInterop.SetClickThrough(_hwnd, true);
        }

        // Deliberately never Hide()/Show() this window again after this point — calling Hide()
        // from within a window's own Opened handler leaves it unable to become visible again on
        // this backend (IsVisible stays false even after a later Show()). It stays "open" for the
        // app's whole lifetime instead; at scale 0 the canvas draws nothing and the window is
        // permanently click-through, so an idle bubble is visually and interactively a no-op.
        if (_started || !_settings.MusicBubble.Enabled)
        {
            return;
        }

        _started = true;
        _mediaService.TrackChanged += OnTrackChanged;
        _mediaService.ArtArrived += OnArtArrived;
        _ = _mediaService.StartAsync();
    }

    private void OnTrackChanged(MediaTrackInfo track)
    {
        // Fires from a system media callback thread — every UI touch below must run on the UI thread.
        Dispatcher.UIThread.Post(() => ShowTrack(track));
    }

    private void OnArtArrived(MediaTrackInfo track)
    {
        Dispatcher.UIThread.Post(() => ApplyLateArt(track));
    }

    /// <summary>
    /// Fills in artwork that showed up after the bubble was already on screen. Pointedly does not
    /// touch <see cref="_state"/> or <see cref="_elapsed"/>: routing this through
    /// <see cref="ShowTrack"/> would restart the grow-from-the-pet animation partway through the
    /// bubble's life, which reads as a glitch rather than as the picture loading.
    /// </summary>
    private void ApplyLateArt(MediaTrackInfo track)
    {
        if (_state == BubbleState.Hidden || track.Thumbnail is null)
        {
            // Already gone. Re-showing the bubble for a picture the user has stopped looking at
            // would be more intrusive than simply missing it this once.
            return;
        }

        if (!string.Equals(track.Title, _shownTitle, StringComparison.Ordinal))
        {
            return;
        }

        _canvas.SetArt(track.Thumbnail);
        _canvas.InvalidateVisual();
        _logger.LogDebug("Filled in late artwork for {Title}", track.Title);
    }

    private void ShowTrack(MediaTrackInfo track)
    {
        if (!_bubbles.TryBeginMusic())
        {
            _logger.LogDebug("Skipping now-playing bubble for {Title} while assistant answer is visible", track.Title);
            return;
        }

        _canvas.SetTrack(track);
        ResizeToFitContent(track);
        _shownTitle = track.Title;

        _state = BubbleState.Emerging;
        _elapsed = 0;
        _canvas.Scale = 0;

        if (_timer is null)
        {
            var intervalMs = 1000.0 / Math.Max(1, _settings.TargetFrameRate);
            _lastTick = DateTime.UtcNow;
            _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(intervalMs), DispatcherPriority.Render, OnTick);
            _timer.Start();
        }

        Reposition();
        _logger.LogInformation("Now playing bubble: {Title} - {Artist}", track.Title, track.Artist);
    }

    private void Dismiss()
    {
        if (_state is BubbleState.Hidden or BubbleState.Retracting)
        {
            return;
        }

        _state = BubbleState.Retracting;
        _elapsed = 0;
    }

    private void OnTick(object? sender, EventArgs e)
    {
        var now = DateTime.UtcNow;
        var dt = Math.Min(0.1, (now - _lastTick).TotalSeconds);
        _lastTick = now;

        var bubble = _settings.MusicBubble;
        _elapsed += dt;

        double scale;
        switch (_state)
        {
            case BubbleState.Emerging:
            {
                var t = bubble.EmergeSeconds > 0 ? Math.Clamp(_elapsed / bubble.EmergeSeconds, 0, 1) : 1;
                scale = Smoothstep(t);
                if (t >= 1)
                {
                    _state = BubbleState.Holding;
                    _elapsed = 0;
                }

                break;
            }

            case BubbleState.Holding:
            {
                scale = 1.0;
                if (_elapsed >= bubble.HoldSeconds)
                {
                    _state = BubbleState.Retracting;
                    _elapsed = 0;
                }

                break;
            }

            case BubbleState.Retracting:
            {
                var t = bubble.RetractSeconds > 0 ? Math.Clamp(_elapsed / bubble.RetractSeconds, 0, 1) : 1;
                scale = 1.0 - Smoothstep(t);
                if (t >= 1)
                {
                    _state = BubbleState.Hidden;
                    _timer?.Stop();
                    _timer = null;
                    _canvas.Scale = 0;
                    _canvas.InvalidateVisual();
                    _bubbles.EndMusic();
                    return;
                }

                break;
            }

            default:
                return;
        }

        _canvas.Scale = scale;
        Reposition();
        _canvas.InvalidateVisual();
    }

    /// <summary>
    /// Sizes the window to fit the content horizontally only: width grows (floored at
    /// <c>musicBubble.width</c>) to whatever the longest field needs on one single, never-wrapped
    /// line — a fixed width wasted most of the bubble on short titles/artists, while wrapping
    /// risked cutting long ones across lines. Height is not content-driven at all: it's just
    /// whichever is taller, the album art or the (at most) three fixed-height text lines, so the
    /// bubble only ever grows sideways as metadata gets longer, never taller.
    /// </summary>
    private void ResizeToFitContent(MediaTrackInfo track)
    {
        var bubble = _settings.MusicBubble;

        // Both axes are snapped to whole pixels before anything is derived from them: the frame
        // bands are sized by rounding source-pixel heights against this width, so a fractional
        // width (or a fractional content height carried through from text measurement) reopens
        // the same sub-pixel gap between the window's size and the bands' real extents that
        // GetFixedChromeHeight's matched rounding exists to close.
        Width = Math.Ceiling(MusicBubbleCanvas.ComputeBubbleWidth(track, bubble.ArtSize, bubble.Width));

        var contentHeight = Math.Ceiling(Math.Max(bubble.ArtSize, MusicBubbleCanvas.MeasureContentHeight(track)));
        var innerHeight = contentHeight + MusicBubbleCanvas.ContentMargin * 2;
        Height = innerHeight + MusicBubbleCanvas.GetFixedChromeHeight(Width);
    }

    /// <summary>
    /// Centers the bubble over the pet, but clamps X to the current monitor's working area so
    /// the box itself never runs off-screen (and its text/art with it) when the pet is near a
    /// side wall. The gap this clamping opens up between the window's own center and the pet's
    /// real X is handed to the canvas as <see cref="MusicBubbleCanvas.TailOffsetX"/>, so the tail
    /// still points at the pet by sliding within the bubble instead of the whole box staying
    /// centered on a spot the pet isn't at.
    /// </summary>
    private void Reposition()
    {
        var bounds = _engine.CurrentBounds;
        var scale = Math.Max(0.5, RenderScaling);
        var physicalW = Width * scale;
        var physicalH = Height * scale;
        var anchorX = _engine.Body.X;
        var anchorY = bounds.GroundY - _settings.MusicBubble.AnchorHeightAboveGround * scale;

        var x = anchorX - physicalW / 2.0;
        var maxX = bounds.Right - physicalW;
        if (maxX >= bounds.Left)
        {
            x = Math.Clamp(x, bounds.Left, maxX);
        }

        _canvas.TailOffsetX = (anchorX - (x + physicalW / 2.0)) / scale;
        Position = new PixelPoint((int)Math.Round(x), (int)Math.Round(anchorY - physicalH));
    }

    private static double Smoothstep(double t) => t * t * (3 - 2 * t);
}
