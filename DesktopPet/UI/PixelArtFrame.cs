using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using DesktopPet.Core.Rendering;

namespace DesktopPet.UI;

/// <summary>
/// Shared pixel-art UI chrome renderer locked to the exact same <see cref="Px"/> = 2px pixel
/// density as <c>octopus_atlas.png</c> (at <c>SpriteScale = 2.0</c>), the 16x16 drawer icons
/// (rendered at 32x32), and the water particles — zero mixels across the entire application.
///
/// Uses a locked 8-color master palette built from the octopus sprite's 5 native colors
/// (<c>#2F2F2E</c>, <c>#76468E</c>, <c>#8E57AA</c>, <c>#CDE1FF</c>, <c>#F1F0FD</c>) plus 3
/// cool-shifted indigo UI surface shades (<c>#171324</c>, <c>#241C38</c>, <c>#352852</c>).
/// </summary>
public static class PixelArtFrame
{
    /// <summary>1 art pixel = 2x2 screen pixels (exact 1:1 match with SpriteScale = 2.0).</summary>
    public const double Px = 2.0;

    /// <summary>Outer dark outline + 1-pixel inner bevel (4 screen pixels).</summary>
    public const double BorderThickness = Px * 2;

    /// <summary>Stepped speech-bubble tail height below the box (5 art pixels = 10 screen pixels).</summary>
    public const double TailHeight = Px * 5;

    /// <summary>Top chrome height (outline + top inner highlight = 4 screen pixels).</summary>
    public const double TopChromeHeight = Px * 2;

    /// <summary>Bottom chrome height for speech bubbles (outline + bottom shadow + tail = 14 screen pixels).</summary>
    public const double BottomBubbleChromeHeight = Px * 2 + TailHeight;

    /// <summary>Total fixed vertical chrome for speech bubbles (18 screen pixels).</summary>
    public const double FixedBubbleChromeHeight = TopChromeHeight + BottomBubbleChromeHeight;

    // Locked 8-color master palette — mutable SolidColorBrush instances so switching skins in
    // Settings repaints every canvas, bubble, and XAML resource live without reallocating brushes.
    public static readonly SolidColorBrush OutlineBrush = new(PetThemePalette.Classic.Outline);
    public static readonly SolidColorBrush InkBrush = new(PetThemePalette.Classic.Ink);
    public static readonly SolidColorBrush BodyBrush = new(PetThemePalette.Classic.Body);
    public static readonly SolidColorBrush ElevatedBrush = new(PetThemePalette.Classic.Elevated);
    public static readonly SolidColorBrush ShadowPurpleBrush = new(PetThemePalette.Classic.Shadow);
    public static readonly SolidColorBrush PurpleBrush = new(PetThemePalette.Classic.Main);
    public static readonly SolidColorBrush IceBlueBrush = new(PetThemePalette.Classic.Accent);
    public static readonly SolidColorBrush LightTextBrush = new(PetThemePalette.Classic.Light);

    public static PetThemePalette CurrentPalette { get; private set; } = PetThemePalette.Classic;

    public static event Action<PetThemePalette>? PaletteChanged;

    public static void ApplyPalette(PetThemePalette palette)
    {
        CurrentPalette = palette;
        OutlineBrush.Color = palette.Outline;
        InkBrush.Color = palette.Ink;
        BodyBrush.Color = palette.Body;
        ElevatedBrush.Color = palette.Elevated;
        ShadowPurpleBrush.Color = palette.Shadow;
        PurpleBrush.Color = palette.Main;
        IceBlueBrush.Color = palette.Accent;
        LightTextBrush.Color = palette.Light;

        if (Application.Current is { } app)
        {
            app.Resources["ThemeOutline"] = OutlineBrush;
            app.Resources["ThemeBody"] = BodyBrush;
            app.Resources["ThemeElevated"] = ElevatedBrush;
            app.Resources["ThemeShadow"] = ShadowPurpleBrush;
            app.Resources["ThemeMain"] = PurpleBrush;
            app.Resources["ThemeAccent"] = IceBlueBrush;
            app.Resources["ThemeLight"] = LightTextBrush;
        }

        PaletteChanged?.Invoke(palette);
    }

