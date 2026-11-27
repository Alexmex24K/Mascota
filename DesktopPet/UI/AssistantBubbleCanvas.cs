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

    private const double FontSize = 13.0;
    private const double FooterFontSize = 10.0;
    private const double LinkFontSize = 11.0;
    private const double FooterGap = 10.0;
    private const double LinkGap = 10.0;
    private const double LinkPadX = 8.0;
    private const double LinkPadY = 5.0;

    private static readonly IBrush TextBrush = new SolidColorBrush(Color.FromRgb(0xf4, 0xee, 0xff));
    private static readonly IBrush FooterBrush = new SolidColorBrush(Color.FromRgb(0x98, 0x80, 0xb8));
    private static readonly IBrush ErrorBrush = new SolidColorBrush(Color.FromRgb(0xff, 0x8f, 0xb1));
    private static readonly IBrush LinkTextBrush = new SolidColorBrush(Color.FromRgb(0xe2, 0xc9, 0xff));
    private static readonly IBrush LinkBgBrush = new SolidColorBrush(Color.FromRgb(0x4a, 0x2a, 0x73));

    /// <summary>0 (retracted into the pet) to 1 (fully shown).</summary>
    public double Scale { get; set; }

    /// <summary>Horizontal shift of the tail so it keeps pointing at the pet when clamped on-screen.</summary>
    public double TailOffsetX { get; set; }

    /// <summary>Clickable hit area of the pixel-art link button, in window coordinates.</summary>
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

    public static double MeasureHeight(string text, string footer, string linkLabel)
    {
        var body = BuildText(text, TextBrush).Height;
        var link = linkLabel.Length == 0 ? 0 : BuildLink(linkLabel).Height + (LinkPadY * 2) + LinkGap;
        var foot = footer.Length == 0 ? 0 : BuildFooter(footer).Height + FooterGap + PixelArtFrame.Px;
        return body + link + foot + (Inset * 2) + MusicBubbleCanvas.GetFixedChromeHeight(BubbleWidth);
    }

    public static double BodyHeightBudget(double windowHeight, string footer, string linkLabel)
    {
        var link = linkLabel.Length == 0 ? 0 : BuildLink(linkLabel).Height + (LinkPadY * 2) + LinkGap;
        var foot = footer.Length == 0 ? 0 : BuildFooter(footer).Height + FooterGap + PixelArtFrame.Px;
        return windowHeight - link - foot - (Inset * 2) - MusicBubbleCanvas.GetFixedChromeHeight(BubbleWidth);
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

                // Crisp pixel-art clickable button box for the link
                using (context.PushRenderOptions(new RenderOptions { EdgeMode = EdgeMode.Aliased }))
                {
                    context.FillRectangle(PixelArtFrame.OutlineBrush, new Rect(badgeRect.X - 2, badgeRect.Y - 2, badgeRect.Width + 4, badgeRect.Height + 4));
                    context.FillRectangle(LinkBgBrush, badgeRect);
                    context.FillRectangle(PixelArtFrame.HighlightBrush, new Rect(badgeRect.X, badgeRect.Y, badgeRect.Width, 2));
                }

                context.DrawText(link, new Point(badgeRect.X + LinkPadX, badgeRect.Y + LinkPadY));
                LinkRect = badgeRect;
                y = badgeRect.Bottom;
            }
            else
            {
                LinkRect = default;
            }

            if (_footer.Length > 0)
            {
                var dividerY = y + FooterGap * 0.5;
                PixelArtFrame.DrawPixelDivider(context, left, dividerY, ContentWidth);
                context.DrawText(BuildFooter(_footer), new Point(left, dividerY + PixelArtFrame.Px + FooterGap * 0.5));
            }
        }
    }
}
