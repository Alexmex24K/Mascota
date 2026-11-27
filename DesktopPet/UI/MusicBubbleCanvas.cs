using System;
using System.Globalization;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using DesktopPet.Core.Media;

namespace DesktopPet.UI;

/// <summary>
/// Draws the "now playing" bubble using the shared 16-bit <see cref="PixelArtFrame"/> speech
/// bubble chrome, a pixel-art recessed frame around the album cover, a pixel music-note header,
/// and three crisp single-line metadata fields. Width grows sideways to fit long titles without
/// ever distorting the fixed pixel-art corners or tail.
/// </summary>
public sealed class MusicBubbleCanvas : Control
{
    public const double ContentMargin = 14.0;
    public const double ArtTextGap = 12.0;
    public const double LineGap = 3.0;

    /// <summary>Bubble width floor so album art and short track names always sit comfortably.</summary>
    public const double MinBubbleWidth = 210.0;

    private const double HeaderFontSize = 10;
    private const double HeaderGap = 4.0;
    private const double TitleFontSize = 14;
    private const double ArtistFontSize = 12;
    private const double AlbumFontSize = 11;

    private static readonly IBrush HeaderBrush = new SolidColorBrush(Color.FromRgb(0xb8, 0x8e, 0xf2));
    private static readonly IBrush TitleBrush = new SolidColorBrush(Color.FromRgb(0xf4, 0xee, 0xff));
    private static readonly IBrush ArtistBrush = new SolidColorBrush(Color.FromRgb(0xcb, 0xb4, 0xe8));
    private static readonly IBrush AlbumBrush = new SolidColorBrush(Color.FromRgb(0x98, 0x80, 0xb8));

    /// <summary>Stand-in pixel-art cover when a track has no artwork from the OS or online catalogues.</summary>
    private static readonly Bitmap? Placeholder = LoadSprite("album_placeholder.png");

    /// <summary>0 (fully retracted into the pet) to 1 (fully shown). Scales the whole bubble from its tail tip.</summary>
    public double Scale { get; set; }

    public double ArtSize { get; set; } = 80;

    /// <summary>Horizontal shift of the speech tail so it keeps pointing at the pet when clamped on-screen.</summary>
    public double TailOffsetX { get; set; }

    private MediaTrackInfo? _track;
    private Bitmap? _art;

    public void SetTrack(MediaTrackInfo track)
    {
        _track = track;
        _art = track.Thumbnail;
    }

    public void SetArt(Bitmap? art)
    {
        _art = art;
    }

    public static double MeasureContentHeight(MediaTrackInfo track)
    {
        var headerHeight = MeasureNaturalHeight("SONANDO", HeaderFontSize, FontWeight.Bold) + HeaderGap;
        var titleHeight = MeasureNaturalHeight(track.Title, TitleFontSize, FontWeight.Bold);
        var albumHeight = MeasureNaturalHeight(track.Album, AlbumFontSize, FontWeight.Normal);
        var artistHeight = MeasureNaturalHeight(track.Artist, ArtistFontSize, FontWeight.Normal);

        var lines = 0;
        if (titleHeight > 0) lines++;
        if (albumHeight > 0) lines++;
        if (artistHeight > 0) lines++;

        var gaps = Math.Max(0, lines - 1) * LineGap;
        return headerHeight + titleHeight + albumHeight + artistHeight + gaps;
    }

    private static double MeasureNaturalHeight(string text, double fontSize, FontWeight weight)
    {
        return string.IsNullOrEmpty(text) ? 0 : MeasureNatural(text, fontSize, weight).Height;
    }

    public static double ComputeBubbleWidth(MediaTrackInfo track, double artSize, double minWidth)
    {
        var textLeft = PixelArtFrame.BorderThickness + ContentMargin + artSize + ArtTextGap;
        var headerWidth = 14 + MeasureNaturalWidth("SONANDO", HeaderFontSize, FontWeight.Bold);
        var neededTextWidth = Math.Max(
            headerWidth,
            Math.Max(
                MeasureNaturalWidth(track.Title, TitleFontSize, FontWeight.Bold),
                Math.Max(
                    MeasureNaturalWidth(track.Album, AlbumFontSize, FontWeight.Normal),
                    MeasureNaturalWidth(track.Artist, ArtistFontSize, FontWeight.Normal))));

        var desired = textLeft + neededTextWidth + ContentMargin + PixelArtFrame.BorderThickness;
        return Math.Max(desired, Math.Max(MinBubbleWidth, minWidth));
    }

