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
    private readonly PetSettings _settings;
    private readonly ILogger<MusicBubbleWindow> _logger;

    private readonly MusicBubbleCanvas _canvas = new();
    private DispatcherTimer? _timer;
    private DateTime _lastTick;
    private IntPtr _hwnd;

    private BubbleState _state = BubbleState.Hidden;
    private double _elapsed;
    private bool _started;

    public MusicBubbleWindow(PetEngineService engine, IMediaInfoService mediaService, IConfigurationService config, ILogger<MusicBubbleWindow> logger)
    {
        _engine = engine;
        _mediaService = mediaService;
        _settings = config.Settings;
        _logger = logger;

        InitializeComponent();

        var host = this.FindControl<Panel>("BubbleHost")!;
        host.Children.Add(_canvas);

        Width = _settings.MusicBubble.Width;
        _canvas.ArtSize = _settings.MusicBubble.ArtSize;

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
        _ = _mediaService.StartAsync();
    }

    private void OnTrackChanged(MediaTrackInfo track)
    {
        // Fires from a system media callback thread — every UI touch below must run on the UI thread.
        Dispatcher.UIThread.Post(() => ShowTrack(track));
    }

    private void ShowTrack(MediaTrackInfo track)
    {
        _canvas.SetTrack(track);
        ResizeToFitContent(track);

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
        _engine.Behaviour.PauseForBubble();
        _logger.LogInformation("Now playing bubble: {Title} - {Artist}", track.Title, track.Artist);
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
                    _engine.Behaviour.ResumeFromBubble();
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
    /// Grows the window tall enough for every wrapped line of every field to fit fully —
    /// never trimmed — rather than living with a fixed size that clips long titles/artists/
    /// albums. Width stays fixed; only height (and so vertical position, tail-anchored) changes.
    /// </summary>
    private void ResizeToFitContent(MediaTrackInfo track)
    {
        var bubble = _settings.MusicBubble;
        var textLeft = MusicBubbleCanvas.ContentMargin + bubble.ArtSize + MusicBubbleCanvas.ArtTextGap;
        var textWidth = Math.Max(10, Width - MusicBubbleCanvas.ContentMargin - textLeft);

        var contentHeight = Math.Max(bubble.ArtSize, MusicBubbleCanvas.MeasureContentHeight(track, textWidth));
        var bodyHeight = contentHeight + MusicBubbleCanvas.ContentMargin * 2;
        Height = bodyHeight / MusicBubbleCanvas.BodyHeightRatio;
    }

    private void Reposition()
    {
        var anchorX = _engine.Body.X;
        var anchorY = _engine.CurrentBounds.GroundY - _settings.MusicBubble.AnchorHeightAboveGround;
        Position = new PixelPoint((int)(anchorX - Width / 2.0), (int)(anchorY - Height));
    }

    private static double Smoothstep(double t) => t * t * (3 - 2 * t);
}
