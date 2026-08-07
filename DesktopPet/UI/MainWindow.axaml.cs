using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using DesktopPet.Core.Animation;
using DesktopPet.Core.Configuration;
using DesktopPet.Core.Rendering;
using DesktopPet.Services;
using Microsoft.Extensions.Logging;

namespace DesktopPet.UI;

/// <summary>
/// The transparent, borderless, always-on-top follower window. It owns no
/// simulation logic — it drives <see cref="PetEngineService.Tick"/> on a
/// render-rate timer, repositions itself in screen space to keep the pet
/// centered, toggles click-through, and hands the rest to <see cref="PetCanvas"/>.
/// </summary>
public partial class MainWindow : Window
{
    private readonly PetEngineService _engine;
    private readonly SpriteAtlas _atlas;
    private readonly PetSettings _settings;
    private readonly AvaloniaScreenBoundsProvider _boundsProvider;
    private readonly ILogger<MainWindow> _logger;

    private PetCanvas _canvas = null!;
    private DispatcherTimer? _timer;
    private DateTime _lastTick;
    private IntPtr _hwnd;
    private bool _allowClose;
    private double _topmostRecheckTimer;

    /// <summary>
    /// Re-asserting topmost only guards against a rare event (some other
    /// always-on-top window/game knocking us out of the topmost band) — it
    /// doesn't need the same cadence as input/physics, so it's throttled
    /// separately instead of firing on every one of the ~60 ticks/second.
    /// </summary>
    private const double TopmostRecheckIntervalSeconds = 1.0;

    public MainWindow(
        PetEngineService engine,
        SpriteAtlas atlas,
        IConfigurationService config,
        AvaloniaScreenBoundsProvider boundsProvider,
        ILogger<MainWindow> logger)
    {
        _engine = engine;
        _atlas = atlas;
        _settings = config.Settings;
        _boundsProvider = boundsProvider;
        _logger = logger;

        InitializeComponent();
        SetupCanvas();

        Width = _settings.WindowSize;
        Height = _settings.WindowSize;

        var exitItem = new MenuItem { Header = "Exit" };
        exitItem.Click += (_, _) =>
        {
            _allowClose = true;
            Close();
        };
        ContextMenu = new ContextMenu { ItemsSource = new[] { exitItem } };

        Opened += OnOpened;
        Closing += OnClosing;
    }

    /// <summary>
    /// The only way this window closes is the Exit menu item above. Anything
    /// else that could ask a window to close — Alt+F4, a stray WM_CLOSE,
    /// Explorer restarting — is swallowed so the pet never vanishes by accident.
    /// </summary>
    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            return;
        }

        _timer?.Stop();
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }

    private void SetupCanvas()
    {
        _canvas = new PetCanvas
        {
            Engine = _engine,
            Atlas = _atlas,
            Settings = _settings,
        };

        var host = this.FindControl<Panel>("PetHost")!;
        host.Children.Add(_canvas);

        PointerPressed += OnPointerPressed;
    }

    private void OnOpened(object? sender, EventArgs e)
    {
        _boundsProvider.Attach(this);

        var handle = TryGetPlatformHandle();
        _hwnd = handle?.Handle ?? IntPtr.Zero;
        if (_hwnd != IntPtr.Zero)
        {
            Win32WindowInterop.EnsureLayered(_hwnd);
        }

        var primary = Screens.Primary ?? Screens.All[0];
        var area = primary.WorkingArea;
        var startX = area.X + area.Width / 2.0;
        var startY = area.Y + area.Height;
        _engine.Initialize(startX, startY);

        _lastTick = DateTime.UtcNow;
        var intervalMs = 1000.0 / Math.Max(1, _settings.TargetFrameRate);
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(intervalMs), DispatcherPriority.Render, OnTick);
        _timer.Start();

        var debugText = this.FindControl<TextBlock>("DebugText")!;
        debugText.IsVisible = _settings.DebugMode;

        _logger.LogInformation("Main window opened; pet starting at ({X}, {Y})", startX, startY);
    }

    private void OnTick(object? sender, EventArgs e)
    {
        var now = DateTime.UtcNow;
        var dt = Math.Min(0.1, (now - _lastTick).TotalSeconds);
        _lastTick = now;

        _engine.Tick(dt);

        // Follows the pet's physics elevation, not just its horizontal position — otherwise a
        // jump would rise higher than this small window's own fixed viewport can contain and
        // get clipped out of view for however long it's above that height, rather than moving
        // the window itself to keep the pet in view the whole time.
        var groundLocalY = Height * RenderConstants.GroundAnchorRatio;
        var physicsHeight = Math.Max(0, _engine.CurrentBounds.GroundY - _engine.Body.Y);
        var winX = _engine.Body.X - Width / 2.0;
        var winY = _engine.CurrentBounds.GroundY - groundLocalY - physicsHeight;
        Position = new PixelPoint((int)winX, (int)winY);

        UpdateClickThrough();

        _topmostRecheckTimer += dt;
        if (_hwnd != IntPtr.Zero && _topmostRecheckTimer >= TopmostRecheckIntervalSeconds)
        {
            _topmostRecheckTimer = 0;
            Win32WindowInterop.KeepTopmost(_hwnd);
        }

        _canvas.InvalidateVisual();

        if (_settings.DebugMode)
        {
            UpdateDebugText();
        }
    }

    private void UpdateClickThrough()
    {
        if (_hwnd == IntPtr.Zero)
        {
            return;
        }

        var cursor = _engine.StateMachine.Context.Cursor;
        var local = new Point(cursor.X - Position.X, cursor.Y - Position.Y);
        var overSprite = _canvas.HitTestSprite(local);
        Win32WindowInterop.SetClickThrough(_hwnd, !overSprite);
    }

    private void UpdateDebugText()
    {
        var debugText = this.FindControl<TextBlock>("DebugText")!;
        var body = _engine.Body;
        debugText.Text =
            $"State: {_engine.StateMachine.CurrentStateId}\n" +
            $"Clip: {_engine.Animation.CurrentClipName}\n" +
            $"Pos: {body.X:0}, {body.Y:0}  Grounded: {body.IsGrounded}\n" +
            $"Particles: {_engine.Particles.ActiveParticles.Count}\n" +
            $"Cursor idle: {_engine.StateMachine.Context.CursorIdleSeconds:0.0}s\n" +
            $"HidePeek: {_engine.Behaviour.IsHidePeeking}";
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var local = e.GetPosition(_canvas);
        if (_canvas.HitTestSprite(local))
        {
            _engine.NotifyClicked();
        }
    }
}
