using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace DesktopPet.UI;

/// <summary>
/// Shared 16-bit pixel-art UI chrome renderer used across the functions drawer, prompt panel,
/// now-playing bubble, and assistant dialogue bubble. Every corner, bevel, divider, and speech
/// tail is drawn on a fixed integer pixel grid (<see cref="Px"/>) with <see cref="EdgeMode.Aliased"/>
/// so nothing ever stretches, blurs, or drifts apart visually between windows.
/// </summary>
public static class PixelArtFrame
{
    /// <summary>One art pixel in screen pixels — chunky enough to match the octopus sprite at every window size.</summary>
    public const double Px = 3.0;

    /// <summary>Outer outline + inner bevel thickness in screen pixels (2 art pixels).</summary>
    public const double BorderThickness = Px * 2;

    /// <summary>Height of the stepped pixel speech-bubble tail below the main box (4 art pixels).</summary>
    public const double TailHeight = Px * 4;

    /// <summary>Top chrome height (outline + inner bevel = 2 art pixels).</summary>
    public const double TopChromeHeight = Px * 2;

    /// <summary>Bottom chrome height for a speech bubble (bottom outline + inner shadow + tail = 6 art pixels).</summary>
    public const double BottomBubbleChromeHeight = Px * 2 + TailHeight;

    /// <summary>Combined fixed vertical chrome (top + bottom + tail) for speech bubbles.</summary>
    public const double FixedBubbleChromeHeight = TopChromeHeight + BottomBubbleChromeHeight;

    // Cohesive 16-bit octopus purple palette
    public static readonly IBrush OutlineBrush = new SolidColorBrush(Color.FromRgb(0x14, 0x09, 0x20));
    public static readonly IBrush BodyBrush = new SolidColorBrush(Color.FromRgb(0x2e, 0x19, 0x47));
    public static readonly IBrush BodyLightBrush = new SolidColorBrush(Color.FromRgb(0x3e, 0x24, 0x5e));
    public static readonly IBrush HighlightBrush = new SolidColorBrush(Color.FromRgb(0x7c, 0x56, 0xb0));
    public static readonly IBrush ShadowBrush = new SolidColorBrush(Color.FromRgb(0x1d, 0x0e, 0x30));
    public static readonly IBrush RivetBrush = new SolidColorBrush(Color.FromRgb(0xb8, 0x8e, 0xf2));
    public static readonly IBrush DividerBrush = new SolidColorBrush(Color.FromRgb(0x52, 0x34, 0x78));
    public static readonly IBrush WellBrush = new SolidColorBrush(Color.FromRgb(0x1b, 0x0d, 0x2d));

