using System;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace DesktopPet.UI;

/// <summary>
/// Draws the assistant's reply in the same 16-bit <see cref="PixelArtFrame"/> speech bubble used
/// by <see cref="MusicBubbleCanvas"/>, sized around wrapped prose, with a pixel-art clickable
/// link badge and a crisp pixel divider above the footer.
/// </summary>
public sealed class AssistantBubbleCanvas : Control
{
    public const double Inset = 16.0;
    public const double BubbleWidth = 390.0;

    /// <summary>Compact WhatsApp-style thinking bubble dimensions locked to the 2px art grid (44x23 art px).</summary>
    public const double ThinkingWidth = 88.0;
    public const double ThinkingHeight = 46.0;

    /// <summary>Compact pixel-art Push-to-Talk listening bubble locked to the 2px art grid.</summary>
    public const double ListeningWidth = 232.0;
    public const double ListeningHeight = 62.0;

    /// <summary>Full wave cycle for the three thinking dots (in seconds).</summary>
    public const double ThinkingCycleSeconds = 1.05;

    /// <summary>Phase stagger between consecutive dots so they bounce in a left-to-right wave.</summary>
    public const double ThinkingDotStaggerSeconds = 0.18;

    /// <summary>Duration of each individual dot's upward hop before returning to rest.</summary>
    public const double ThinkingDotBounceSeconds = 0.42;

    private const double FontSize = 13.0;
    private const double FooterFontSize = 10.0;
    private const double LinkFontSize = 11.0;
    private const double FooterGap = 10.0;
    private const double LinkGap = 10.0;
    private const double LinkPadX = 8.0;
    private const double LinkPadY = 5.0;
    private const double ActionsGap = 10.0;
    private const double ActionBtnHeight = 24.0;
    private const double ActionBtnPadX = 10.0;
    private const double ActionBtnSpacing = 8.0;

    private static readonly IBrush TextBrush = PixelArtFrame.LightTextBrush;
    private static readonly IBrush FooterBrush = PixelArtFrame.PurpleBrush;
    private static readonly IBrush ErrorBrush = new SolidColorBrush(Color.FromRgb(0xff, 0x8f, 0xb1));
    private static readonly IBrush RecDotBrush = new SolidColorBrush(Color.FromRgb(0xff, 0x4d, 0x6d));
    private static readonly IBrush RecDotDimBrush = new SolidColorBrush(Color.FromRgb(0x99, 0x26, 0x3d));
    private static readonly IBrush LinkTextBrush = PixelArtFrame.IceBlueBrush;
    private static readonly IBrush LinkBgBrush = PixelArtFrame.ElevatedBrush;

    /// <summary>0 (retracted into the pet) to 1 (fully shown).</summary>
    public double Scale { get; set; }

    /// <summary>Horizontal shift of the tail so it keeps pointing at the pet when clamped on-screen.</summary>
    public double TailOffsetX { get; set; }

    /// <summary>Elapsed animation time (seconds) driving the three bouncing dots while thinking.</summary>
    public double ThinkingTime { get; set; }

    /// <summary>Whether the canvas is currently rendering the compact thinking indicator.</summary>
    public bool IsThinking => _isThinking;

    /// <summary>Whether the canvas is currently rendering the live Push-to-Talk listening indicator.</summary>
    public bool IsListening => _isListening;

    /// <summary>Normalized live microphone level (0..1) while listening.</summary>
    public float AudioLevel { get; set; }

    /// <summary>Elapsed recording seconds while listening.</summary>
    public double ListeningSeconds { get; set; }

    /// <summary>Clickable hit area of the pixel-art link button, in window coordinates.</summary>
    public Rect LinkRect { get; private set; }

    /// <summary>Clickable hit area of the pixel-art Copy button, in window coordinates.</summary>
    public Rect CopyRect { get; private set; }

    /// <summary>Clickable hit area of the pixel-art Follow-up button, in window coordinates.</summary>
    public Rect FollowUpRect { get; private set; }