    /// <summary>
    /// Draws a crisp pixel-art panel with 1-art-pixel stepped corners, top-left directional bevel
    /// lighting (selout), and discrete ice-blue corner glints. When <paramref name="dockedTop"/>
    /// is true (top-edge functions drawer), the top edge sits flush against the screen without a
    /// duplicate highlight bar.
    /// </summary>
    public static void DrawPanel(DrawingContext context, Rect bounds, bool dockedTop = false)
    {
        var w = Snap(bounds.Width);
        var h = Snap(bounds.Height);
        if (w < Px * 8 || h < Px * 8)
        {
            return;
        }

        var x0 = Math.Floor(bounds.X);
        var y0 = Math.Floor(bounds.Y);

        using (context.PushRenderOptions(new RenderOptions { EdgeMode = EdgeMode.Aliased }))
        {
            var topStart = dockedTop ? 0.0 : Px;

            // 1. Main body fill inside the 1-px outer outline
            context.FillRectangle(BodyBrush, new Rect(x0 + Px, y0 + topStart, w - Px * 2, h - topStart - Px));

            // 2. Directional inner bevel (top-left light source)
            if (!dockedTop)
            {
                // Top lit inner edge
                context.FillRectangle(PurpleBrush, new Rect(x0 + Px * 2, y0 + Px, w - Px * 4, Px));
                // Left lit inner edge
                context.FillRectangle(PurpleBrush, new Rect(x0 + Px, y0 + Px * 2, Px, h - Px * 4));
                // Crisp 1x1 ice-blue specular glint at top-left inner corner
                context.FillRectangle(IceBlueBrush, new Rect(x0 + Px * 2, y0 + Px * 2, Px, Px));
            }
            else
            {
                // Docked top: clean 1-px left lit bevel only, no thick bar along y=0
                context.FillRectangle(PurpleBrush, new Rect(x0 + Px, y0, Px, h - Px * 2));
            }

            // Bottom & right inner shadow bevel
            context.FillRectangle(ShadowPurpleBrush, new Rect(x0 + Px * 2, y0 + h - Px * 2, w - Px * 4, Px));
            context.FillRectangle(ShadowPurpleBrush, new Rect(x0 + w - Px * 2, y0 + (dockedTop ? 0 : Px * 2), Px, h - (dockedTop ? Px * 2 : Px * 4)));

            // 3. Crisp outer dark outline (#171324) with 1-px stepped corners
            if (!dockedTop)
            {
                context.FillRectangle(OutlineBrush, new Rect(x0 + Px, y0, w - Px * 2, Px));
                context.FillRectangle(OutlineBrush, new Rect(x0 + Px, y0 + Px, Px, Px));
                context.FillRectangle(OutlineBrush, new Rect(x0 + w - Px * 2, y0 + Px, Px, Px));
            }

            // Bottom outline & bottom stepped corners
            context.FillRectangle(OutlineBrush, new Rect(x0 + Px, y0 + h - Px, w - Px * 2, Px));
            context.FillRectangle(OutlineBrush, new Rect(x0 + Px, y0 + h - Px * 2, Px, Px));
            context.FillRectangle(OutlineBrush, new Rect(x0 + w - Px * 2, y0 + h - Px * 2, Px, Px));

            // Left & right vertical outlines
            context.FillRectangle(OutlineBrush, new Rect(x0, y0 + topStart, Px, h - topStart - Px));
            context.FillRectangle(OutlineBrush, new Rect(x0 + w - Px, y0 + topStart, Px, h - topStart - Px));
        }
    }

