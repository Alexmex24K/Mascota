using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using DesktopPet.Core.Assistant;
using DesktopPet.Core.Configuration;
using DesktopPet.Services;
using Microsoft.Extensions.Logging;

namespace DesktopPet.UI;

/// <summary>
/// The prompt box, unfolding downward from the functions drawer and folding back up immediately on
/// submit so focus moves right to the octopus's thinking/streaming bubble. Supports Fast Mode,
/// Screen Vision, New Thread (context reset without erasing history), and instant local
/// Pomodoro/Reminder commands.
/// </summary>
public partial class AssistantInputWindow : Window
{
    private const double AnimDurationSeconds = 0.22;

    private readonly AssistantService _assistant;
    private readonly ReminderPomodoroService _reminders;
    private readonly ActionConfirmWindow _confirmWindow;
    private readonly AppPrefsStore _appPrefs;
    private readonly PetSettings _settings;
    private readonly ILogger<AssistantInputWindow> _logger;

    private TextBox _promptBox = null!;
    private TextBlock _statusText = null!;
    private Button _sendButton = null!;
    private Button _newThreadButton = null!;
    private ToggleButton _fastToggle = null!;
    private ToggleButton _screenToggle = null!;

    private DispatcherTimer? _animTimer;
    private DateTime _animStartUtc;
    private double _animFromY;
    private double _animToY;
    private bool _isOpen;
    private double _openY;
    private double _closedY;
    private IntPtr _hwnd;
    private CancellationTokenSource? _inFlight;

    /// <summary>Raised immediately when a prompt is dispatched so the pet can show its thinking bubble.</summary>
    public event Action? ThinkingStarted;

    /// <summary>Raised on the UI thread as SSE streaming tokens arrive from the AI model.</summary>
    public event Action<string, string>? StreamUpdated;

    /// <summary>Raised if an in-flight request is cancelled without a replacement prompt taking over.</summary>
    public event Action? ThinkingCancelled;

    /// <summary>Raised with the assistant's reply (or instant local Pomodoro/reminder confirmation).</summary>
    public event Action<AssistantAnswer>? Answered;

    public AssistantInputWindow(
        AssistantService assistant,
        ReminderPomodoroService reminders,
        ActionConfirmWindow confirmWindow,
        AppPrefsStore appPrefs,
        IConfigurationService config,
        ILogger<AssistantInputWindow> logger)
    {
        _assistant = assistant;
        _reminders = reminders;
        _confirmWindow = confirmWindow;
        _appPrefs = appPrefs;
        _settings = config.Settings;
        _logger = logger;

        InitializeComponent();

        _promptBox = this.FindControl<TextBox>("PromptBox")!;
        _statusText = this.FindControl<TextBlock>("StatusText")!;
        _sendButton = this.FindControl<Button>("SendButton")!;
        _newThreadButton = this.FindControl<Button>("NewThreadButton")!;
        _fastToggle = this.FindControl<ToggleButton>("FastToggle")!;
        _screenToggle = this.FindControl<ToggleButton>("ScreenToggle")!;

        _fastToggle.IsChecked = _appPrefs.Current.FastModeDefault;

        _sendButton.Click += (_, _) => _ = SubmitAsync();
        _newThreadButton.Click += (_, _) => StartNewThread();
        _promptBox.KeyDown += OnPromptKeyDown;

        RefreshStatusHint();
        Opened += OnOpened;
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);

    public void RefreshStatusHint()
    {
        var hk = _appPrefs.Current.GlobalHotkey;
        _statusText.Text = string.IsNullOrWhiteSpace(hk) ? "Enter · Esc" : $"{hk} · Esc";
    }

    private void StartNewThread()
    {
        _assistant.History.StartNewThread();
        _statusText.Text = "Nuevo hilo listo ✓";
        _promptBox.Focus();
    }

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

        _openY = bounds.Y + FunctionsDrawerWindow.BarHeight;
        _closedY = bounds.Y - Height;
        Position = new PixelPoint((int)x, (int)_closedY);