    /// <summary>
    /// Draws a rectangular pixel-art panel with stepped corners (1 art-pixel chamfer), crisp dark
    /// outline, top/left inner bevel highlight, bottom/right inner shadow, and tiny corner pixels.
    /// Set <paramref name="dockedTop"/> to true for top-edge panels (like the functions drawer)
    /// that sit flush against the top of the screen.
    /// </summary>
    public static void DrawPanel(DrawingContext context, Rect bounds, bool dockedTop = false)
    {
        var w = Snap(bounds.Width);
        var h = Snap(bounds.Height);
        if (w < Px * 6 || h < Px * 6)
        {
            return;
        }

        var x0 = Math.Round(bounds.X);
        var y0 = Math.Round(bounds.Y);

        using (context.PushRenderOptions(new RenderOptions { EdgeMode = EdgeMode.Aliased }))
        {
            var topChamfer = dockedTop ? 0.0 : Px;

            // 1. Main body fill (inset by 1 px outline, chamfered at corners)
            context.FillRectangle(BodyBrush, new Rect(x0 + Px, y0 + Px, w - Px * 2, h - Px * 2));
            if (dockedTop)
            {
                context.FillRectangle(BodyBrush, new Rect(x0 + Px, y0, w - Px * 2, Px));
            }

            // 2. Inner bevel: top & left highlight, bottom & right shadow
            context.FillRectangle(HighlightBrush, new Rect(x0 + Px + topChamfer, y0 + Px, w - (Px + topChamfer) * 2, Px));
            context.FillRectangle(HighlightBrush, new Rect(x0 + Px, y0 + Px + topChamfer, Px, h - Px * 3 - topChamfer));

            context.FillRectangle(ShadowBrush, new Rect(x0 + Px * 2, y0 + h - Px * 2, w - Px * 4, Px));
            context.FillRectangle(ShadowBrush, new Rect(x0 + w - Px * 2, y0 + Px + topChamfer, Px, h - Px * 3 - topChamfer));

            // 3. Outer crisp dark outline with 1-px stepped corners
            if (!dockedTop)
            {
                context.FillRectangle(OutlineBrush, new Rect(x0 + Px, y0, w - Px * 2, Px));
                // Top inner corner step pixels
                context.FillRectangle(OutlineBrush, new Rect(x0 + Px, y0 + Px, Px, Px));
                context.FillRectangle(OutlineBrush, new Rect(x0 + w - Px * 2, y0 + Px, Px, Px));
            }
            else
            {
                // Flush top bar gets a subtle highlight strip along y=0
                context.FillRectangle(HighlightBrush, new Rect(x0 + Px, y0, w - Px * 2, Px));
            }

            // Bottom outline & bottom corner step pixels
            context.FillRectangle(OutlineBrush, new Rect(x0 + Px, y0 + h - Px, w - Px * 2, Px));
            context.FillRectangle(OutlineBrush, new Rect(x0 + Px, y0 + h - Px * 2, Px, Px));
            context.FillRectangle(OutlineBrush, new Rect(x0 + w - Px * 2, y0 + h - Px * 2, Px, Px));

            // Left & right outlines
            context.FillRectangle(OutlineBrush, new Rect(x0, y0 + topChamfer, Px, h - topChamfer - Px));
            context.FillRectangle(OutlineBrush, new Rect(x0 + w - Px, y0 + topChamfer, Px, h - topChamfer - Px));

            // 4. Tiny 1x1 pixel corner accents (gives that crisp 16-bit RPG dialog frame feel)
            if (!dockedTop)
            {
                context.FillRectangle(RivetBrush, new Rect(x0 + Px * 2, y0 + Px * 2, Px, Px));
                context.FillRectangle(RivetBrush, new Rect(x0 + w - Px * 3, y0 + Px * 2, Px, Px));
            }

            context.FillRectangle(RivetBrush, new Rect(x0 + Px * 2, y0 + h - Px * 3, Px, Px));
            context.FillRectangle(RivetBrush, new Rect(x0 + w - Px * 3, y0 + h - Px * 3, Px, Px));
        }
    }

    /// <summary>
    /// Draws a complete pixel-art speech bubble (box + stepped bottom tail pointing at the pet).
    /// <paramref name="tailOffsetX"/> shifts the tail horizontally from the center when the window
    /// is clamped against a monitor wall, clamped safely inside the flat bottom span.
    /// </summary>
    public static void DrawSpeechBubble(DrawingContext context, Rect bounds, double tailOffsetX)
    {
        var w = Snap(bounds.Width);
        var totalH = Snap(bounds.Height);
        var boxH = totalH - TailHeight;
        if (w < Px * 10 || boxH < Px * 6)
        {
            return;
        }

        var x0 = Math.Round(bounds.X);
        var y0 = Math.Round(bounds.Y);

        DrawPanel(context, new Rect(x0, y0, w, boxH), dockedTop: false);

        using (context.PushRenderOptions(new RenderOptions { EdgeMode = EdgeMode.Aliased }))
        {
            // Tail width at top is 5 art pixels (3 inner + 2 outline), narrowing step by step to a 1-px tip.
            var minCenter = x0 + Px * 6;
            var maxCenter = x0 + w - Px * 7;
            var rawCenter = x0 + w / 2.0 + tailOffsetX;
            var tipX = Snap(Math.Clamp(rawCenter, minCenter, Math.Max(minCenter, maxCenter)));
            var baseY = y0 + boxH;

            // Open a 3-px seam through the bottom shadow + bottom outline so the tail merges cleanly
            context.FillRectangle(BodyBrush, new Rect(tipX - Px, baseY - Px * 2, Px * 3, Px * 2));

            // Row 0 of tail (3 px fill + 1 px outline each side)
            context.FillRectangle(OutlineBrush, new Rect(tipX - Px * 2, baseY, Px, Px));
            context.FillRectangle(BodyBrush, new Rect(tipX - Px, baseY, Px * 3, Px));
            context.FillRectangle(OutlineBrush, new Rect(tipX + Px * 2, baseY, Px, Px));

            // Row 1 of tail (2 px fill + 1 px outline each side, slight right-lean RPG pointer)
            context.FillRectangle(OutlineBrush, new Rect(tipX - Px * 2, baseY + Px, Px, Px));
            context.FillRectangle(BodyBrush, new Rect(tipX - Px, baseY + Px, Px * 2, Px));
            context.FillRectangle(ShadowBrush, new Rect(tipX + Px, baseY + Px, Px, Px));
            context.FillRectangle(OutlineBrush, new Rect(tipX + Px * 2, baseY + Px, Px, Px));

            // Row 2 of tail (1 px fill + 1 px outline each side)
            context.FillRectangle(OutlineBrush, new Rect(tipX - Px, baseY + Px * 2, Px, Px));
            context.FillRectangle(ShadowBrush, new Rect(tipX, baseY + Px * 2, Px, Px));
            context.FillRectangle(OutlineBrush, new Rect(tipX + Px, baseY + Px * 2, Px, Px));

            // Row 3 of tail (1 px dark tip)
            context.FillRectangle(OutlineBrush, new Rect(tipX, baseY + Px * 3, Px, Px));
        }
    }

