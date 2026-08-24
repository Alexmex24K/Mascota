using System;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace DesktopPet.UI;

/// <summary>
/// Draws the drawer's pixel-art background: a flat purple bar flush against the top of the
/// screen with a two-step pixelated corner cut at the bottom (no smooth/anti-aliased rounding —
/// same "every corner pixel stays a square block" rule <see cref="MusicBubbleCanvas"/> follows),
/// plus the house icon. Pure presentation; <see cref="FunctionsDrawerWindow"/> owns everything else.
/// </summary>
public sealed class FunctionsDrawerCanvas : Control
{
    private const double CornerStepSize = 6.0;
    private const double IconSize = 40.0;

    private static readonly IBrush FillBrush = new SolidColorBrush(Color.FromRgb(0x3a, 0x22, 0x52));
    private static readonly IBrush ShadowBrush = new SolidColorBrush(Color.FromRgb(0x23, 0x12, 0x37));
    private static readonly IBrush AccentBrush = new SolidColorBrush(Color.FromRgb(0x96, 0x6e, 0xc8));
    private static readonly Bitmap? HouseIcon = LoadIcon("house_icon.png");

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 0 || h <= 0)
        {
            return;
        }

        var cornerBandHeight = Math.Min(h, CornerStepSize * 2);
        var flatHeight = h - cornerBandHeight;

        context.DrawRectangle(FillBrush, null, new Rect(0, 0, w, flatHeight));

        using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.None }))
        {
            var inset1 = Math.Min(w / 2.0, CornerStepSize);
            context.DrawRectangle(FillBrush, null, new Rect(inset1, flatHeight, Math.Max(0, w - inset1 * 2), CornerStepSize));

            var inset2 = Math.Min(w / 2.0, CornerStepSize * 2);
            context.DrawRectangle(FillBrush, null, new Rect(inset2, flatHeight + CornerStepSize, Math.Max(0, w - inset2 * 2), CornerStepSize));
        }

        // Bottom shadow edge, inset past the corner steps so it doesn't cut across them.
        var shadowInset = Math.Min(w / 2.0, CornerStepSize * 2);
        context.DrawRectangle(ShadowBrush, null, new Rect(shadowInset, h - 2, Math.Max(0, w - shadowInset * 2), 2));

        // Thin top highlight, matching the beveled-panel emboss style used elsewhere in the app.
        context.DrawRectangle(AccentBrush, null, new Rect(0, 0, w, 1));

        if (HouseIcon is not null)
        {
            var iconRect = new Rect((w - IconSize) / 2.0, 4, IconSize, IconSize);
            using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.None }))
            {
                context.DrawImage(HouseIcon, new Rect(0, 0, HouseIcon.PixelSize.Width, HouseIcon.PixelSize.Height), iconRect);
            }
        }
    }

    private static Bitmap? LoadIcon(string fileName)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", "Sprites", fileName);
        return File.Exists(path) ? new Bitmap(path) : null;
    }
}