        _logger.LogInformation("Assistant input ready");
    }

    public bool IsOpen => _isOpen;

    public void Toggle()
    {
        if (_isOpen)
        {
            Collapse();
        }
        else
        {
            Open();
        }
    }

    public void Collapse() => AnimateTo(false);

    public void Open()
    {
        _fastToggle.IsChecked = _appPrefs.Current.FastModeDefault;
        RefreshStatusHint();
        AnimateTo(true);

        Dispatcher.UIThread.Post(
            () =>
            {
                Activate();
                _promptBox.Focus();
                _promptBox.SelectAll();
            },
            DispatcherPriority.Background);
    }

    private void OnPromptKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            _ = SubmitAsync();
            return;
        }

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Collapse();
        }
    }

    private async Task SubmitAsync()
    {
        var prompt = _promptBox.Text ?? string.Empty;
        if (prompt.Trim().Length == 0)
        {
            return;
        }

        // Instant local Pomodoro & reminder commands execute in 0 ms without spending an API call.
        var localReply = _reminders.TryHandlePrompt(prompt);
        if (localReply is not null)
        {
            _promptBox.Text = string.Empty;
            _screenToggle.IsChecked = false;
            Collapse();
            Answered?.Invoke(new AssistantAnswer(true, localReply, "pomodoro", prompt, LinkWasVerified: true));
            return;
        }

        _inFlight?.Cancel();
        var cts = new CancellationTokenSource();
        _inFlight = cts;

        var forceScreen = _screenToggle.IsChecked == true;
        var fastMode = _fastToggle.IsChecked == true;
        var willSeeScreen = forceScreen || ScreenVisionIntent.NeedsScreen(prompt);

        _promptBox.Text = string.Empty;
        _screenToggle.IsChecked = false;
        RefreshStatusHint();
        Collapse();
        ThinkingStarted?.Invoke();

        AssistantAnswer answer;
        try
        {
            if (willSeeScreen)
            {
                // Let the 0.22s slide-up collapse finish before capturing the active monitor.
                await Task.Delay(230, cts.Token);
            }

            answer = await _assistant.AskStreamAsync(
                prompt,
                (partial, providerName) => Dispatcher.UIThread.Post(() =>
                {
                    if (!cts.IsCancellationRequested && ReferenceEquals(_inFlight, cts))
                    {
                        StreamUpdated?.Invoke(partial, providerName);
                    }
                }),
                cts.Token,
                includeScreen: forceScreen,
                fastMode: fastMode,
                confirmAsync: req => Dispatcher.UIThread.InvokeAsync(() => _confirmWindow.ConfirmAsync(req)),
                onToolStatus: status => Dispatcher.UIThread.Post(() =>
                {
                    if (!cts.IsCancellationRequested && ReferenceEquals(_inFlight, cts))
                    {
                        StreamUpdated?.Invoke(status, "pulpo");
                    }
                }));
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(_inFlight, cts))
            {
                _inFlight = null;
                ThinkingCancelled?.Invoke();
            }

            return;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "The assistant threw while answering");
            answer = new AssistantAnswer(false, "Algo fallo al preguntar.", null);
        }
        finally
        {
            if (ReferenceEquals(_inFlight, cts))
            {
                _inFlight = null;
            }
        }

        if (cts.IsCancellationRequested)
        {
            return;
        }

        Answered?.Invoke(answer);
    }

    private void AnimateTo(bool open)
    {
        if (_isOpen == open && _animTimer is null)
        {
            return;
        }

        _isOpen = open;

        if (open && _hwnd != IntPtr.Zero)
        {
            Win32WindowInterop.SetClickThrough(_hwnd, false);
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
        Position = new PixelPoint(Position.X, (int)(_animFromY + (_animToY - _animFromY) * eased));

        if (clamped < 1)
        {
            return;
        }

        _animTimer?.Stop();
        _animTimer = null;

        if (!_isOpen && _hwnd != IntPtr.Zero)
        {
            Win32WindowInterop.SetClickThrough(_hwnd, true);
        }
    }

    private static double Smoothstep(double t) => t * t * (3 - 2 * t);
}
