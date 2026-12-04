using System;
using System.Diagnostics;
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
        Thinking,
        Showing,
        Retracting,
    }

    private const double EmergeSeconds = 0.22;
    private const double EmergeFromThinkingSeconds = 0.20;
    private const double EmergeFromThinkingStartScale = 0.35;
    private const double RetractSeconds = 0.18;

    /// <summary>Never let one very long answer grow a bubble taller than this slice of the screen.</summary>
    private const double MaxHeightFraction = 0.6;

    private readonly PetEngineService _engine;
    private readonly BubbleCoordinator _bubbles;
    private readonly PetSettings _settings;
    private readonly ILogger<AssistantBubbleWindow> _logger;
    private readonly AssistantBubbleCanvas _canvas = new();

    private DispatcherTimer? _timer;
    private DateTime _lastTick;
    private IntPtr _hwnd;
    private BubbleState _state = BubbleState.Hidden;
    private double _elapsed;
    private bool _targetIsThinking;
    private double _emergeStartScale;
    private double _emergeDuration = EmergeSeconds;

    /// <summary>Seconds spent at full size so far, which is what the reading estimate is measured against.</summary>
    private double _shownFor;

    /// <summary>Reading time granted to the answer currently on screen.</summary>
    private double _holdSeconds;

    /// <summary>Whether the pointer is resting on the bubble, which freezes the countdown.</summary>
    private bool _hovered;

    /// <summary>Where the link line currently leads, or null when this answer carries no link.</summary>
    private string? _linkUrl;

    public AssistantBubbleWindow(
        PetEngineService engine,
        BubbleCoordinator bubbles,
        IConfigurationService config,
        ILogger<AssistantBubbleWindow> logger)
    {
        _engine = engine;
        _bubbles = bubbles;
        _settings = config.Settings;
        _logger = logger;

        InitializeComponent();

        this.FindControl<Panel>("BubbleHost")!.Children.Add(_canvas);
        Width = AssistantBubbleCanvas.BubbleWidth;

        PointerPressed += (_, e) => OnPressed(e);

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

    /// <summary>
    /// Pops up a compact WhatsApp-style three-dot thinking indicator above the pet while the
    /// assistant waits for the remote model. Reuses this same window so the incoming reply can
    /// expand cleanly out of the tail without flicker or releasing the pet's pause.
    /// </summary>
    public void ShowThinking()
    {
        if (_state == BubbleState.Thinking || (_state == BubbleState.Emerging && _targetIsThinking))
        {
            _bubbles.BeginAssistant();
            return;
        }

        _linkUrl = null;
        _shownFor = 0;
        _hovered = false;
        _targetIsThinking = true;

        _canvas.SetThinking();
        Width = AssistantBubbleCanvas.ThinkingWidth;
        Height = AssistantBubbleCanvas.ThinkingHeight;

        _state = BubbleState.Emerging;
        _elapsed = 0;
        _emergeStartScale = 0;
        _emergeDuration = EmergeSeconds;
        _canvas.Scale = 0;

        if (_hwnd != IntPtr.Zero)
        {
            // Stay click-through while thinking so the user can keep working normally on desktop.
            Win32WindowInterop.SetClickThrough(_hwnd, true);
        }

        EnsureTimerRunning();
        Reposition();
        _bubbles.BeginAssistant();
        _logger.LogDebug("Showing assistant thinking indicator");
    }

    /// <summary>Retracts the bubble only if it is currently showing the thinking indicator.</summary>
    public void DismissThinking()
    {
        if (_state == BubbleState.Thinking || (_state == BubbleState.Emerging && _targetIsThinking))
        {
            Dismiss();
        }
    }

    public void Show(AssistantAnswer answer)
    {
        var assistant = _settings.Assistant;
        var fromThinking = _state == BubbleState.Thinking || (_state == BubbleState.Emerging && _targetIsThinking);

        // Only a real reply can carry a source. When AssistantService already extracted and
        // reachability-checked the link, reuse that result rather than re-extracting an unverified
        // URL on the UI thread.
        var (body, link) = answer.Ok
            ? (answer.LinkWasVerified
                ? (answer.Text, answer.VerifiedLink)
                : AnswerLinks.Extract(answer.Text))
            : (answer.Text, null);

        if (body.Length == 0)
        {
            // The whole reply was a bare URL; keep it visible rather than showing an empty frame.
            body = answer.Text.Trim();
        }

        var ceiling = (Screens.Primary ?? Screens.All[0]).Bounds.Height * MaxHeightFraction;
        var footer = BuildFooter(answer, link is not null);
        var wanted = AssistantBubbleCanvas.MeasureHeight(body, footer, link?.Label ?? string.Empty);

        if (wanted > ceiling)
        {
            // Too long for the frame. It used to be drawn past the edge and quietly lost; now it
            // is cut to what fits, and cutting is only acceptable if the rest is still reachable —
            // so an answer that cited nothing gets a search for the question that prompted it.
            link ??= AnswerLinks.SearchFor(
                answer.Question.Length > 0 ? answer.Question : body,
                assistant.SearchUrlTemplate);

            footer = BuildFooter(answer, true);
            body = AssistantBubbleCanvas.TrimToFit(
                body,
                AssistantBubbleCanvas.BodyHeightBudget(ceiling, footer, link.Label));

            wanted = AssistantBubbleCanvas.MeasureHeight(body, footer, link.Label);
            _logger.LogDebug("Answer trimmed to {Chars} characters; offering {Url}", body.Length, link.Url);
        }

        _linkUrl = link?.Url;
        _targetIsThinking = false;
        _canvas.SetAnswer(body, footer, !answer.Ok, link?.Label ?? string.Empty);
        Width = AssistantBubbleCanvas.BubbleWidth;
        Height = Math.Min(wanted, ceiling);

        _holdSeconds = ReadingSecondsFor(body)
            + (link is null ? 0 : assistant.ReadingLinkBonusSeconds);
        _shownFor = 0;
        _hovered = false;

        _state = BubbleState.Emerging;
        _elapsed = 0;
        _emergeStartScale = fromThinking ? EmergeFromThinkingStartScale : 0;
        _emergeDuration = fromThinking ? EmergeFromThinkingSeconds : EmergeSeconds;
        _canvas.Scale = _emergeStartScale;

        if (_hwnd != IntPtr.Zero)
        {
            // Clickable so it can be dismissed; the pet itself stays reachable around it.
            Win32WindowInterop.SetClickThrough(_hwnd, false);
        }

        EnsureTimerRunning();
        Reposition();

        // Stand still while the answer is up, and ask the music bubble to step aside if it is
        // currently occupying the anchor above the pet.
        _bubbles.BeginAssistant();

        _logger.LogDebug(
            "Showing an answer of {Chars} characters for {Hold:F1}s",
            body.Length,
            _holdSeconds);
    }

    private void EnsureTimerRunning()
    {
        if (_timer is not null)
        {
            return;
        }

        var intervalMs = 1000.0 / Math.Max(1, _settings.TargetFrameRate);
        _lastTick = DateTime.UtcNow;
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(intervalMs), DispatcherPriority.Render, OnTick);
        _timer.Start();
    }

    private static string BuildFooter(AssistantAnswer answer, bool hasLink)
    {
        if (!answer.Ok)
        {
            return "clic para cerrar";
        }

        // Spelled out only when it is needed: with a link on screen, "clic para cerrar" alone
        // would suggest that clicking the link closes the bubble too.
        return hasLink
            ? $"vía {answer.ProviderName} · el enlace abre el navegador · clic para cerrar"
            : $"vía {answer.ProviderName} · clic para cerrar";
    }

    /// <summary>
    /// A click on the link line opens it; anywhere else closes the bubble. Opening also closes it,
    /// since the browser is about to take the foreground and leaving the bubble behind it is just
    /// litter.
    /// </summary>
    private void OnPressed(PointerPressedEventArgs e)
    {
        if (_state != BubbleState.Showing)
        {
            return;
        }

        if (_linkUrl is not null && _canvas.LinkRect.Contains(e.GetPosition(this)))
        {
            OpenLink(_linkUrl);
        }

        Dismiss();
    }

    /// <summary>
    /// Hands the address to whatever the user has set as their browser. Already checked to be
    /// http(s) by <see cref="AnswerLinks"/> before it ever got this far.
    /// </summary>
    private void OpenLink(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            _logger.LogInformation("Opened {Url} from an answer", url);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not open {Url}", url);
        }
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
                if (_targetIsThinking)
                {
                    _canvas.ThinkingTime += dt;
                }

                var t = Math.Clamp(_elapsed / _emergeDuration, 0, 1);
                _canvas.Scale = _emergeStartScale + (1.0 - _emergeStartScale) * Smoothstep(t);
                if (t >= 1)
                {
                    _canvas.Scale = 1;
                    if (_targetIsThinking)
                    {
                        _state = BubbleState.Thinking;
                    }
                    else
                    {
                        _state = BubbleState.Showing;

                        // Logged once per answer, after the first layout — the strip's position is not
                        // known until the prose above it has actually been measured.
                        if (_linkUrl is not null)
                        {
                            _logger.LogDebug("Link strip at {Rect} leads to {Url}", _canvas.LinkRect, _linkUrl);
                        }
                    }
                }

                break;
            }

            case BubbleState.Thinking:
            {
                _canvas.Scale = 1;
                _canvas.ThinkingTime += dt;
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
                if (_canvas.IsThinking)
                {
                    _canvas.ThinkingTime += dt;
                }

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

                    // Back to whatever it was up to before the question.
                    _bubbles.EndAssistant();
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
