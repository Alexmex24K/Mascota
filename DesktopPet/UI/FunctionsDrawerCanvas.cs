using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace DesktopPet.UI;

/// <summary>
/// Draws the drawer's 16-bit pixel-art bar flush against the top edge of the screen using
/// <see cref="PixelArtFrame.DrawPanel"/> so it shares the exact same outline, stepped corners,
/// bevel highlights, and palette as the speech bubbles and input panel.
/// </summary>
public sealed class FunctionsDrawerCanvas : Control
{
    public override void Render(DrawingContext context)
    {
        base.Render(context);
        PixelArtFrame.DrawPanel(context, new Rect(0, 0, Bounds.Width, Bounds.Height), dockedTop: true);
    }
}
