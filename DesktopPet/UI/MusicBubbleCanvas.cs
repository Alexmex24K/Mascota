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
/// threw away detail), and the three text lines, each held to exactly one
/// line — the bubble's width grows to fit whichever field is longest
/// instead of wrapping it, so nothing is ever cut off or broken across
/// lines. Only the width is content-driven; the height is effectively
/// fixed (art size vs. three constant-height text lines), so the bubble
/// grows sideways, never taller, as metadata gets longer. Pure
/// presentation — <see cref="MusicBubbleWindow"/> owns the emerge/hold/
/// retract animation, sizes the window to fit via
/// <see cref="ComputeBubbleWidth"/>/<see cref="MeasureContentHeight"/>, and
/// just writes <see cref="Scale"/> here every tick.
/// </summary>
public sealed class MusicBubbleCanvas : Control
{
    /// <summary>
    /// Source rows [0, TopSliceSourceHeight) hold the top-left/top-right pixelated rounded
    /// corners; source rows [FrameHeight - BottomBodySliceSourceHeight - TailSliceSourceHeight,
    /// FrameHeight - TailSliceSourceHeight) hold the bottom-left/bottom-right corners (no tail);
    /// the last TailSliceSourceHeight rows hold only the tail. All three bands are drawn scaled
    /// by the exact same factor in X and Y — never stretched non-uniformly — so every corner
    /// pixel stays a perfect square instead of being squashed into a rectangle. Only the plain,
    /// featureless middle band (no corners, just flat color) stretches vertically to soak up
    /// whatever extra height a track's wrapped text needs. The tail is split into its own band
    /// (rather than baked into the bottom-corner band) so it can be shifted horizontally — see
    /// <see cref="TailOffsetX"/> — independently of the corners it sits between.
    /// </summary>
    private const double TopSliceSourceHeight = 6.0;

    private const double BottomBodySliceSourceHeight = 6.0;

    private const double TailSliceSourceHeight = 12.0;

    /// <summary>Must match BuildBubbleFrame's corner radius and widest tail step, in source pixels — used to keep <see cref="TailOffsetX"/> from sliding the tail over the rounded corners.</summary>
    private const double CornerRadiusSource = 6.0;

    private const double TailHalfWidthSource = 10.0;

    public const double ContentMargin = 10.0;
    public const double ArtTextGap = 8.0;
    public const double LineGap = 3.0;

    /// <summary>Bubble width is clamped to this floor regardless of how little room short text needs, so the album art and a few characters always fit comfortably.</summary>
    public const double MinBubbleWidth = 170.0;

    private const double TitleFontSize = 15;
    private const double ArtistFontSize = 13;
    private const double AlbumFontSize = 12;

    private static readonly IBrush TitleBrush = Brushes.White;
    private static readonly IBrush ArtistBrush = new SolidColorBrush(Color.FromRgb(214, 190, 235));
    private static readonly IBrush AlbumBrush = new SolidColorBrush(Color.FromRgb(168, 148, 190));
    private static readonly Bitmap? Frame = LoadFrame();

    /// <summary>
    /// Stand-in cover, drawn whenever a track has no artwork of its own and none of the
    /// catalogues could supply one. The art column is a fixed square that is laid out either
    /// way, so without this the bubble shows a hole where the cover belongs — which reads as
    /// broken rather than as "no cover found".
    /// </summary>
    private static readonly Bitmap? Placeholder = LoadSprite("album_placeholder.png");

    /// <summary>0 (fully retracted into the pet) to 1 (fully shown). Scales the whole bubble from its tail tip.</summary>
    public double Scale { get; set; }

    public double ArtSize { get; set; } = 80;

    /// <summary>
    /// How far (destination pixels, at the window's own scale) the tail should shift left/right
    /// of the bubble's horizontal center to keep pointing at the pet when <see cref="MusicBubbleWindow"/>
    /// has clamped the window's own X position to stay on-screen. Zero when the bubble is
    /// centered on the pet normally. Clamped internally so the tail never slides over a corner.
    /// </summary>
    public double TailOffsetX { get; set; }

    private MediaTrackInfo? _track;
    private Bitmap? _art;

    public void SetTrack(MediaTrackInfo track)
    {
        _track = track;
        _art = track.Thumbnail;
    }

    /// <summary>
    /// Swaps just the picture, leaving the text and the bubble's measured size untouched. Safe to
    /// call at any point during the bubble's life: the art column occupies a fixed
    /// <see cref="ArtSize"/> square whether or not there is anything to put in it, so filling it
    /// later never reflows what is already on screen.
    /// </summary>
    public void SetArt(Bitmap? art)
    {
        _art = art;
    }

