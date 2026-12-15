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
using DesktopPet.Core.StateMachine;
using DesktopPet.Core.StateMachine.States;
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
    private DispatcherTimer? _houseReturnTimer;

    /// <summary>The stages of being put away: walk over, dissolve, stay gone, dissolve back.</summary>
    private enum HousePhase
    {
        /// <summary>Out and about; nothing house-related in progress.</summary>
        None,

        /// <summary>Walking along the ground towards the house button.</summary>
        WalkingHome,

        /// <summary>Standing under the house, fading out.</summary>
        FadingOut,

        /// <summary>Away: nothing drawn, click-through, engine frozen.</summary>
        Away,

        /// <summary>Let back out, fading back in.</summary>
        FadingIn,
    }

    /// <summary>Seconds the dissolve takes in either direction — long enough to read as vanishing rather than as a dropped frame.</summary>
    private const double HouseFadeSeconds = 0.55;

    private HousePhase _housePhase = HousePhase.None;
    private double _houseFadeElapsed;
    private double _houseFadeFrom = 1.0;
    private double _houseTargetX;
    private double _houseTargetY;
    private TimeSpan? _pendingHouseDuration;

    /// <summary>
    /// True from the moment it's sent away until it's back out — the walk over and the dissolve
    /// included, so reopening the drawer mid-trip offers to call it back rather than to send an
    /// already-departing pet away a second time.
    /// </summary>
    public bool IsInHouse => _housePhase is HousePhase.WalkingHome or HousePhase.FadingOut or HousePhase.Away;

    /// <summary>
    /// Raised the moment the pet has finished its trip and dissolved into the house. The drawer
    /// listens so it can stay on screen for the whole journey and only retract once the pet is
    /// actually inside — retracting on the click that started the trip would leave the pet flying
    /// toward a house that is no longer there.
    /// </summary>
    public event Action? EnteredHouse;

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

        var exitItem = new MenuItem { Header = Helpers.SystemLanguage.ExitLabel };
        exitItem.Click += (_, _) => RequestExit();
        ContextMenu = new ContextMenu { ItemsSource = new[] { exitItem } };

        Opened += OnOpened;
        Closing += OnClosing;
    }

    /// <summary>
    /// The only sanctioned way to end the app — the right-click Exit menu item
    /// and the tray icon's Exit item both funnel through here.
    /// </summary>
    public void RequestExit()
    {
        _allowClose = true;
        Close();
    }

    /// <summary>
    /// The only way this window closes is <see cref="RequestExit"/>. Anything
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
            Win32WindowInterop.HideFromAltTab(_hwnd);
        }

        var screens = _boundsProvider.GetAvailableScreens();
        var initialBounds = screens.Count > 0
            ? screens[0].Bounds
            : new Core.Physics.PhysicsBounds(0, 1920, 1040);
        var startX = (initialBounds.Left + initialBounds.Right) / 2.0;
        var startY = initialBounds.GroundY;
        _engine.Initialize(startX, startY);

        _lastTick = DateTime.UtcNow;
        var intervalMs = 1000.0 / Math.Max(1, _settings.TargetFrameRate);
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(intervalMs), DispatcherPriority.Render, OnTick);
        _timer.Start();

        var debugText = this.FindControl<TextBlock>("DebugText")!;
        debugText.IsVisible = _settings.DebugMode;

        _logger.LogInformation("Main window opened; pet starting at ({X}, {Y})", startX, startY);
    }

    /// <summary>
    /// Starts sending the pet away. It doesn't disappear here — it travels in a straight line to
    /// the house button (whose screen position <see cref="FunctionsDrawerWindow"/> hands over)
    /// and only dissolves once it arrives; see <see cref="UpdateHousePhase"/> for the rest of the
    /// trip. The countdown likewise doesn't start until it's actually inside, so "30 minutes"
    /// means thirty minutes in the house rather than thirty minus however long the trip took.
    /// </summary>
    public void SendToHouse(TimeSpan? duration, double houseScreenX, double houseScreenY)
    {
        _houseReturnTimer?.Stop();
        _houseReturnTimer = null;

        _pendingHouseDuration = duration;
        _houseTargetX = houseScreenX;
        _houseTargetY = ResolveHouseFeetY(houseScreenY);
        _housePhase = HousePhase.WalkingHome;
        _canvas.IsHidden = false;
        _canvas.FadeAlpha = 1.0;

        _engine.StateMachine.ForceTransition(
            PetStateId.GoingHome,
            new StateParameters { TargetX = _houseTargetX, TargetY = _houseTargetY });

        _logger.LogInformation(
            "Heading home to ({TargetX:0},{TargetY:0}) from ({FromX:0},{FromY:0}) — {Distance:0}px to travel, for {Duration}",
            _houseTargetX,
            _houseTargetY,
            _engine.Body.X,
            _engine.Body.Y,
            Distance(_engine.Body.X, _engine.Body.Y, _houseTargetX, _houseTargetY),
            duration?.ToString() ?? "indefinitely");
    }

    /// <summary>
    /// Turns the house button's centre into the feet position the pet should fly to.
    /// <see cref="Physics.PhysicsBody.Y"/> is the feet, so centring the pet on the button means
    /// aiming half a sprite below it — but the drawer sits only a couple of dozen pixels from the
    /// top of the screen and the pet is several times taller than that, so a true centring would
    /// push most of it off-screen. The climb is therefore capped where the pet's head meets the
    /// screen's top edge: as close under the button as it can get while staying wholly visible.
    /// </summary>
    private double ResolveHouseFeetY(double houseScreenY)
    {
        var spriteHeight = _atlas.GetClip("Idle").FrameRects[0].Height * _settings.SpriteScale * Math.Max(0.5, RenderScaling);
        var screenTop = (Screens.Primary ?? Screens.All[0]).Bounds.Y;

        return Math.Max(houseScreenY + spriteHeight / 2.0, screenTop + spriteHeight);
    }

    private static double Distance(double x1, double y1, double x2, double y2)
    {
        var dx = x2 - x1;
        var dy = y2 - y1;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    /// <summary>
    /// Arrived. Nothing is drawn, the window goes fully click-through, and <see cref="OnTick"/>
    /// stops driving the engine entirely — physics, behaviour and animation all just freeze in
    /// place rather than being torn down, since nothing else touches that state between ticks.
    /// Never calls Window.Hide()/Show(): this backend has a known landmine where hiding a window
    /// from within its own lifecycle can leave it permanently invisible (see MusicBubbleWindow's
    /// own OnOpened comment), so "hidden" is simulated at the canvas/click-through level instead.
    /// </summary>
    private void EnterHouse()
    {
        _housePhase = HousePhase.Away;
        _canvas.FadeAlpha = 0;
        _canvas.IsHidden = true;
        _canvas.InvalidateVisual();

        if (_hwnd != IntPtr.Zero)
        {
            Win32WindowInterop.SetClickThrough(_hwnd, true);
        }

        if (_pendingHouseDuration is { } span)
        {
            _houseReturnTimer = new DispatcherTimer { Interval = span };
            _houseReturnTimer.Tick += (_, _) => ReturnFromHouse();
            _houseReturnTimer.Start();
        }

        _logger.LogInformation("Tucked into the house for {Duration}", _pendingHouseDuration?.ToString() ?? "indefinitely");
        EnteredHouse?.Invoke();
    }

    /// <summary>
    /// Brings the pet back out, fading in from wherever the dissolve currently sits and forcing a
    /// clean Idle instead of resuming whatever state it was frozen mid-animation in — the same
    /// "wake up fresh" treatment Sleeping gets, since picking back up mid-Jumping/Walking after
    /// an arbitrarily long freeze would look wrong. Also valid mid-trip: calling it back while
    /// it's still walking over simply cancels the errand, and since nothing has faded yet the
    /// fade-in it runs is a no-op that leaves the pet fully visible throughout.
    /// </summary>
    public void ReturnFromHouse()
    {
        if (_housePhase is HousePhase.None or HousePhase.FadingIn)
        {
            return;
        }

        var wasFullyAway = _housePhase == HousePhase.Away;

        _houseReturnTimer?.Stop();
        _houseReturnTimer = null;
        _pendingHouseDuration = null;

        _canvas.IsHidden = false;
        _houseFadeFrom = _canvas.FadeAlpha;
        _houseFadeElapsed = 0;
        _housePhase = HousePhase.FadingIn;

        // Leaving GoingHome hands the body back to physics, so this has to come first or the
        // reposition below would be undone by the state's own exit.
        _engine.StateMachine.ForceTransition(PetStateId.Idle, StateParameters.None);

        if (wasFullyAway)
        {
            // It's parked up at the drawer and completely invisible, so setting it back down on
            // the floor now reads as walking back out of the house. Left where it was, it would
            // instead fade in near the ceiling and immediately plummet.
            _engine.Body.X = _houseTargetX;
            _engine.Body.Y = _engine.CurrentBounds.GroundY;
            _engine.Body.IsGrounded = true;
        }

        _logger.LogInformation("Coming back out of the house");
    }

    /// <summary>
    /// Advances whichever leg of the trip is running. Arrival is measured against the pet's own
    /// X rather than asked of <see cref="GoingHomeState"/> so this stays true even if something
    /// else forced the pet out of that state behind our back.
    /// </summary>
    private void UpdateHousePhase(double deltaSeconds)
    {
        switch (_housePhase)
        {
            case HousePhase.WalkingHome:
                if (Distance(_engine.Body.X, _engine.Body.Y, _houseTargetX, _houseTargetY) <= GoingHomeState.ArrivalTolerance)
                {
                    _houseFadeFrom = _canvas.FadeAlpha;
                    _houseFadeElapsed = 0;
                    _housePhase = HousePhase.FadingOut;
                }

                break;

            case HousePhase.FadingOut:
            {
                var t = AdvanceHouseFade(deltaSeconds, target: 0);
                if (t >= 1)
                {
                    EnterHouse();
                }

                break;
            }

            case HousePhase.FadingIn:
            {
                var t = AdvanceHouseFade(deltaSeconds, target: 1);
                if (t >= 1)
                {
                    _canvas.FadeAlpha = 1.0;
                    _housePhase = HousePhase.None;
                }

                break;
            }
        }
    }

    /// <summary>Eases <see cref="PetCanvas.FadeAlpha"/> from wherever the dissolve started toward <paramref name="target"/>, and reports progress 0..1.</summary>
    private double AdvanceHouseFade(double deltaSeconds, double target)
    {
        _houseFadeElapsed += deltaSeconds;
        var t = Math.Clamp(_houseFadeElapsed / HouseFadeSeconds, 0, 1);
        _canvas.FadeAlpha = _houseFadeFrom + (target - _houseFadeFrom) * Smoothstep(t);
        return t;
    }

    private static double Smoothstep(double t) => t * t * (3 - 2 * t);

    private void OnTick(object? sender, EventArgs e)
    {
        var now = DateTime.UtcNow;
        var dt = Math.Min(0.1, (now - _lastTick).TotalSeconds);
        _lastTick = now;

        // Only the fully-away leg freezes the engine — the walk over and both dissolves still
        // need physics, animation and the window following along as normal.
        if (_housePhase == HousePhase.Away)
        {
            return;
        }

        _engine.Tick(dt);
        UpdateHousePhase(dt);

        // Follows the pet's physics elevation, converting logical DIP dimensions through
        // RenderScaling into physical screen pixels so the feet sit cleanly on top of the taskbar
        // at 100%, 125%, 150%, and 200% Windows scaling.
        var (winX, winY) = Win32MonitorBoundsReader.ComputePetWindowPosition(
            _engine.Body.X,
            _engine.Body.Y,
            _engine.CurrentBounds.GroundY,
            Width,
            Height,
            RenderConstants.GroundAnchorRatio,
            RenderScaling);
        Position = new PixelPoint(winX, winY);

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
        var (lx, ly) = Win32MonitorBoundsReader.ScreenToLocalDip(cursor.X, cursor.Y, Position.X, Position.Y, RenderScaling);
        var overSprite = _canvas.HitTestSprite(new Point(lx, ly));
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
