using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using DesktopPet.Core.Rendering;

namespace DesktopPet.UI;

/// <summary>
/// Draws the drawer's 16-bit pixel-art bar flush against the top edge of the screen using
/// <see cref="PixelArtFrame.DrawPanel"/> so it shares the exact same outline, stepped corners,
/// bevel highlights, and active theme palette as the speech bubbles and input panel.
/// </summary>
public sealed class FunctionsDrawerCanvas : Control
{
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
        PixelArtFrame.DrawPanel(context, new Rect(0, 0, Bounds.Width, Bounds.Height), dockedTop: true);
    }
}