    /// <summary>
    /// How tall the text column is for the track's (at most) three single lines — a constant
    /// for a given set of non-empty fields, since none of them ever wrap. Only varies by which
    /// fields are present, not by how long their text is.
    /// </summary>
    public static double MeasureContentHeight(MediaTrackInfo track)
    {
        var titleHeight = MeasureNaturalHeight(track.Title, TitleFontSize, FontWeight.Bold);
        var albumHeight = MeasureNaturalHeight(track.Album, AlbumFontSize, FontWeight.Normal);
        var artistHeight = MeasureNaturalHeight(track.Artist, ArtistFontSize, FontWeight.Normal);

        var lines = 0;
        if (titleHeight > 0) lines++;
        if (albumHeight > 0) lines++;
        if (artistHeight > 0) lines++;

        var gaps = Math.Max(0, lines - 1) * LineGap;
        return titleHeight + albumHeight + artistHeight + gaps;
    }

    private static double MeasureNaturalHeight(string text, double fontSize, FontWeight weight)
    {
        return string.IsNullOrEmpty(text) ? 0 : MeasureNatural(text, fontSize, weight).Height;
    }

    /// <summary>
    /// The bubble width that fits the track's longest field on a single line, floored at
    /// <paramref name="minWidth"/> — never capped, so a long title always gets the room it
    /// needs instead of wrapping or being cut off; the bubble grows sideways instead.
    /// </summary>
    public static double ComputeBubbleWidth(MediaTrackInfo track, double artSize, double minWidth)
    {
        var textLeft = ContentMargin + artSize + ArtTextGap;
        var neededTextWidth = Math.Max(
            MeasureNaturalWidth(track.Title, TitleFontSize, FontWeight.Bold),
            Math.Max(
                MeasureNaturalWidth(track.Album, AlbumFontSize, FontWeight.Normal),
                MeasureNaturalWidth(track.Artist, ArtistFontSize, FontWeight.Normal)));

        var desired = textLeft + neededTextWidth + ContentMargin;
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

    private static Bitmap? LoadFrame() => LoadSprite("music_bubble.png");

    private static Bitmap? LoadSprite(string fileName)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", "Sprites", fileName);
        return File.Exists(path) ? new Bitmap(path) : null;
    }

    /// <summary>
    /// The fixed top+bottom chrome height (in destination pixels) at the given window width —
    /// the part of the window height that's NOT available for stretching to fit content, since
    /// it's occupied by the corner/tail bands drawn at their own uniform (undistorted) scale.
    /// <see cref="MusicBubbleWindow"/> uses this to size the window around the actual content.
    ///
    /// Sums the three bands' individually-rounded heights — exactly the values
    /// <see cref="DrawFrame"/> will actually draw at — rather than rounding the combined
    /// <c>24 * pixelScale</c> once. Rounding once leaves up to a pixel of disagreement between
    /// the height the window was sized to and the height the bands really occupy, and since the
    /// top band is laid out from Y=0 while the bottom band is laid out backwards from the
    /// window's bottom edge, that error lands entirely below the content: the inset under the
    /// album art ends up 9px where the one above it is 10px, at whichever widths happen to round
    /// badly. Matching the rounding here keeps the two insets equal at every width.
    /// </summary>
    public static double GetFixedChromeHeight(double windowWidth)
    {
        if (Frame is null)
        {
            return 0;
        }

        var pixelScale = windowWidth / Frame.PixelSize.Width;
        return Math.Round(TopSliceSourceHeight * pixelScale)
             + Math.Round(BottomBodySliceSourceHeight * pixelScale)
             + Math.Round(TailSliceSourceHeight * pixelScale);
    }

