using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using DesktopPet.Core.Configuration;
using DesktopPet.Core.Input;
using DesktopPet.Core.Rendering;
using DesktopPet.Services;
using Microsoft.Extensions.Logging;

namespace DesktopPet.UI;

/// <summary>
/// The "Quake-style" drawer: hangs from the top-center of the primary screen, hidden above it
/// (Y &lt; 0) until <see cref="Toggle"/> slides it down, exactly the way the Windows taskbar's
/// own auto-hide/auto-reveal animates. Never OS-Hide()/Show()n — same reasoning as
/// <see cref="MusicBubbleWindow"/> and <see cref="MainWindow"/>'s house feature: it stays
/// "open" for the app's whole lifetime and is click-through while parked off-screen.
/// </summary>
public partial class FunctionsDrawerWindow : Window
{
    private readonly MainWindow _mainWindow;
    private readonly ReminderPomodoroService _reminders;
    private readonly AppPrefsStore _appPrefs;
    private readonly PetSettings _settings;
    private readonly ICursorTracker _cursorTracker;
    private readonly ILogger<FunctionsDrawerWindow> _logger;
    private readonly FunctionsDrawerCanvas _canvas = new();
    private readonly Dictionary<string, (byte[] Pixels, PixelSize Size)> _rawIcons = new();

    private const double AnimDurationSeconds = 0.22;

    /// <summary>Height of the bar itself, so sibling panels know where its underside is without guessing.</summary>
    public const double BarHeight = 52.0;

    /// <summary>Seconds the drawer stays down once left alone before it retracts by itself.</summary>
    private const double AutoHideSeconds = 4.0;

    /// <summary>
    /// How often the unattended countdown is re-evaluated. Polling the cursor beats hooking
    /// pointer-enter/leave on this window: it's click-through half the time and never receives a
    /// leave event when the pointer exits across the screen's own top edge.
    /// </summary>
    private static readonly TimeSpan AutoHidePollInterval = TimeSpan.FromMilliseconds(200);

    private DispatcherTimer? _animTimer;
    private DateTime _animStartUtc;
    private double _animFromY;
    private double _animToY;
    private bool _isOpen;
    private double _openY;
    private double _closedY;
    private IntPtr _hwnd;
    private Flyout? _flyout;
    private Flyout? _pomodoroFlyout;
    private bool _isFlyoutOpen;
    private DispatcherTimer? _autoHideTimer;
    private double _unattendedSeconds;

    /// <summary>True while the pet is in flight towards this button — nothing dismisses the drawer until it lands.</summary>
    private bool _isAwaitingPetArrival;

    public FunctionsDrawerWindow(
        MainWindow mainWindow,
        ReminderPomodoroService reminders,
        AppPrefsStore appPrefs,
        IConfigurationService config,
        ICursorTracker cursorTracker,
        ILogger<FunctionsDrawerWindow> logger)
    {
        _mainWindow = mainWindow;
        _reminders = reminders;
        _appPrefs = appPrefs;
        _settings = config.Settings;
        _cursorTracker = cursorTracker;
        _logger = logger;

        InitializeComponent();

        var host = this.FindControl<Panel>("DrawerHost")!;
        host.Children.Insert(0, _canvas);

        LoadSlotIcons();
        PixelArtFrame.PaletteChanged += ApplyIconsPalette;
        WireUpMenu();

        _mainWindow.EnteredHouse += OnPetEnteredHouse;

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

        var primary = Screens.Primary ?? Screens.All[0];
        var bounds = primary.Bounds;
        var x = bounds.X + (bounds.Width - Width) / 2.0;
        _openY = bounds.Y;
        _closedY = bounds.Y - Height;
        Position = new PixelPoint((int)x, (int)_closedY);

        _logger.LogInformation("Functions drawer ready");
    }

    /// <summary>Called from the global top-edge double-click gesture — flips open/closed.</summary>
    public void Toggle()
    {
        AnimateTo(open: !_isOpen);
    }

