using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using DesktopPet.Core.Assistant;
using DesktopPet.Core.Configuration;
using DesktopPet.Services;
using Microsoft.Extensions.Logging;

namespace DesktopPet.UI;

/// <summary>
/// The assistant's reply, growing out of the pet exactly the way the now-playing bubble does and
/// following it around while it is up.
///
/// Unlike the music bubble it does not time out on its own: an answer is something the user asked
/// for and may still be reading, so it stays until dismissed with a click or replaced by the next
/// one. It also grows downward rather than sideways — prose wraps, so height is what varies.
/// </summary>
public partial class AssistantBubbleWindow : Window
{
    private enum BubbleState
    {
        Hidden,
        Emerging,
        Showing,
        Retracting,
    }

    private const double EmergeSeconds = 0.22;
    private const double RetractSeconds = 0.18;

    /// <summary>Never let one very long answer grow a bubble taller than this slice of the screen.</summary>
    private const double MaxHeightFraction = 0.6;

    private readonly PetEngineService _engine;
    private readonly PetSettings _settings;
    private readonly ILogger<AssistantBubbleWindow> _logger;
    private readonly AssistantBubbleCanvas _canvas = new();

    private DispatcherTimer? _timer;
    private DateTime _lastTick;
    private IntPtr _hwnd;
    private BubbleState _state = BubbleState.Hidden;
    private double _elapsed;

    public AssistantBubbleWindow(PetEngineService engine, IConfigurationService config, ILogger<AssistantBubbleWindow> logger)
    {
        _engine = engine;
        _settings = config.Settings;
        _logger = logger;

        InitializeComponent();

        this.FindControl<Panel>("BubbleHost")!.Children.Add(_canvas);
        Width = AssistantBubbleCanvas.BubbleWidth;

        PointerPressed += (_, _) => Dismiss();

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

        Position = new PixelPoint(-10000, -10000);
        _logger.LogInformation("Assistant bubble ready");
    }

    public void Show(AssistantAnswer answer)
    {
        var footer = answer.Ok
            ? $"vía {answer.ProviderName} · clic para cerrar"
            : "clic para cerrar";

        _canvas.SetAnswer(answer.Text, footer, !answer.Ok);

        var wanted = AssistantBubbleCanvas.MeasureHeight(answer.Text, footer);
        var ceiling = (Screens.Primary ?? Screens.All[0]).Bounds.Height * MaxHeightFraction;
        Height = Math.Min(wanted, ceiling);

        _state = BubbleState.Emerging;
        _elapsed = 0;
        _canvas.Scale = 0;

        if (_hwnd != IntPtr.Zero)
        {
            // Clickable so it can be dismissed; the pet itself stays reachable around it.
            Win32WindowInterop.SetClickThrough(_hwnd, false);
        }

        if (_timer is null)
        {
            var intervalMs = 1000.0 / Math.Max(1, _settings.TargetFrameRate);
            _lastTick = DateTime.UtcNow;
            _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(intervalMs), DispatcherPriority.Render, OnTick);
            _timer.Start();
        }

        Reposition();
        _logger.LogDebug("Showing an answer of {Chars} characters", answer.Text.Length);
    }

    public void Dismiss()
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
        _elapsed += dt;

        switch (_state)
        {
            case BubbleState.Emerging:
            {
                var t = Math.Clamp(_elapsed / EmergeSeconds, 0, 1);
                _canvas.Scale = Smoothstep(t);
                if (t >= 1)
                {
                    _state = BubbleState.Showing;
                }

                break;
            }

            case BubbleState.Showing:
                _canvas.Scale = 1;
                break;

            case BubbleState.Retracting:
            {
                var t = Math.Clamp(_elapsed / RetractSeconds, 0, 1);
                _canvas.Scale = 1 - Smoothstep(t);
                if (t >= 1)
                {
                    _state = BubbleState.Hidden;
                    _timer?.Stop();
                    _timer = null;
                    _canvas.Scale = 0;
                    _canvas.InvalidateVisual();
                    Position = new PixelPoint(-10000, -10000);

                    if (_hwnd != IntPtr.Zero)
                    {
                        Win32WindowInterop.SetClickThrough(_hwnd, true);
                    }

                    return;
                }

                break;
            }

            default:
                return;
        }

        Reposition();
        _canvas.InvalidateVisual();
    }

    /// <summary>
    /// Keeps the bubble over the pet and on screen. Same trick the music bubble uses: when the
    /// box has to be shoved sideways to fit, the tail slides within it so it still points at the
    /// pet rather than the whole thing staying centred on a spot the pet is not at.
    /// </summary>
    private void Reposition()
    {
        var bounds = _engine.CurrentBounds;
        var anchorX = _engine.Body.X;
        var anchorY = bounds.GroundY - _settings.MusicBubble.AnchorHeightAboveGround;

        var x = anchorX - Width / 2.0;
        var maxX = bounds.Right - Width;
        if (maxX >= bounds.Left)
        {
            x = Math.Clamp(x, bounds.Left, maxX);
        }

        _canvas.TailOffsetX = anchorX - (x + Width / 2.0);
        Position = new PixelPoint((int)x, (int)(anchorY - Height));
    }

    private static double Smoothstep(double t) => t * t * (3 - 2 * t);
}