    /// <summary>
    /// The top band's actual on-screen height at the given window width — content must start
    /// below this (not at ContentMargin measured from the window's absolute top), or it drifts
    /// into and past the top band as the bubble widens, since this grows with pixelScale while
    /// ContentMargin stays fixed. Rounded the same way <see cref="DrawFrame"/> rounds topDest,
    /// so content lines up with where the band is actually drawn, not a fractional estimate of it.
    /// </summary>
    public static double GetTopBandHeightFor(double windowWidth)
    {
        if (Frame is null)
        {
            return 0;
        }

        var pixelScale = windowWidth / Frame.PixelSize.Width;
        var topSrc = Math.Min(TopSliceSourceHeight, Frame.PixelSize.Height);
        return Math.Round(topSrc * pixelScale);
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
            DrawFrameInto(context, bounds, TailOffsetX);

            if (_track is null)
            {
                return;
            }

            var contentTop = GetTopBandHeightFor(bounds.Width) + ContentMargin;

            // The content row is as tall as whichever column is taller, and each column is
            // centered against it — the art is usually the taller of the two, and leaving the
            // shorter text block pinned to the top made it sit visibly high next to the square
            // it's paired with, even though the band's own insets were even.
            var textBlockHeight = MeasureContentHeight(_track);
            var contentHeight = Math.Max(ArtSize, textBlockHeight);

            var cover = _art ?? Placeholder;
            if (cover is not null)
            {
                var artTop = contentTop + (contentHeight - ArtSize) / 2.0;
                var artRect = new Rect(ContentMargin, artTop, ArtSize, ArtSize);

                if (_art is null)
                {
                    // The stand-in is pixel art and has to stay crisp; real cover art is a
                    // photograph and must not be, so only this branch turns off smoothing.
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

            var textLeft = ContentMargin + ArtSize + ArtTextGap;

            var y = contentTop + (contentHeight - textBlockHeight) / 2.0;
            y = DrawLine(context, _track.Title, textLeft, y, TitleFontSize, TitleBrush, FontWeight.Bold);
            y = DrawLine(context, _track.Album, textLeft, y, AlbumFontSize, AlbumBrush, FontWeight.Normal);
            DrawLine(context, _track.Artist, textLeft, y, ArtistFontSize, ArtistBrush, FontWeight.Normal);
        }
    }

    /// <summary>
    /// Four-band draw. The top band, bottom-body band (corners, no tail) and tail band are all
    /// scaled by the exact same factor in X and Y (derived from the fixed window width) rather
    /// than being stretched to whatever height happens to be requested — a pixel-art corner is
    /// only "pixel-art" if every source pixel maps to a square block on screen; scale X and Y
    /// independently and a square corner notch becomes a flattened rectangle, which reads as
    /// broken, not stylized. Only the plain, featureless middle band (no corners, just flat
    /// color) stretches non-uniformly to fill whatever extra height a track's wrapped text
    /// needs — safe, since it has no square pixel-art detail to distort in the first place. The
    /// tail band is drawn at its own X position, offset by <see cref="TailOffsetX"/> (clamped so
    /// it can't slide over either bottom corner) so it can keep pointing at the pet even when
    /// the window itself has been shifted to stay on-screen.
    /// </summary>
    public static void DrawFrameInto(DrawingContext context, Rect bounds, double tailOffsetX)
    {
        if (Frame is null)
        {
            return;
        }

        // Nearest-neighbour is pushed here rather than by each caller, so no bubble can
        // accidentally render this pixel-art frame smoothed.
        using var pixelated = context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.None });

        var frame = Frame;
        var frameW = frame.PixelSize.Width;
        var frameH = frame.PixelSize.Height;
        var pixelScale = bounds.Width / frameW;

        var topSrc = Math.Min(TopSliceSourceHeight, frameH);
        var bottomBodySrc = Math.Min(BottomBodySliceSourceHeight, frameH - topSrc);
        var tailSrc = Math.Min(TailSliceSourceHeight, frameH - topSrc - bottomBodySrc);

        // Each band boundary is snapped to a whole destination pixel and derived from its
        // neighbor's already-snapped edge, rather than computed independently from bounds.Height —
        // two adjacent DrawImage calls with fractional, independently-rounded Y coordinates get
        // edge-antialiased slightly differently by the renderer, which shows up as a thin seam
        // (a line of blended color) exactly where the bottom-body band meets the tail band.
        var totalHeight = Math.Round(bounds.Height);
        var topDest = GetTopBandHeightFor(bounds.Width);
        var bottomBodyDest = Math.Round(bottomBodySrc * pixelScale);
        var tailDest = Math.Round(tailSrc * pixelScale);

        var tailDestY = totalHeight - tailDest;
        var bottomBodyDestY = tailDestY - bottomBodyDest;

        context.DrawImage(frame, new Rect(0, 0, frameW, topSrc), new Rect(0, 0, bounds.Width, topDest));
        context.DrawImage(frame, new Rect(0, frameH - tailSrc - bottomBodySrc, frameW, bottomBodySrc), new Rect(0, bottomBodyDestY, bounds.Width, bottomBodyDest));

        var cornerDest = CornerRadiusSource * pixelScale;
        var tailHalfWidthDest = TailHalfWidthSource * pixelScale;
        var maxShift = Math.Max(0, bounds.Width / 2.0 - cornerDest - tailHalfWidthDest);
        var shift = Math.Round(Math.Clamp(tailOffsetX, -maxShift, maxShift));
        context.DrawImage(frame, new Rect(0, frameH - tailSrc, frameW, tailSrc), new Rect(shift, tailDestY, bounds.Width, tailDest));

        var middleDestHeight = bottomBodyDestY - topDest;
        var middleSrcHeight = frameH - topSrc - bottomBodySrc - tailSrc;
        if (middleSrcHeight > 0 && middleDestHeight > 0)
        {
            context.DrawImage(frame, new Rect(0, topSrc, frameW, middleSrcHeight), new Rect(0, topDest, bounds.Width, middleDestHeight));
        }
    }

    /// <summary>Draws one field on a single, never-wrapped line and returns the Y to start the next one at (below it, plus a gap) — or the same Y, unmoved, if this field was empty.</summary>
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
