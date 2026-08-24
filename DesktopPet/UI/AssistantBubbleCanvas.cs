using System;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace DesktopPet.UI;

/// <summary>
/// Draws the assistant's reply in the same pixel-art speech frame the now-playing bubble uses,
/// but sized around wrapped prose instead of three fixed lines. Reuses
/// <see cref="MusicBubbleCanvas"/>'s frame drawing wholesale rather than copying it, so the two
/// bubbles cannot drift apart visually.
///
/// An answer too long for the frame is cut down to what fits rather than drawn past the edge, and
/// can carry a link line the window turns into a click — see <see cref="LinkRect"/>.
/// </summary>
public sealed class AssistantBubbleCanvas : Control
{
    public const double Inset = 12.0;
    public const double BubbleWidth = 380.0;

    private const double FontSize = 13.0;
    private const double FooterFontSize = 10.0;
    private const double LinkFontSize = 11.0;
    private const double FooterGap = 6.0;
    private const double LinkGap = 8.0;

    /// <summary>Widens the clickable strip beyond the glyphs, since a one-line target is a mean thing to aim at.</summary>
    private const double LinkPadding = 4.0;

    private static readonly IBrush TextBrush = new SolidColorBrush(Color.FromRgb(0xec, 0xe4, 0xf6));
    private static readonly IBrush FooterBrush = new SolidColorBrush(Color.FromRgb(0xa8, 0x94, 0xbe));
    private static readonly IBrush ErrorBrush = new SolidColorBrush(Color.FromRgb(0xe8, 0x8a, 0xa9));

    /// <summary>The palette's light accent, already used for highlights elsewhere in the app.</summary>
    private static readonly IBrush LinkBrush = new SolidColorBrush(Color.FromRgb(0x96, 0x6e, 0xc8));

    /// <summary>0 (retracted into the pet) to 1 (fully shown).</summary>
    public double Scale { get; set; }

    /// <summary>See <see cref="MusicBubbleCanvas.TailOffsetX"/> — keeps the tail pointing at the pet when the window is clamped on-screen.</summary>
    public double TailOffsetX { get; set; }

    /// <summary>
    /// Where the link line was last drawn, in window coordinates, or an empty rect when there is
    /// no link. The window hit-tests clicks against this; it is written during rendering because
    /// that is the only place the real laid-out height of the body is known.
    /// </summary>
    public Rect LinkRect { get; private set; }

    private string _text = string.Empty;
    private string _footer = string.Empty;
    private string _linkLabel = string.Empty;
    private bool _isError;

    public void SetAnswer(string text, string footer, bool isError, string linkLabel)
    {
        _text = text;
        _footer = footer;
        _isError = isError;
        _linkLabel = linkLabel;
        LinkRect = default;
    }

    /// <summary>Total window height needed for this answer, frame included.</summary>
    public static double MeasureHeight(string text, string footer, string linkLabel)
    {
        var body = BuildText(text, TextBrush).Height;
        var link = linkLabel.Length == 0 ? 0 : BuildLink(linkLabel).Height + LinkGap;
        var foot = footer.Length == 0 ? 0 : BuildFooter(footer).Height + FooterGap;
        return body + link + foot + (Inset * 2) + MusicBubbleCanvas.GetFixedChromeHeight(BubbleWidth);
    }

    /// <summary>
    /// The tallest the prose itself may be for the whole bubble to fit in <paramref name="windowHeight"/>.
    /// </summary>
    public static double BodyHeightBudget(double windowHeight, string footer, string linkLabel)
    {
        var link = linkLabel.Length == 0 ? 0 : BuildLink(linkLabel).Height + LinkGap;
        var foot = footer.Length == 0 ? 0 : BuildFooter(footer).Height + FooterGap;
        return windowHeight - link - foot - (Inset * 2) - MusicBubbleCanvas.GetFixedChromeHeight(BubbleWidth);
    }

    /// <summary>
    /// Cuts <paramref name="text"/> down to the last whole word that still fits in
    /// <paramref name="budget"/>, ending it with an ellipsis so the reader can see something was
    /// left out. Returns the text untouched when it already fits.
    ///
    /// Cutting on a word boundary rather than a character matters more than it looks: a paragraph
    /// severed mid-word reads as a rendering fault, while one that ends on "…" reads as a
    /// deliberate summary with more behind it.
    /// </summary>
    public static string TrimToFit(string text, double budget)
    {
        if (budget <= 0 || BuildText(text, TextBrush).Height <= budget)
        {
            return text;
        }

        // Binary search the word boundaries: laying out text is far too costly to walk one word
        // at a time down a long answer.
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

        // Nothing whole fits — better a hard cut than an empty bubble.
        return best == 0
            ? text[..Math.Min(text.Length, 60)].TrimEnd() + "…"
            : text[..best].TrimEnd() + "…";
    }

    /// <summary>Offsets just past each run of whitespace, plus the end, as candidate cut points.</summary>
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

    private static FormattedText BuildText(string text, IBrush brush)
    {
        var typeface = new Typeface("Consolas", FontStyle.Normal, FontWeight.Normal);
        return new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, FontSize, brush)
        {
            MaxTextWidth = BubbleWidth - (Inset * 2),
        };
    }

    private static FormattedText BuildFooter(string footer)
    {
        var typeface = new Typeface("Consolas", FontStyle.Normal, FontWeight.Normal);
        return new FormattedText(footer, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, FooterFontSize, FooterBrush)
        {
            MaxTextWidth = BubbleWidth - (Inset * 2),
        };
    }

    private static FormattedText BuildLink(string label)
    {
        var typeface = new Typeface("Consolas", FontStyle.Normal, FontWeight.Bold);
        return new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, LinkFontSize, LinkBrush)
        {
            MaxTextWidth = BubbleWidth - (Inset * 2),
        };
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        if (Scale <= 0.001 || _text.Length == 0)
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

            var top = MusicBubbleCanvas.GetTopBandHeightFor(bounds.Width) + Inset;

            var body = BuildText(_text, _isError ? ErrorBrush : TextBrush);
            context.DrawText(body, new Point(Inset, top));

            var y = top + body.Height;

            if (_linkLabel.Length > 0)
            {
                var link = BuildLink(_linkLabel);
                var linkY = y + LinkGap;
                context.DrawText(link, new Point(Inset, linkY));

                // Underlined by hand: a coloured line alone does not read as "clickable", and
                // FormattedText has no decoration of its own to switch on.
                var rule = linkY + link.Height - 1;
                context.DrawLine(
                    new Pen(LinkBrush, 1),
                    new Point(Inset, rule),
                    new Point(Inset + link.Width, rule));

                LinkRect = new Rect(
                    Inset - LinkPadding,
                    linkY - LinkPadding,
                    link.Width + (LinkPadding * 2),
                    link.Height + (LinkPadding * 2));

                y = linkY + link.Height;
            }
            else
            {
                LinkRect = default;
            }

            if (_footer.Length > 0)
            {
                context.DrawText(BuildFooter(_footer), new Point(Inset, y + FooterGap));
            }
        }
    }
}
