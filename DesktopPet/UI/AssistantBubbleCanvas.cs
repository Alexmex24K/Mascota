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
/// </summary>
public sealed class AssistantBubbleCanvas : Control
{
    public const double Inset = 12.0;
    public const double BubbleWidth = 380.0;

    private const double FontSize = 13.0;
    private const double FooterFontSize = 10.0;
    private const double FooterGap = 6.0;

    private static readonly IBrush TextBrush = new SolidColorBrush(Color.FromRgb(0xec, 0xe4, 0xf6));
    private static readonly IBrush FooterBrush = new SolidColorBrush(Color.FromRgb(0xa8, 0x94, 0xbe));
    private static readonly IBrush ErrorBrush = new SolidColorBrush(Color.FromRgb(0xe8, 0x8a, 0xa9));

    /// <summary>0 (retracted into the pet) to 1 (fully shown).</summary>
    public double Scale { get; set; }

    /// <summary>See <see cref="MusicBubbleCanvas.TailOffsetX"/> — keeps the tail pointing at the pet when the window is clamped on-screen.</summary>
    public double TailOffsetX { get; set; }

    private string _text = string.Empty;
    private string _footer = string.Empty;
    private bool _isError;

    public void SetAnswer(string text, string footer, bool isError)
    {
        _text = text;
        _footer = footer;
        _isError = isError;
    }

    /// <summary>Total window height needed for this answer, frame included.</summary>
    public static double MeasureHeight(string text, string footer)
    {
        var body = BuildText(text, TextBrush).Height;
        var foot = footer.Length == 0 ? 0 : BuildFooter(footer).Height + FooterGap;
        return body + foot + (Inset * 2) + MusicBubbleCanvas.GetFixedChromeHeight(BubbleWidth);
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

            if (_footer.Length > 0)
            {
                context.DrawText(BuildFooter(_footer), new Point(Inset, top + body.Height + FooterGap));
            }
        }
    }
}
