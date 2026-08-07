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
/// Draws the "now playing" bubble: the pixel-art frame (from
/// Assets/Sprites/music_bubble.png, stretched with nearest-neighbor scaling
/// like every other sprite), the album art at the source's own resolution
/// with smooth scaling (it's a photo, not a sprite — pixelating it just
/// threw away detail), and the three text lines, each free to wrap onto
/// more than one line so nothing is ever cut off. Pure presentation —
/// <see cref="MusicBubbleWindow"/> owns the emerge/hold/retract animation,
/// sizes the window to fit via <see cref="MeasureContentHeight"/>, and just
/// writes <see cref="Scale"/> here every tick.
/// </summary>
public sealed class MusicBubbleCanvas : Control
{
    /// <summary>Fraction of the frame's total height occupied by the body (the rest is the tail below it).</summary>
    public const double BodyHeightRatio = 36.0 / 44.0;

    public const double ContentMargin = 14.0;
    public const double ArtTextGap = 12.0;
    public const double LineGap = 5.0;

    private const double TitleFontSize = 15;
    private const double ArtistFontSize = 13;
    private const double AlbumFontSize = 12;

    private static readonly IBrush TitleBrush = Brushes.White;
    private static readonly IBrush ArtistBrush = new SolidColorBrush(Color.FromRgb(214, 190, 235));
    private static readonly IBrush AlbumBrush = new SolidColorBrush(Color.FromRgb(168, 148, 190));
    private static readonly Bitmap? Frame = LoadFrame();

    /// <summary>0 (fully retracted into the pet) to 1 (fully shown). Scales the whole bubble from its tail tip.</summary>
    public double Scale { get; set; }

    public double ArtSize { get; set; } = 80;

    private MediaTrackInfo? _track;
    private Bitmap? _art;

    public void SetTrack(MediaTrackInfo track)
    {
        _track = track;
        _art = track.Thumbnail;
    }

    /// <summary>
    /// How tall the text column needs to be for every line of every field to fit fully
    /// wrapped, never trimmed — <see cref="MusicBubbleWindow"/> sizes the window around this.
    /// </summary>
    public static double MeasureContentHeight(MediaTrackInfo track, double textWidth)
    {
        var titleHeight = MeasureHeight(track.Title, TitleFontSize, FontWeight.Bold, textWidth);
        var artistHeight = MeasureHeight(track.Artist, ArtistFontSize, FontWeight.Normal, textWidth);
        var albumHeight = MeasureHeight(track.Album, AlbumFontSize, FontWeight.Normal, textWidth);

        var lines = 0;
        if (titleHeight > 0) lines++;
        if (artistHeight > 0) lines++;
        if (albumHeight > 0) lines++;

        var gaps = Math.Max(0, lines - 1) * LineGap;
        return titleHeight + artistHeight + albumHeight + gaps;
    }

    private static double MeasureHeight(string text, double fontSize, FontWeight weight, double maxWidth)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }

        var typeface = new Typeface("Consolas", FontStyle.Normal, weight);
        var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, fontSize, TitleBrush)
        {
            MaxTextWidth = Math.Max(1, maxWidth),
        };

        return formatted.Height;
    }

    private static Bitmap? LoadFrame()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", "Sprites", "music_bubble.png");
        return File.Exists(path) ? new Bitmap(path) : null;
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        if (Frame is null || Scale <= 0.001)
        {
            return;
        }

        var bounds = Bounds;
        // Anchored at the bottom-center — the tail tip — so scaling from 0 reads as the
        // bubble growing straight out of the pet standing beneath it, and shrinking back
        // down into the same point when it retracts.
        var anchor = new Point(bounds.Width / 2.0, bounds.Height);
        var transform =
            Matrix.CreateTranslation(-anchor.X, -anchor.Y) *
            Matrix.CreateScale(Scale, Scale) *
            Matrix.CreateTranslation(anchor.X, anchor.Y);

        using (context.PushTransform(transform))
        using (context.PushOpacity(Math.Clamp(Scale * 1.4, 0, 1)))
        {
            using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.None }))
            {
                context.DrawImage(Frame, new Rect(0, 0, Frame.PixelSize.Width, Frame.PixelSize.Height), bounds);
            }

            if (_track is null)
            {
                return;
            }

            if (_art is not null)
            {
                var artRect = new Rect(ContentMargin, ContentMargin, ArtSize, ArtSize);
                context.DrawImage(_art, new Rect(0, 0, _art.PixelSize.Width, _art.PixelSize.Height), artRect);
            }

            var textLeft = ContentMargin + ArtSize + ArtTextGap;
            var textWidth = Math.Max(10, bounds.Width - ContentMargin - textLeft);

            var y = ContentMargin;
            y = DrawLine(context, _track.Title, textLeft, y, textWidth, TitleFontSize, TitleBrush, FontWeight.Bold);
            y = DrawLine(context, _track.Artist, textLeft, y, textWidth, ArtistFontSize, ArtistBrush, FontWeight.Normal);
            DrawLine(context, _track.Album, textLeft, y, textWidth, AlbumFontSize, AlbumBrush, FontWeight.Normal);
        }
    }

    /// <summary>Draws one field and returns the Y to start the next one at (below it, plus a gap) — or the same Y, unmoved, if this field was empty.</summary>
    private static double DrawLine(DrawingContext context, string text, double x, double y, double maxWidth, double fontSize, IBrush brush, FontWeight weight)
    {
        if (string.IsNullOrEmpty(text))
        {
            return y;
        }

        var typeface = new Typeface("Consolas", FontStyle.Normal, weight);
        var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, fontSize, brush)
        {
            MaxTextWidth = maxWidth,
        };

        context.DrawText(formatted, new Point(x, y));
        return y + formatted.Height + LineGap;
    }
}
