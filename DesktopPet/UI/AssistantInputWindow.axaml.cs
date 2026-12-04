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
/// The prompt box, unfolding downward from the functions drawer and folding back up when it is
/// done. Same "never OS-hide, park it off-screen and animate the position" approach as every
/// other window here, for the same reason: hiding a window on this backend has a history of
/// leaving it permanently invisible.
///
/// It owns no conversation state — it collects a line of text, hands it to
/// <see cref="AssistantService"/>, and reports the answer to whoever is listening.
/// </summary>
public partial class AssistantInputWindow : Window
{
    private const double AnimDurationSeconds = 0.22;

    private readonly AssistantService _assistant;
    private readonly PetSettings _settings;
    private readonly ILogger<AssistantInputWindow> _logger;

    private TextBox _promptBox = null!;
    private TextBlock _statusText = null!;
    private Button _sendButton = null!;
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

    /// <summary>Raised if an in-flight request is cancelled without a replacement prompt taking over.</summary>
    public event Action? ThinkingCancelled;

    /// <summary>Raised with the assistant's reply, so the bubble can show it above the pet.</summary>
    public event Action<AssistantAnswer>? Answered;

    public AssistantInputWindow(AssistantService assistant, IConfigurationService config, ILogger<AssistantInputWindow> logger)
    {
        _assistant = assistant;
        _settings = config.Settings;
        _logger = logger;

        InitializeComponent();

        _promptBox = this.FindControl<TextBox>("PromptBox")!;
        _statusText = this.FindControl<TextBlock>("StatusText")!;
        _sendButton = this.FindControl<Button>("SendButton")!;
        _screenToggle = this.FindControl<ToggleButton>("ScreenToggle")!;

        _sendButton.Click += (_, _) => _ = SubmitAsync();
        _promptBox.KeyDown += OnPromptKeyDown;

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

        // Sits just under the drawer when open, and hides entirely above the screen when not.
        _openY = bounds.Y + FunctionsDrawerWindow.BarHeight;
        _closedY = bounds.Y - Height;
        Position = new PixelPoint((int)x, (int)_closedY);

        _logger.LogInformation("Assistant input ready");
    }

    public bool IsOpen => _isOpen;

    public void Toggle() => AnimateTo(!_isOpen);

    public void Collapse() => AnimateTo(false);

    public void Open()
    {
        AnimateTo(true);

        // Focus has to wait for the slide to actually begin, or the box takes the caret before
        // the window is on screen and the first keystrokes land nowhere the user can see.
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

        // A second question while the first is still out cancels it: the user has plainly moved
        // on, and two answers racing to the same bubble would show whichever finished last.
        _inFlight?.Cancel();
        var cts = new CancellationTokenSource();
        _inFlight = cts;

        var forceScreen = _screenToggle.IsChecked == true;
        var willSeeScreen = forceScreen || ScreenVisionIntent.NeedsScreen(prompt);

        // Clear and fold the prompt bar immediately so the desktop is unobstructed and the user's
        // attention moves straight to the octopus showing its thinking bubble.
        _promptBox.Text = string.Empty;
        _screenToggle.IsChecked = false;
        _statusText.Text = "Enter para enviar · Esc para cerrar";
        Collapse();
        ThinkingStarted?.Invoke();

        AssistantAnswer answer;
        try
        {
            if (willSeeScreen)
            {
                // Let the 0.22s slide-up collapse finish before capturing the screen so the prompt
                // bar itself does not appear in the screenshot sent to the model.
                await Task.Delay(240, cts.Token);
            }

            answer = await _assistant.AskAsync(prompt, cts.Token, includeScreen: forceScreen);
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