    private string _text = string.Empty;
    private string _footer = string.Empty;
    private string _linkLabel = string.Empty;
    private bool _isError;
    private bool _isThinking;
    private bool _isListening;
    private string _listeningHint = string.Empty;
    private bool _showActions;
    private bool _copiedFeedback;

    public void SetThinking()
    {
        _isThinking = true;
        _isListening = false;
        ThinkingTime = 0;
        _text = string.Empty;
        _footer = string.Empty;
        _linkLabel = string.Empty;
        _isError = false;
        _showActions = false;
        _copiedFeedback = false;
        LinkRect = default;
        CopyRect = default;
        FollowUpRect = default;
    }

    public void SetListening(string hint)
    {
        _isListening = true;
        _isThinking = false;
        ThinkingTime = 0;
        AudioLevel = 0;
        ListeningSeconds = 0;
        _listeningHint = hint;
        _text = string.Empty;
        _footer = string.Empty;
        _linkLabel = string.Empty;
        _isError = false;
        _showActions = false;
        _copiedFeedback = false;
        LinkRect = default;
        CopyRect = default;
        FollowUpRect = default;
    }

    public void SetAnswer(string text, string footer, bool isError, string linkLabel, bool showActions = true)
    {
        _isThinking = false;
        _isListening = false;
        _text = text;
        _footer = footer;
        _isError = isError;
        _linkLabel = linkLabel;
        _showActions = showActions && !isError;
        _copiedFeedback = false;
        LinkRect = default;
        CopyRect = default;
        FollowUpRect = default;
    }

    public void SetCopiedFeedback(bool copied)
    {
        _copiedFeedback = copied;
        InvalidateVisual();
    }

    /// <summary>
    /// Computes the discrete upward bounce (0..3 art pixels on the 2px grid) for one of the three
    /// WhatsApp-style thinking dots at <paramref name="elapsedSeconds"/>.
    /// </summary>
    public static int ComputeThinkingDotLift(double elapsedSeconds, int dotIndex)
    {
        if (dotIndex < 0 || dotIndex > 2)
        {
            return 0;
        }

        var phase = elapsedSeconds % ThinkingCycleSeconds;
        if (phase < 0)
        {
            phase += ThinkingCycleSeconds;
        }

        var local = phase - dotIndex * ThinkingDotStaggerSeconds;
        if (local < 0 || local >= ThinkingDotBounceSeconds)
        {
            return 0;
        }

        var wave = Math.Sin((local / ThinkingDotBounceSeconds) * Math.PI);
        return Math.Clamp((int)Math.Round(wave * 3.0), 0, 3);
    }

    public static double MeasureHeight(string text, string footer, string linkLabel, bool showActions = false)
    {
        var body = BuildText(text, TextBrush).Height;
        var link = linkLabel.Length == 0 ? 0 : BuildLink(linkLabel).Height + (LinkPadY * 2) + LinkGap;
        var actions = showActions ? ActionBtnHeight + ActionsGap : 0;
        var foot = footer.Length == 0 ? 0 : BuildFooter(footer).Height + FooterGap + PixelArtFrame.Px;
        return body + link + actions + foot + (Inset * 2) + MusicBubbleCanvas.GetFixedChromeHeight(BubbleWidth);
    }

    public static double BodyHeightBudget(double windowHeight, string footer, string linkLabel, bool showActions = false)
    {
        var link = linkLabel.Length == 0 ? 0 : BuildLink(linkLabel).Height + (LinkPadY * 2) + LinkGap;
        var actions = showActions ? ActionBtnHeight + ActionsGap : 0;
        var foot = footer.Length == 0 ? 0 : BuildFooter(footer).Height + FooterGap + PixelArtFrame.Px;
        return windowHeight - link - actions - foot - (Inset * 2) - MusicBubbleCanvas.GetFixedChromeHeight(BubbleWidth);
    }

