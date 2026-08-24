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
/// following it around while it is up. It grows downward rather than sideways — prose wraps, so
/// height is what varies.
///
/// How long it stays is measured from the answer rather than fixed, because no single hold can be
/// right for both a four-word reply and a paragraph: whichever number is chosen, it either snatches
/// the long one away half-read or leaves the short one on the desktop long after it was taken in.
/// So the bubble gets the time an average reader needs for the words actually in it — see
/// <see cref="ReadingSecondsFor"/> — with a click closing it sooner and a resting pointer holding
/// it open.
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

    /// <summary>Seconds spent at full size so far, which is what the reading estimate is measured against.</summary>
    private double _shownFor;

    /// <summary>Reading time granted to the answer currently on screen.</summary>
    private double _holdSeconds;

    /// <summary>Whether the pointer is resting on the bubble, which freezes the countdown.</summary>
    private bool _hovered;

    public AssistantBubbleWindow(PetEngineService engine, IConfigurationService config, ILogger<AssistantBubbleWindow> logger)
    {
        _engine = engine;
        _settings = config.Settings;
        _logger = logger;

        InitializeComponent();

        this.FindControl<Panel>("BubbleHost")!.Children.Add(_canvas);
        Width = AssistantBubbleCanvas.BubbleWidth;

        PointerPressed += (_, _) => Dismiss();

        // No average is right for every reader, so resting the pointer on the bubble stops the
        // clock outright. Were these never to fire on this backend, the countdown simply runs as
        // estimated — which is the behaviour being asked for anyway, so the fallback is harmless.
        PointerEntered += (_, _) => _hovered = true;
        PointerExited += (_, _) => _hovered = false;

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

        _holdSeconds = ReadingSecondsFor(answer.Text);
        _shownFor = 0;
        _hovered = false;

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
        _logger.LogDebug(
            "Showing an answer of {Chars} characters for {Hold:F1}s",
            answer.Text.Length,
            _holdSeconds);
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

    /// <summary>
    /// How long an average reader needs for this answer. The rate is configurable and defaults to
    /// 238 wpm, the figure a meta-analysis of 190 studies puts on adult silent reading of
    /// non-fiction prose; the 300 wpm quoted more often is measurably optimistic, and erring slow
    /// is the right direction when reading too slowly only costs a few idle seconds while reading
    /// too fast costs the answer itself. A fixed moment is added on top for noticing the bubble at
    /// all, since it appears beside whatever the user was already looking at rather than in front
    /// of them.
    /// </summary>
    private double ReadingSecondsFor(string text)
    {
        var assistant = _settings.Assistant;
        var rate = assistant.ReadingWordsPerMinute > 0 ? assistant.ReadingWordsPerMinute : 238.0;
        var seconds = assistant.ReadingNoticeSeconds + CountWords(text) / rate * 60.0;

        // The ceiling is guarded against a settings file that left it below the floor, so a
        // hand-edited config cannot turn this into an exception.
        var floor = assistant.ReadingMinSeconds;
        return Math.Clamp(seconds, floor, Math.Max(floor, assistant.ReadingMaxSeconds));
    }

    /// <summary>Counts runs of non-whitespace, so repeated spaces and line breaks do not inflate the total.</summary>
    private static int CountWords(string text)
    {
        var words = 0;
        var insideWord = false;

        foreach (var character in text)
        {
            if (char.IsWhiteSpace(character))
            {
                insideWord = false;
            }
            else if (!insideWord)
            {
                insideWord = true;
                words++;
            }
        }

        return words;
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
            {
                _canvas.Scale = 1;

                // The clock only runs while nobody is holding the bubble open.
                if (!_hovered)
                {
                    _shownFor += dt;
                    if (_shownFor >= _holdSeconds)
                    {
                        Dismiss();
                    }
                }

                break;
            }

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