    /// <summary>Draws a crisp pixel-art recessed frame around a square thumbnail (e.g. album cover).</summary>
    public static void DrawPixelWell(DrawingContext context, Rect rect)
    {
        var x = Math.Round(rect.X);
        var y = Math.Round(rect.Y);
        var w = Math.Round(rect.Width);
        var h = Math.Round(rect.Height);

        using (context.PushRenderOptions(new RenderOptions { EdgeMode = EdgeMode.Aliased }))
        {
            context.FillRectangle(OutlineBrush, new Rect(x - Px, y - Px, w + Px * 2, h + Px * 2));
            context.FillRectangle(ShadowBrush, new Rect(x - Px, y - Px, w + Px * 2, Px));
            context.FillRectangle(HighlightBrush, new Rect(x - Px, y + h, w + Px * 2, Px));
            context.FillRectangle(WellBrush, new Rect(x, y, w, h));
        }
    }

    /// <summary>Draws a crisp 1-px-tall dotted pixel divider rule.</summary>
    public static void DrawPixelDivider(DrawingContext context, double x, double y, double width)
    {
        var sy = Math.Round(y);
        using (context.PushRenderOptions(new RenderOptions { EdgeMode = EdgeMode.Aliased }))
        {
            context.FillRectangle(DividerBrush, new Rect(Math.Round(x), sy, Math.Round(width), Px));
        }
    }

    /// <summary>Draws a tiny 16-bit pixel-art eighth-note icon (5x5 art pixels) for the music bubble header.</summary>
    public static void DrawPixelMusicNote(DrawingContext context, double x, double y, IBrush brush)
    {
        const double p = 2.0;
        var sx = Math.Round(x);
        var sy = Math.Round(y);

        using (context.PushRenderOptions(new RenderOptions { EdgeMode = EdgeMode.Aliased }))
        {
            // Top bar connecting two notes
            context.FillRectangle(brush, new Rect(sx + p, sy, p * 4, p));
            // Left stem & note head
            context.FillRectangle(brush, new Rect(sx + p, sy + p, p, p * 3));
            context.FillRectangle(brush, new Rect(sx, sy + p * 3, p * 2, p * 2));
            // Right stem & note head
            context.FillRectangle(brush, new Rect(sx + p * 4, sy + p, p, p * 2));
            context.FillRectangle(brush, new Rect(sx + p * 3, sy + p * 2, p * 2, p * 2));
        }
    }

    private static double Snap(double value) => Math.Floor(value / Px) * Px;
}

/// <summary>
/// Lightweight control that paints <see cref="PixelArtFrame.DrawPanel"/> as the background of any
/// XAML window (used by <see cref="AssistantInputWindow"/> and <see cref="AssistantHistoryWindow"/>).
/// </summary>
public sealed class PixelPanelCanvas : Control
{
    public bool DockedTop { get; set; }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        PixelArtFrame.DrawPanel(context, new Rect(0, 0, Bounds.Width, Bounds.Height), DockedTop);
    }
}