    private static double MeasureNaturalWidth(string text, double fontSize, FontWeight weight)
    {
        return string.IsNullOrEmpty(text) ? 0 : MeasureNatural(text, fontSize, weight).Width;
    }

    private static FormattedText MeasureNatural(string text, double fontSize, FontWeight weight)
    {
        var typeface = new Typeface("Consolas", FontStyle.Normal, weight);
        return new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, fontSize, TitleBrush);
    }

    private static Bitmap? LoadSprite(string fileName)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", "Sprites", fileName);
        return File.Exists(path) ? new Bitmap(path) : null;
    }

    /// <summary>Fixed vertical chrome height (top outline/bevel + bottom outline/bevel + stepped tail).</summary>
    public static double GetFixedChromeHeight(double windowWidth) => PixelArtFrame.FixedBubbleChromeHeight;

    /// <summary>Top chrome height (outline + inner bevel).</summary>
    public static double GetTopBandHeightFor(double windowWidth) => PixelArtFrame.TopChromeHeight;

    /// <summary>Shared pixel-art speech bubble frame renderer.</summary>
    public static void DrawFrameInto(DrawingContext context, Rect bounds, double tailOffsetX) =>
        PixelArtFrame.DrawSpeechBubble(context, bounds, tailOffsetX);

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        if (Scale <= 0.001)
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
            DrawFrameInto(context, bounds, TailOffsetX);

            if (_track is null)
            {
                return;
            }

            var left = PixelArtFrame.BorderThickness + ContentMargin;
            var contentTop = GetTopBandHeightFor(bounds.Width) + ContentMargin;

            var textBlockHeight = MeasureContentHeight(_track);
            var contentHeight = Math.Max(ArtSize, textBlockHeight);

            var cover = _art ?? Placeholder;
            var artTop = contentTop + (contentHeight - ArtSize) / 2.0;
            var artRect = new Rect(left, artTop, ArtSize, ArtSize);
            PixelArtFrame.DrawPixelWell(context, artRect);

            if (cover is not null)
            {
                if (_art is null)
                {
                    using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.None }))
                    {
                        context.DrawImage(cover, new Rect(0, 0, cover.PixelSize.Width, cover.PixelSize.Height), artRect);
                    }
                }
                else
                {
                    context.DrawImage(cover, new Rect(0, 0, cover.PixelSize.Width, cover.PixelSize.Height), artRect);
                }
            }

            var textLeft = left + ArtSize + ArtTextGap;
            var y = contentTop + (contentHeight - textBlockHeight) / 2.0;

            // Pixel music note + "SONANDO" tag
            PixelArtFrame.DrawPixelMusicNote(context, textLeft, y + 1, HeaderBrush);
            var headerText = new FormattedText(
                "SONANDO",
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                new Typeface("Consolas", FontStyle.Normal, FontWeight.Bold),
                HeaderFontSize,
                HeaderBrush);
            context.DrawText(headerText, new Point(textLeft + 14, y));
            y += headerText.Height + HeaderGap;

            y = DrawLine(context, _track.Title, textLeft, y, TitleFontSize, TitleBrush, FontWeight.Bold);
            y = DrawLine(context, _track.Album, textLeft, y, AlbumFontSize, AlbumBrush, FontWeight.Normal);
            DrawLine(context, _track.Artist, textLeft, y, ArtistFontSize, ArtistBrush, FontWeight.Normal);
        }
    }

    private static double DrawLine(DrawingContext context, string text, double x, double y, double fontSize, IBrush brush, FontWeight weight)
    {
        if (string.IsNullOrEmpty(text))
        {
            return y;
        }

        var typeface = new Typeface("Consolas", FontStyle.Normal, weight);
        var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, fontSize, brush);
        context.DrawText(formatted, new Point(x, y));
        return y + formatted.Height + LineGap;
    }
}