    private void AnimateTo(bool open)
    {
        if (_isOpen == open && _animTimer is null)
        {
            return;
        }

        _isOpen = open;
        if (open)
        {
            if (_hwnd != IntPtr.Zero)
            {
                // Clickable the instant it starts sliding down, not just once fully open.
                Win32WindowInterop.SetClickThrough(_hwnd, false);
            }

            // Without this the drawer comes down unfocused and the first click on the house is
            // swallowed activating the window, so it takes two clicks to open the menu.
            Activate();
            StartAutoHide();
        }
        else
        {
            _isAwaitingPetArrival = false;
            StopAutoHide();
            _flyout?.Hide();
            _pomodoroFlyout?.Hide();
            DrawerClosing?.Invoke();
        }

        _animTimer?.Stop();
        _animFromY = Position.Y;
        _animToY = open ? _openY : _closedY;
        _animStartUtc = DateTime.UtcNow;

        var intervalMs = 1000.0 / Math.Max(1, _settings.TargetFrameRate);
        _animTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(intervalMs), DispatcherPriority.Render, OnAnimTick);
        _animTimer.Start();
    }

    private void OnAnimTick(object? sender, EventArgs e)
    {
        var t = (DateTime.UtcNow - _animStartUtc).TotalSeconds / AnimDurationSeconds;
        var clamped = Math.Clamp(t, 0, 1);
        var eased = Smoothstep(clamped);
        var y = _animFromY + (_animToY - _animFromY) * eased;
        Position = new PixelPoint(Position.X, (int)y);

        if (clamped >= 1)
        {
            _animTimer?.Stop();
            _animTimer = null;

            if (!_isOpen && _hwnd != IntPtr.Zero)
            {
                // Only click-through once fully parked off-screen — while any part of it is
                // still visible mid-close, the house button should stay reachable.
                Win32WindowInterop.SetClickThrough(_hwnd, true);
            }
        }
    }

    private static double Smoothstep(double t) => t * t * (3 - 2 * t);

    /// <summary>Optional predicate (wired by App) that keeps the drawer and prompt open while the user is typing.</summary>
    public Func<bool>? ShouldStayOpen { get; set; }

    /// <summary>
    /// Called for every left click on the desktop, wherever it lands. A click that misses the
    /// drawer dismisses it — the same "click away to put it back" the Windows taskbar's own
    /// auto-hide flyouts have. Clicks while the duration menu or the assistant prompt is open are
    /// left alone so typing and clicking inside the prompt never dismisses it.
    /// </summary>
    public void NotifyGlobalClick(double screenX, double screenY)
    {
        if (!_isOpen || _isFlyoutOpen || _isAwaitingPetArrival || ShouldStayOpen?.Invoke() == true || IsPointOverDrawer(screenX, screenY))
        {
            return;
        }

        _logger.LogDebug("Click at ({X:0},{Y:0}) landed outside the drawer — hiding", screenX, screenY);
        AnimateTo(open: false);
    }

    private bool IsPointOverDrawer(double screenX, double screenY)
    {
        var position = Position;
        return screenX >= position.X && screenX < position.X + Width
            && screenY >= position.Y && screenY < position.Y + Height;
    }

    private void StartAutoHide()
    {
        _unattendedSeconds = 0;
        _autoHideTimer ??= new DispatcherTimer(AutoHidePollInterval, DispatcherPriority.Normal, OnAutoHideTick);
        _autoHideTimer.Start();
    }

    private void StopAutoHide()
    {
        _autoHideTimer?.Stop();
        _unattendedSeconds = 0;
    }

    private void OnAutoHideTick(object? sender, EventArgs e)
    {
        if (!_isOpen)
        {
            StopAutoHide();
            return;
        }

        // The countdown only advances while the drawer is genuinely unattended — hovering it or
        // having the duration menu open both mean the user is still mid-interaction, and pulling
        // the panel out from under them there would be worse than never hiding it at all.
        var (cursorX, cursorY) = _cursorTracker.GetCursorPosition();
        if (_isFlyoutOpen || ShouldStayOpen?.Invoke() == true || IsPointOverDrawer(cursorX, cursorY))
        {
            _unattendedSeconds = 0;
            return;
        }

        _unattendedSeconds += AutoHidePollInterval.TotalSeconds;
        if (_unattendedSeconds >= AutoHideSeconds)
        {
            _logger.LogDebug("Drawer unattended for {Seconds:0.0}s — hiding", AutoHideSeconds);
            AnimateTo(open: false);
        }
    }

    /// <summary>
    /// Wires the house button's flyout: which panel it shows depends on whether the pet is
    /// currently in the house, decided fresh every time the flyout is about to open (not once
    /// at startup) since that state can change at any point between opens.
    /// </summary>
    /// <summary>
    /// Fills the slot images from the sprites on disk. The XAML deliberately carries no Source:
    /// an <c>Image Source="/Assets/..."</c> is resolved against resources compiled into the
    /// assembly, and this project ships its sprites as plain files copied next to the executable
    /// so they can be swapped without a rebuild. Loading them the same way every other sprite in
    /// the app is loaded keeps that one rule intact.
    /// </summary>
    private void LoadSlotIcons()
    {
        foreach (var name in new[] { "house_icon", "chat_icon", "pomodoro_icon", "history_icon", "settings_icon" })
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Assets", "Sprites", $"{name}.png");
            if (!File.Exists(path))
            {
                _logger.LogWarning("Slot icon missing: {Path}", path);
                continue;
            }

            using var bmp = new Bitmap(path);
            var size = bmp.PixelSize;
            var stride = size.Width * 4;
            var pixels = new byte[stride * size.Height];
            var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
            try
            {
                bmp.CopyPixels(new PixelRect(0, 0, size.Width, size.Height), handle.AddrOfPinnedObject(), pixels.Length, stride);
            }
            finally
            {
                handle.Free();
            }

            _rawIcons[name] = (pixels, size);
        }

        ApplyIconsPalette(PixelArtFrame.CurrentPalette);
    }

    private void ApplyIconsPalette(PetThemePalette palette)
    {
        foreach (var (name, (pixels, size)) in _rawIcons)
        {
            var img = this.FindControl<Image>($"{name}Image");
            if (img is null)
            {
                continue;
            }

            var remapped = PetThemePalette.RemapBgraPixels(pixels, palette);
            var wb = new WriteableBitmap(size, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Unpremul);
            using (var fb = wb.Lock())
            {
                Marshal.Copy(remapped, 0, fb.Address, remapped.Length);
            }

            img.Source = wb;
        }
    }

    /// <summary>The house slot's duration flyout is about to open, so sibling panels can close first.</summary>
    public event Action? HouseOpening;

    /// <summary>The chat slot was pressed. The drawer does not know or care what opens.</summary>
    public event Action? AskRequested;

    /// <summary>The history slot was pressed.</summary>
    public event Action? HistoryRequested;

    /// <summary>The settings/token slot was pressed.</summary>
    public event Action? SettingsRequested;

    /// <summary>Raised when a user starts or cancels Pomodoro from the drawer so the pet can announce it.</summary>
    public event Action<string>? PomodoroMessage;

    /// <summary>The drawer itself is retracting, so any panel anchored beneath it should fold away too.</summary>
    public event Action? DrawerClosing;

    private void WireUpMenu()
    {
        var askButton = this.FindControl<Button>("AskButton")!;
        askButton.IsVisible = _settings.Assistant.Enabled;

        askButton.Click += (_, _) =>
        {
            _flyout?.Hide();
            _pomodoroFlyout?.Hide();
            _isAwaitingPetArrival = false;
            StopAutoHide();
            AskRequested?.Invoke();
        };

        this.FindControl<Button>("HistoryButton")!.Click += (_, _) =>
        {
            _flyout?.Hide();
            _pomodoroFlyout?.Hide();
            StopAutoHide();
            HistoryRequested?.Invoke();
            AnimateTo(open: false);
        };

        var settingsButton = this.FindControl<Button>("SettingsButton")!;
        settingsButton.IsVisible = _settings.Assistant.Enabled;
        settingsButton.Click += (_, _) =>
        {
            _flyout?.Hide();
            _pomodoroFlyout?.Hide();
            StopAutoHide();
            SettingsRequested?.Invoke();
            AnimateTo(open: false);
        };

        // Pomodoro slot flyout
        var pomoButton = this.FindControl<Button>("PomodoroButton")!;
        var pomoFlyout = (Flyout)pomoButton.Flyout!;
        _pomodoroFlyout = pomoFlyout;
        var pomoStatus = this.FindControl<TextBlock>("PomodoroStatusLabel")!;
        var startWorkBtn = this.FindControl<Button>("StartWorkButton")!;
        var startBreakBtn = this.FindControl<Button>("StartBreakButton")!;
        var cancelPomoBtn = this.FindControl<Button>("CancelPomodoroButton")!;

        pomoFlyout.Opening += (_, _) =>
        {
            _isFlyoutOpen = true;
            _flyout?.Hide();
            HouseOpening?.Invoke();

            startWorkBtn.Content = $"Enfoque ({_appPrefs.Current.PomodoroWorkMinutes} min)";
            startBreakBtn.Content = $"Descanso ({_appPrefs.Current.PomodoroBreakMinutes} min)";
            var active = _reminders.Phase != PomodoroPhase.Idle;
            cancelPomoBtn.IsVisible = active;
            pomoStatus.Text = _reminders.FormatStatusSummary();
        };

        pomoFlyout.Closed += (_, _) =>
        {
            _isFlyoutOpen = false;
            _unattendedSeconds = 0;
        };

        startWorkBtn.Click += (_, _) =>
        {
            var msg = _reminders.StartPomodoroWork();
            pomoFlyout.Hide();
            AnimateTo(open: false);
            PomodoroMessage?.Invoke(msg);
        };

        startBreakBtn.Click += (_, _) =>
        {
            var msg = _reminders.StartPomodoroBreak();
            pomoFlyout.Hide();
            AnimateTo(open: false);
            PomodoroMessage?.Invoke(msg);
        };

        cancelPomoBtn.Click += (_, _) =>
        {
            var msg = _reminders.CancelPomodoro();
            pomoFlyout.Hide();
            AnimateTo(open: false);
            PomodoroMessage?.Invoke(msg);
        };

        var houseButton = this.FindControl<Button>("HouseButton")!;
        var flyout = (Flyout)houseButton.Flyout!;
        _flyout = flyout;
        var sendAwayPanel = this.FindControl<StackPanel>("SendAwayPanel")!;
        var returnButton = this.FindControl<Button>("ReturnButton")!;
        var customInputPanel = this.FindControl<StackPanel>("CustomInputPanel")!;
        var customMinutesInput = this.FindControl<NumericUpDown>("CustomMinutesInput")!;
        var preset1Button = this.FindControl<Button>("Preset1Button")!;
        var preset2Button = this.FindControl<Button>("Preset2Button")!;
        var customButton = this.FindControl<Button>("CustomButton")!;
        var customConfirmButton = this.FindControl<Button>("CustomConfirmButton")!;
        var indefiniteButton = this.FindControl<Button>("IndefiniteButton")!;

        var presets = _settings.House.PresetMinutes;
        var preset1Minutes = presets.Length > 0 ? presets[0] : 30;
        var preset2Minutes = presets.Length > 1 ? presets[1] : 120;
        preset1Button.Content = FormatMinutes(preset1Minutes);
        preset2Button.Content = FormatMinutes(preset2Minutes);

        flyout.Opening += (_, _) =>
        {
            _isFlyoutOpen = true;
            HouseOpening?.Invoke();

            var inHouse = _mainWindow.IsInHouse;
            sendAwayPanel.IsVisible = !inHouse;
            returnButton.IsVisible = inHouse;
            customInputPanel.IsVisible = false;
        };

        // Whichever way the menu went away — a pick, a light dismiss, Escape — the drawer is
        // unattended again from this moment, so the countdown restarts rather than resuming
        // wherever it was before the menu opened.
        flyout.Closed += (_, _) =>
        {
            _isFlyoutOpen = false;
            _unattendedSeconds = 0;
        };

        preset1Button.Click += (_, _) => SendAwayAndClose(TimeSpan.FromMinutes(preset1Minutes));
        preset2Button.Click += (_, _) => SendAwayAndClose(TimeSpan.FromMinutes(preset2Minutes));
        customButton.Click += (_, _) => customInputPanel.IsVisible = true;
        customConfirmButton.Click += (_, _) =>
            SendAwayAndClose(TimeSpan.FromMinutes((double)(customMinutesInput.Value ?? 15)));
        indefiniteButton.Click += (_, _) => SendAwayAndClose(null);

        returnButton.Click += (_, _) =>
        {
            _mainWindow.ReturnFromHouse();
            flyout.Hide();
            AnimateTo(open: false);
        };
    }

    /// <summary>
    /// Dismisses the menu and sets the pet on its way, but deliberately leaves the drawer down:
    /// the pet is flying to this very button, and pulling it off screen now would have the pet
    /// travelling to a house that isn't there. <see cref="MainWindow.EnteredHouse"/> retracts it
    /// once the pet is actually inside.
    /// </summary>
    private void SendAwayAndClose(TimeSpan? duration)
    {
        var (houseX, houseY) = GetHouseScreenCenter();
        _isAwaitingPetArrival = true;
        StopAutoHide();

        _mainWindow.SendToHouse(duration, houseX, houseY);
        _flyout?.Hide();
    }

    private void OnPetEnteredHouse()
    {
        AnimateTo(open: false);
    }

    /// <summary>
    /// Screen position of the house button's centre — the point the pet flies to before it fades.
    /// Read off the button itself rather than assumed to be the drawer's midpoint, so it stays
    /// right once the drawer holds more than this one slot. The Y is measured against the
    /// drawer's open position rather than wherever it currently sits: this is called on the way
    /// out, with the retract animation already starting, and the pet should aim at where the
    /// button belongs rather than chase it up off the screen.
    /// </summary>
    private (double X, double Y) GetHouseScreenCenter()
    {
        var houseButton = this.FindControl<Button>("HouseButton")!;
        var centerInWindow = houseButton.TranslatePoint(
            new Point(houseButton.Bounds.Width / 2.0, houseButton.Bounds.Height / 2.0), this);

        return (
            Position.X + (centerInWindow?.X ?? Width / 2.0),
            _openY + (centerInWindow?.Y ?? Height / 2.0));
    }

    private static string FormatMinutes(int minutes) =>
        minutes % 60 == 0 && minutes >= 60 ? $"{minutes / 60} h" : $"{minutes} min";
}