    /// <summary>
    /// Draws a 2px-grid pixel-art speech bubble with a stepped bottom tail pointing at the pet.
    /// </summary>
    public static void DrawSpeechBubble(DrawingContext context, Rect bounds, double tailOffsetX)
    {
        var w = Snap(bounds.Width);
        var totalH = Snap(bounds.Height);
        var boxH = totalH - TailHeight;
        if (w < Px * 12 || boxH < Px * 8)
        {
            return;
        }

        var x0 = Math.Floor(bounds.X);
        var y0 = Math.Floor(bounds.Y);

        DrawPanel(context, new Rect(x0, y0, w, boxH), dockedTop: false);

        using (context.PushRenderOptions(new RenderOptions { EdgeMode = EdgeMode.Aliased }))
        {
            var minCenter = x0 + Px * 6;
            var maxCenter = x0 + w - Px * 8;
            var rawCenter = x0 + w / 2.0 + tailOffsetX;
            var tipX = Snap(Math.Clamp(rawCenter, minCenter, Math.Max(minCenter, maxCenter)));
            var baseY = y0 + boxH;

            // Open a 4-art-pixel seam through the bottom shadow & outline so the tail flows seamlessly
            context.FillRectangle(BodyBrush, new Rect(tipX - Px * 2, baseY - Px * 2, Px * 4, Px * 2));

            // Row 0: 4 fill + 1 outline each side
            context.FillRectangle(OutlineBrush, new Rect(tipX - Px * 3, baseY, Px, Px));
            context.FillRectangle(BodyBrush, new Rect(tipX - Px * 2, baseY, Px * 4, Px));
            context.FillRectangle(OutlineBrush, new Rect(tipX + Px * 2, baseY, Px, Px));

            // Row 1: 3 fill + 1 shadow + outline
            context.FillRectangle(OutlineBrush, new Rect(tipX - Px * 2, baseY + Px, Px, Px));
            context.FillRectangle(BodyBrush, new Rect(tipX - Px, baseY + Px, Px * 2, Px));
            context.FillRectangle(ShadowPurpleBrush, new Rect(tipX + Px, baseY + Px, Px, Px));
            context.FillRectangle(OutlineBrush, new Rect(tipX + Px * 2, baseY + Px, Px, Px));

            // Row 2: 2 fill + outline
            context.FillRectangle(OutlineBrush, new Rect(tipX - Px * 2, baseY + Px * 2, Px, Px));
            context.FillRectangle(BodyBrush, new Rect(tipX - Px, baseY + Px * 2, Px, Px));
            context.FillRectangle(ShadowPurpleBrush, new Rect(tipX, baseY + Px * 2, Px, Px));
            context.FillRectangle(OutlineBrush, new Rect(tipX + Px, baseY + Px * 2, Px, Px));

            // Row 3: 1 fill + outline
            context.FillRectangle(OutlineBrush, new Rect(tipX - Px, baseY + Px * 3, Px, Px));
            context.FillRectangle(ShadowPurpleBrush, new Rect(tipX, baseY + Px * 3, Px, Px));
            context.FillRectangle(OutlineBrush, new Rect(tipX + Px, baseY + Px * 3, Px, Px));

            // Row 4: crisp tip
            context.FillRectangle(OutlineBrush, new Rect(tipX, baseY + Px * 4, Px, Px));
        }
    }

    /// <summary>Draws a 2px-grid recessed pixel frame around square album artwork.</summary>
    public static void DrawPixelWell(DrawingContext context, Rect rect)
    {
        var x = Math.Floor(rect.X);
        var y = Math.Floor(rect.Y);
        var w = Math.Floor(rect.Width);
        var h = Math.Floor(rect.Height);

        using (context.PushRenderOptions(new RenderOptions { EdgeMode = EdgeMode.Aliased }))
        {
            context.FillRectangle(OutlineBrush, new Rect(x - Px, y - Px, w + Px * 2, h + Px * 2));
            context.FillRectangle(PurpleBrush, new Rect(x - Px, y + h, w + Px * 2, Px));
            context.FillRectangle(OutlineBrush, new Rect(x, y, w, h));
        }
    }

    /// <summary>Draws a crisp 2px-tall pixel divider rule.</summary>
    public static void DrawPixelDivider(DrawingContext context, double x, double y, double width)
    {
        using (context.PushRenderOptions(new RenderOptions { EdgeMode = EdgeMode.Aliased }))
        {
            context.FillRectangle(ElevatedBrush, new Rect(Math.Floor(x), Math.Floor(y), Math.Floor(width), Px));
        }
    }

    /// <summary>Draws a crisp 2px-grid pixel-art eighth-note icon (5x5 art pixels = 10x10 screen pixels).</summary>
    public static void DrawPixelMusicNote(DrawingContext context, double x, double y, IBrush brush)
    {
        var sx = Math.Floor(x);
        var sy = Math.Floor(y);

        using (context.PushRenderOptions(new RenderOptions { EdgeMode = EdgeMode.Aliased }))
        {
            context.FillRectangle(brush, new Rect(sx + Px, sy, Px * 4, Px));
            context.FillRectangle(brush, new Rect(sx + Px, sy + Px, Px, Px * 3));
            context.FillRectangle(brush, new Rect(sx, sy + Px * 3, Px * 2, Px * 2));
            context.FillRectangle(brush, new Rect(sx + Px * 4, sy + Px, Px, Px * 2));
            context.FillRectangle(brush, new Rect(sx + Px * 3, sy + Px * 2, Px * 2, Px * 2));
        }
    }

    private static double Snap(double value) => Math.Floor(value / Px) * Px;
}

/// <summary>
/// Lightweight control that paints <see cref="PixelArtFrame.DrawPanel"/> as the background of any
/// XAML window or flyout.
/// </summary>
public sealed class PixelPanelCanvas : Control
{
    public bool DockedTop { get; set; }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        PixelArtFrame.PaletteChanged += OnPaletteChanged;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        PixelArtFrame.PaletteChanged -= OnPaletteChanged;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnPaletteChanged(PetThemePalette _) => InvalidateVisual();

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        PixelArtFrame.DrawPanel(context, new Rect(0, 0, Bounds.Width, Bounds.Height), DockedTop);
    }
}