    public static string TrimToFit(string text, double budget)
    {
        if (budget <= 0 || BuildText(text, TextBrush).Height <= budget)
        {
            return text;
        }

        var boundaries = WordBoundaries(text);
        var low = 0;
        var high = boundaries.Length - 1;
        var best = 0;

        while (low <= high)
        {
            var mid = (low + high) / 2;
            var candidate = text[..boundaries[mid]].TrimEnd() + "…";

            if (BuildText(candidate, TextBrush).Height <= budget)
            {
                best = boundaries[mid];
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }

        return best == 0
            ? text[..Math.Min(text.Length, 60)].TrimEnd() + "…"
            : text[..best].TrimEnd() + "…";
    }

    private static int[] WordBoundaries(string text)
    {
        var points = new System.Collections.Generic.List<int>();

        for (var i = 1; i < text.Length; i++)
        {
            if (char.IsWhiteSpace(text[i - 1]) && !char.IsWhiteSpace(text[i]))
            {
                points.Add(i);
            }
        }

        points.Add(text.Length);
        return points.ToArray();
    }

    private static double ContentWidth => BubbleWidth - ((PixelArtFrame.BorderThickness + Inset) * 2);

    private static FormattedText BuildText(string text, IBrush brush)
    {
        var typeface = new Typeface("Consolas", FontStyle.Normal, FontWeight.Normal);
        return new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, FontSize, brush)
        {
            MaxTextWidth = ContentWidth,
        };
    }

    private static FormattedText BuildFooter(string footer)
    {
        var typeface = new Typeface("Consolas", FontStyle.Normal, FontWeight.Normal);
        return new FormattedText(footer, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, FooterFontSize, FooterBrush)
        {
            MaxTextWidth = ContentWidth,
        };
    }

    private static FormattedText BuildLink(string label)
    {
        var typeface = new Typeface("Consolas", FontStyle.Normal, FontWeight.Bold);
        return new FormattedText($"> {label}", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, LinkFontSize, LinkTextBrush)
        {
            MaxTextWidth = Math.Max(40, ContentWidth - (LinkPadX * 2)),
        };
    }

