using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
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
        Listening,
        Thinking,
        Streaming,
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
    private readonly AssistantService _assistant;
    private readonly PetSettings _settings;
    private readonly ILogger<AssistantBubbleWindow> _logger;
    private readonly AssistantBubbleCanvas _canvas = new();

    private DispatcherTimer? _timer;
    private DateTime _lastTick;
    private IntPtr _hwnd;
    private BubbleState _state = BubbleState.Hidden;
    private double _elapsed;
    private bool _targetIsThinking;
    private bool _targetIsListening;
    private bool _targetIsStreaming;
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

    /// <summary>Full text currently shown in the bubble, copied verbatim when the user clicks Copiar.</summary>
    private string _currentBody = string.Empty;

    private AssistantAnswer? _currentAnswer;
    private CancellationTokenSource? _linkValidationCts;
    private DateTime _lastStreamRenderUtc = DateTime.MinValue;

    /// <summary>Raised when the user clicks "Seguir >" on the bubble to continue the conversation.</summary>
    public event Action? FollowUpRequested;

    public AssistantBubbleWindow(
        PetEngineService engine,
        BubbleCoordinator bubbles,
        AssistantService assistant,
        IConfigurationService config,
        ILogger<AssistantBubbleWindow> logger)
    {
        _engine = engine;
        _bubbles = bubbles;
        _assistant = assistant;
        _settings = config.Settings;
        _logger = logger;

        InitializeComponent();

        this.FindControl<Panel>("BubbleHost")!.Children.Add(_canvas);
        Width = AssistantBubbleCanvas.BubbleWidth;

        PointerPressed += (_, e) => OnPressed(e);

        PointerEntered += (_, _) => _hovered = true;
        PointerExited += (_, _) => _hovered = false;

        PixelArtFrame.PaletteChanged += _ => _canvas.InvalidateVisual();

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
        _linkValidationCts?.Cancel();
        _linkValidationCts = null;

        if (_state == BubbleState.Thinking || (_state == BubbleState.Emerging && _targetIsThinking))
        {
            _bubbles.BeginAssistant();
            return;
        }

        _linkUrl = null;
        _currentBody = string.Empty;
        _currentAnswer = null;
        _shownFor = 0;
        _hovered = false;
        _targetIsThinking = true;
        _targetIsListening = false;
        _targetIsStreaming = false;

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

    /// <summary>
    /// Displays the compact pixel-art Push-to-Talk listening indicator with a live audio meter above
    /// the octopus while the user is speaking.
    /// </summary>
    public void ShowListening(string hint)
    {
        _linkValidationCts?.Cancel();
        _linkValidationCts = null;

        _linkUrl = null;
        _currentBody = string.Empty;
        _currentAnswer = null;
        _shownFor = 0;
        _hovered = false;
        _targetIsListening = true;
        _targetIsThinking = false;
        _targetIsListening = false;
        _targetIsStreaming = false;

        _canvas.SetListening(hint);
        Width = AssistantBubbleCanvas.ListeningWidth;
        Height = AssistantBubbleCanvas.ListeningHeight;

        _state = BubbleState.Emerging;
        _elapsed = 0;
        _emergeStartScale = 0;
        _emergeDuration = 0.14;
        _canvas.Scale = 0;

        if (_hwnd != IntPtr.Zero)
        {
            Win32WindowInterop.SetClickThrough(_hwnd, true);
        }

        EnsureTimerRunning();
        Reposition();
        _bubbles.BeginAssistant();
        _logger.LogDebug("Showing voice listening indicator");
    }

    /// <summary>Updates the live audio waveform bar height and elapsed seconds while listening.</summary>
    public void UpdateListeningLevel(float rms, double elapsedSeconds)
    {
        if (!_canvas.IsListening)
        {
            return;
        }

        _canvas.AudioLevel = rms;
        _canvas.ListeningSeconds = elapsedSeconds;
    }

    /// <summary>Dismisses the listening bubble immediately when cancelled via Escape.</summary>
    public void DismissListening()
    {
        if (_state == BubbleState.Listening || (_state == BubbleState.Emerging && _targetIsListening))
        {
            Dismiss();
        }
    }

    /// <summary>
    /// Renders live SSE response tokens as soon as the first visible word arrives, expanding the
    /// thinking indicator smoothly into the answer bubble without waiting for completion.
    /// </summary>
    public void ShowStreaming(string partialText, string providerName)
    {
        if (string.IsNullOrWhiteSpace(partialText))
        {
            return;
        }

        var now = DateTime.UtcNow;
        var alreadyStreaming = _state == BubbleState.Streaming || (_state == BubbleState.Emerging && _targetIsStreaming);
        if (alreadyStreaming && (now - _lastStreamRenderUtc).TotalMilliseconds < 40)
        {
            return;
        }

        _lastStreamRenderUtc = now;
        var fromThinking = _state == BubbleState.Thinking ||
                           _state == BubbleState.Listening ||
                           (_state == BubbleState.Emerging && (_targetIsThinking || _targetIsListening));

        var ceiling = (Screens.Primary ?? Screens.All[0]).Bounds.Height * MaxHeightFraction;
        var footer = $"vía {providerName} · escribiendo…";
        var display = partialText.TrimEnd() + "▌";
        var wanted = AssistantBubbleCanvas.MeasureHeight(display, footer, string.Empty, showActions: false);
        if (wanted > ceiling)
        {
            display = AssistantBubbleCanvas.TrimToFit(
                display,
                AssistantBubbleCanvas.BodyHeightBudget(ceiling, footer, string.Empty, showActions: false));
            wanted = AssistantBubbleCanvas.MeasureHeight(display, footer, string.Empty, showActions: false);
        }

        _linkUrl = null;
        _currentBody = partialText;
        _targetIsThinking = false;
        _targetIsListening = false;
        _targetIsStreaming = true;
        _canvas.SetAnswer(display, footer, isError: false, linkLabel: string.Empty, showActions: false);
        Width = AssistantBubbleCanvas.BubbleWidth;
        var targetH = Math.Min(wanted, ceiling);
        if (Math.Abs(Height - targetH) > 1.0)
        {
            Height = targetH;
        }

        if (!alreadyStreaming)
        {
            _state = BubbleState.Emerging;
            _elapsed = 0;
            _emergeStartScale = fromThinking ? EmergeFromThinkingStartScale : 0;
            _emergeDuration = fromThinking ? EmergeFromThinkingSeconds : EmergeSeconds;
            _canvas.Scale = _emergeStartScale;
        }

        if (_hwnd != IntPtr.Zero)
        {
            Win32WindowInterop.SetClickThrough(_hwnd, true);
        }

        EnsureTimerRunning();
        Reposition();
        _bubbles.BeginAssistant();
        _canvas.InvalidateVisual();
    }

    /// <summary>Retracts the bubble only if it is currently showing the thinking or streaming indicator.</summary>
    public void DismissThinking()
    {
        if (_state is BubbleState.Thinking or BubbleState.Streaming ||
            (_state == BubbleState.Emerging && (_targetIsThinking || _targetIsStreaming)))
        {
            Dismiss();
        }
    }

    public void Show(AssistantAnswer answer)
    {
        _linkValidationCts?.Cancel();
        _linkValidationCts = null;

        var assistant = _settings.Assistant;
        var fromThinking = _state == BubbleState.Thinking ||
                           _state == BubbleState.Listening ||
                           (_state == BubbleState.Emerging && (_targetIsThinking || _targetIsListening));
        var fromStreaming = _state == BubbleState.Streaming || (_state == BubbleState.Emerging && _targetIsStreaming);

        // Only a real reply can carry a source. When PendingLink is set, we show the bubble
        // immediately (0 ms delay) and attach the verified link asynchronously in the background.
        var (body, link) = answer.Ok
            ? (answer.LinkWasVerified || answer.PendingLink is not null
                ? (answer.Text, answer.VerifiedLink)
                : AnswerLinks.Extract(answer.Text))
            : (answer.Text, null);

        if (body.Length == 0)
        {
            body = answer.Text.Trim();
        }

        var showActions = answer.Ok;
        var ceiling = (Screens.Primary ?? Screens.All[0]).Bounds.Height * MaxHeightFraction;
        var footer = BuildFooter(answer, link is not null);
        var wanted = AssistantBubbleCanvas.MeasureHeight(body, footer, link?.Label ?? string.Empty, showActions);

        if (wanted > ceiling)
        {
            link ??= AnswerLinks.SearchFor(
                answer.Question.Length > 0 ? answer.Question : body,
                assistant.SearchUrlTemplate);

            footer = BuildFooter(answer, true);
            body = AssistantBubbleCanvas.TrimToFit(
                body,
                AssistantBubbleCanvas.BodyHeightBudget(ceiling, footer, link.Label, showActions));

            wanted = AssistantBubbleCanvas.MeasureHeight(body, footer, link.Label, showActions);
            _logger.LogDebug("Answer trimmed to {Chars} characters; offering {Url}", body.Length, link.Url);
        }

        _linkUrl = link?.Url;
        _currentBody = body;
        _currentAnswer = answer;
        _targetIsThinking = false;
        _targetIsListening = false;
        _targetIsStreaming = false;
        _canvas.SetAnswer(body, footer, !answer.Ok, link?.Label ?? string.Empty, showActions);
        Width = AssistantBubbleCanvas.BubbleWidth;
        Height = Math.Min(wanted, ceiling);

        _holdSeconds = ReadingSecondsFor(body)
            + (link is null ? 0 : assistant.ReadingLinkBonusSeconds);
        _shownFor = 0;
        _hovered = false;

        if (fromStreaming)
        {
            // Already open at full scale from live streaming — transition directly to Showing without popping again.
            _state = BubbleState.Showing;
            _canvas.Scale = 1;
        }
        else
        {
            _state = BubbleState.Emerging;
            _elapsed = 0;
            _emergeStartScale = fromThinking ? EmergeFromThinkingStartScale : 0;
            _emergeDuration = fromThinking ? EmergeFromThinkingSeconds : EmergeSeconds;
            _canvas.Scale = _emergeStartScale;
        }

        if (_hwnd != IntPtr.Zero)
        {
            Win32WindowInterop.SetClickThrough(_hwnd, false);
        }

        EnsureTimerRunning();
        Reposition();
        _bubbles.BeginAssistant();
        _canvas.InvalidateVisual();

        // Validate any cited URL in the background so it never delays displaying the text.
        if (answer.Ok && link is null && answer.PendingLink is { } pending)
        {
            var linkCts = new CancellationTokenSource();
            _linkValidationCts = linkCts;
            _ = ResolvePendingLinkAsync(answer, pending, body, linkCts);
        }

        _logger.LogDebug(
            "Showing an answer of {Chars} characters for {Hold:F1}s",
            body.Length,
            _holdSeconds);
    }

    private async Task ResolvePendingLinkAsync(
        AssistantAnswer answer,
        AnswerLink pending,
        string displayedBody,
        CancellationTokenSource cts)
    {
        try
        {
            var resolved = await _assistant.ValidateLinkAsync(pending, answer.Question, cts.Token);
            if (cts.IsCancellationRequested || !ReferenceEquals(_currentAnswer, answer))
            {
                return;
            }

            Dispatcher.UIThread.Post(() =>
            {
                if (cts.IsCancellationRequested || !ReferenceEquals(_currentAnswer, answer) || _state is BubbleState.Hidden or BubbleState.Retracting)
                {
                    return;
                }

                var ceiling = (Screens.Primary ?? Screens.All[0]).Bounds.Height * MaxHeightFraction;
                var footer = BuildFooter(answer, hasLink: true);
                var body = displayedBody;
                var wanted = AssistantBubbleCanvas.MeasureHeight(body, footer, resolved.Label, showActions: true);
                if (wanted > ceiling)
                {
                    body = AssistantBubbleCanvas.TrimToFit(
                        body,
                        AssistantBubbleCanvas.BodyHeightBudget(ceiling, footer, resolved.Label, showActions: true));
                    wanted = AssistantBubbleCanvas.MeasureHeight(body, footer, resolved.Label, showActions: true);
                }

                _linkUrl = resolved.Url;
                _holdSeconds += _settings.Assistant.ReadingLinkBonusSeconds;
                _canvas.SetAnswer(body, footer, isError: false, linkLabel: resolved.Label, showActions: true);
                Height = Math.Min(wanted, ceiling);
                Reposition();
                _canvas.InvalidateVisual();
            });
        }
        catch (OperationCanceledException)
        {
            // Bubble dismissed or replaced by another answer.
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Background link validation failed");
        }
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

        var provider = string.IsNullOrWhiteSpace(answer.ProviderName) ? "pulpo" : answer.ProviderName;
        var timing = answer.ElapsedSeconds >= 0.05 ? $" ({answer.ElapsedSeconds:0.0}s)" : string.Empty;

        return hasLink
            ? $"vía {provider}{timing} · enlace abre navegador · clic para cerrar"
            : $"vía {provider}{timing} · clic para cerrar";
    }

    private void OnPressed(PointerPressedEventArgs e)
    {
        if (_state != BubbleState.Showing)
        {
            return;
        }

        var pt = e.GetPosition(this);

        if (_canvas.CopyRect != default && _canvas.CopyRect.Contains(pt))
        {
            _ = CopyAnswerToClipboardAsync();
            return;
        }

        if (_canvas.FollowUpRect != default && _canvas.FollowUpRect.Contains(pt))
        {
            Dismiss();
            FollowUpRequested?.Invoke();
            return;
        }

        if (_linkUrl is not null && _canvas.LinkRect.Contains(pt))
        {
            OpenLink(_linkUrl);
        }

        Dismiss();
    }

    private async Task CopyAnswerToClipboardAsync()
    {
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is not null && _currentBody.Length > 0)
            {
                await clipboard.SetTextAsync(_currentBody);
                _canvas.SetCopiedFeedback(true);
                // Keep bubble open briefly so the user sees the confirmation.
                _shownFor = Math.Min(_shownFor, Math.Max(0, _holdSeconds - 2.5));
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not copy answer to clipboard");
        }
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
        _linkValidationCts?.Cancel();
        _linkValidationCts = null;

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
                if (_targetIsThinking || _targetIsListening)
                {
                    _canvas.ThinkingTime += dt;
                }

                var t = Math.Clamp(_elapsed / _emergeDuration, 0, 1);
                _canvas.Scale = _emergeStartScale + (1.0 - _emergeStartScale) * Smoothstep(t);
                if (t >= 1)
                {
                    _canvas.Scale = 1;
                    if (_targetIsListening)
                    {
                        _state = BubbleState.Listening;
                    }
                    else if (_targetIsThinking)
                    {
                        _state = BubbleState.Thinking;
                    }
                    else if (_targetIsStreaming)
                    {
                        _state = BubbleState.Streaming;
                    }
                    else
                    {
                        _state = BubbleState.Showing;

                        if (_linkUrl is not null)
                        {
                            _logger.LogDebug("Link strip at {Rect} leads to {Url}", _canvas.LinkRect, _linkUrl);
                        }
                    }
                }

                break;
            }

            case BubbleState.Listening:
            case BubbleState.Thinking:
            {
                _canvas.Scale = 1;
                _canvas.ThinkingTime += dt;
                break;
            }

            case BubbleState.Streaming:
            {
                _canvas.Scale = 1;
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