    private static FormattedText BuildActionLabel(string label, IBrush brush)
    {
        var typeface = new Typeface("Consolas", FontStyle.Normal, FontWeight.Bold);
        return new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 11.0, brush);
    }

    private static void DrawActionButton(DrawingContext context, Rect rect, FormattedText label, bool highlighted)
    {
        using (context.PushRenderOptions(new RenderOptions { EdgeMode = EdgeMode.Aliased }))
        {
            context.FillRectangle(PixelArtFrame.OutlineBrush, new Rect(rect.X - 2, rect.Y - 2, rect.Width + 4, rect.Height + 4));
            context.FillRectangle(highlighted ? PixelArtFrame.PurpleBrush : PixelArtFrame.ElevatedBrush, rect);
            context.FillRectangle(highlighted ? PixelArtFrame.IceBlueBrush : PixelArtFrame.ShadowPurpleBrush, new Rect(rect.X, rect.Y, rect.Width, 2));
        }

        var textX = rect.X + (rect.Width - label.Width) / 2.0;
        var textY = rect.Y + (rect.Height - label.Height) / 2.0;
        context.DrawText(label, new Point(textX, textY));
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        if (Scale <= 0.001 || (!_isThinking && !_isListening && _text.Length == 0))
        {
            return;
        }

        var bounds = Bounds;
        var anchor = new Point(bounds.Width / 2.0, bounds.Height);
        var transform =
            Matrix.CreateTranslation(-anchor.X, -anchor.Y) *
            Matrix.CreateScale(Scale, Scale) *
            Matrix.CreateTranslation(anchor.X, anchor.Y);

        using (context.PushTransform(transform))
        using (context.PushOpacity(Math.Clamp(Scale * 1.4, 0, 1)))
        {
            MusicBubbleCanvas.DrawFrameInto(context, bounds, TailOffsetX);

            if (_isListening)
            {
                LinkRect = default;
                CopyRect = default;
                FollowUpRect = default;
                DrawListeningMeter(context, bounds);
                return;
            }

            if (_isThinking)
            {
                LinkRect = default;
                CopyRect = default;
                FollowUpRect = default;
                DrawThinkingDots(context, bounds);
                return;
            }

            var left = PixelArtFrame.BorderThickness + Inset;
            var top = MusicBubbleCanvas.GetTopBandHeightFor(bounds.Width) + Inset;

            var body = BuildText(_text, _isError ? ErrorBrush : TextBrush);
            context.DrawText(body, new Point(left, top));

            var y = top + body.Height;

            if (_linkLabel.Length > 0)
            {
                var link = BuildLink(_linkLabel);
                var badgeY = Math.Round(y + LinkGap);
                var badgeW = Math.Round(Math.Min(ContentWidth, link.Width + (LinkPadX * 2)));
                var badgeH = Math.Round(link.Height + (LinkPadY * 2));
                var badgeRect = new Rect(Math.Round(left), badgeY, badgeW, badgeH);

                // Crisp 2px-grid pixel-art clickable button box for the link
                using (context.PushRenderOptions(new RenderOptions { EdgeMode = EdgeMode.Aliased }))
                {
                    context.FillRectangle(PixelArtFrame.OutlineBrush, new Rect(badgeRect.X - 2, badgeRect.Y - 2, badgeRect.Width + 4, badgeRect.Height + 4));
                    context.FillRectangle(LinkBgBrush, badgeRect);
                    context.FillRectangle(PixelArtFrame.PurpleBrush, new Rect(badgeRect.X, badgeRect.Y, badgeRect.Width, 2));
                }

                context.DrawText(link, new Point(badgeRect.X + LinkPadX, badgeRect.Y + LinkPadY));
                LinkRect = badgeRect;
                y = badgeRect.Bottom;
            }
            else
            {
                LinkRect = default;
            }

            if (_showActions)
            {
                var btnY = Math.Round(y + ActionsGap);
                var copyLabel = _copiedFeedback ? "Copiado!" : "Copiar";
                var copyText = BuildActionLabel(copyLabel, _copiedFeedback ? TextBrush : LinkTextBrush);
                var copyW = Math.Round(copyText.Width + ActionBtnPadX * 2);
                var copyRect = new Rect(Math.Round(left), btnY, copyW, ActionBtnHeight);
                DrawActionButton(context, copyRect, copyText, highlighted: _copiedFeedback);
                CopyRect = copyRect;

                var followText = BuildActionLabel("Seguir >", TextBrush);
                var followW = Math.Round(followText.Width + ActionBtnPadX * 2);
                var followRect = new Rect(copyRect.Right + ActionBtnSpacing, btnY, followW, ActionBtnHeight);
                DrawActionButton(context, followRect, followText, highlighted: false);
                FollowUpRect = followRect;

                y = copyRect.Bottom;
            }
            else
            {
                CopyRect = default;
                FollowUpRect = default;
            }

            if (_footer.Length > 0)
            {
                var dividerY = y + FooterGap * 0.5;
                PixelArtFrame.DrawPixelDivider(context, left, dividerY, ContentWidth);
                context.DrawText(BuildFooter(_footer), new Point(left, dividerY + PixelArtFrame.Px + FooterGap * 0.5));
            }
        }
    }

    private void DrawThinkingDots(DrawingContext context, Rect bounds)
    {
        const double px = PixelArtFrame.Px;

        // Three 4x4 art-pixel dots with 4 art-pixel horizontal gaps = 20 art pixels total width.
        var startX = Math.Floor(((bounds.Width - px * 20) / 2.0) / px) * px;
        var baseY = px * 8; // Resting baseline inside the 36px-tall box (y = 16..24; peak lift = 10..18).

        using (context.PushRenderOptions(new RenderOptions { EdgeMode = EdgeMode.Aliased }))
        {
            for (var i = 0; i < 3; i++)
            {
                var lift = ComputeThinkingDotLift(ThinkingTime, i);
                var x = startX + i * px * 8;
                var y = baseY - lift * px;

                IBrush mainBrush;
                IBrush coreBrush;
                if (lift >= 3)
                {
                    mainBrush = PixelArtFrame.IceBlueBrush;
                    coreBrush = PixelArtFrame.LightTextBrush;
                }
                else if (lift == 2)
                {
                    mainBrush = PixelArtFrame.PurpleBrush;
                    coreBrush = PixelArtFrame.IceBlueBrush;
                }
                else if (lift == 1)
                {
                    mainBrush = PixelArtFrame.PurpleBrush;
                    coreBrush = PixelArtFrame.PurpleBrush;
                }
                else
                {
                    mainBrush = PixelArtFrame.ShadowPurpleBrush;
                    coreBrush = PixelArtFrame.PurpleBrush;
                }

                // Crisp 4x4 art-pixel rounded dot (2x4 + 4x2 without outer corners)
                context.FillRectangle(mainBrush, new Rect(x + px, y, px * 2, px * 4));
                context.FillRectangle(mainBrush, new Rect(x, y + px, px * 4, px * 2));

                if (lift >= 2)
                {
                    context.FillRectangle(coreBrush, new Rect(x + px, y + px, px * 2, px * 2));
                }
                else
                {
                    context.FillRectangle(coreBrush, new Rect(x + px, y + px, px, px));
                }
            }
        }
    }

    private void DrawListeningMeter(DrawingContext context, Rect bounds)
    {
        const double px = PixelArtFrame.Px;
        var left = PixelArtFrame.BorderThickness + 10.0;
        var top = MusicBubbleCanvas.GetTopBandHeightFor(bounds.Width) + 8.0;

        using (context.PushRenderOptions(new RenderOptions { EdgeMode = EdgeMode.Aliased }))
        {
            // Pulsing 4x4 art-pixel REC dot
            var pulseOn = ((int)(ThinkingTime * 3.0) % 2) == 0;
            var dotBrush = pulseOn ? RecDotBrush : RecDotDimBrush;
            var dotX = Math.Floor(left / px) * px;
            var dotY = Math.Floor((top + 4) / px) * px;
            context.FillRectangle(dotBrush, new Rect(dotX + px, dotY, px * 2, px * 4));
            context.FillRectangle(dotBrush, new Rect(dotX, dotY + px, px * 4, px * 2));

            // 5 live pixel-art equalizer bars locked to the 2px grid
            var barStartX = dotX + px * 6;
            var barBaseY = dotY + px * 5;
            var level = Math.Clamp(AudioLevel, 0.08f, 1.0f);
            double[] weights = { 0.55, 0.85, 1.0, 0.8, 0.5 };

            for (var i = 0; i < weights.Length; i++)
            {
                var wave = 0.72 + 0.28 * Math.Sin(ThinkingTime * 11.0 + i * 1.15);
                var blocks = Math.Clamp((int)Math.Round(level * weights[i] * wave * 6.0), 1, 6);
                var bx = barStartX + i * px * 3;
                var bh = blocks * px;
                var by = barBaseY - bh;
                var brush = blocks >= 5
                    ? PixelArtFrame.IceBlueBrush
                    : blocks >= 3
                        ? PixelArtFrame.PurpleBrush
                        : PixelArtFrame.ShadowPurpleBrush;
                context.FillRectangle(brush, new Rect(bx, by, px * 2, bh));
            }
        }

        var textX = left + 52.0;
        var headerTypeface = new Typeface("Consolas", FontStyle.Normal, FontWeight.Bold);
        var header = new FormattedText(
            $"Escuchando {ListeningSeconds:0.0}s",
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            headerTypeface,
            12.0,
            TextBrush);
        context.DrawText(header, new Point(textX, top));

        var subTypeface = new Typeface("Consolas", FontStyle.Normal, FontWeight.Normal);
        var sub = new FormattedText(
            string.IsNullOrWhiteSpace(_listeningHint) ? "suelta para enviar · Esc" : _listeningHint,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            subTypeface,
            10.0,
            LinkTextBrush);
        context.DrawText(sub, new Point(textX, top + 16.0));
    }
}
