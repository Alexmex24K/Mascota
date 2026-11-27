namespace DesktopPet.Core.Assistant;

/// <summary>
/// Captures the user's current screen as a base64 PNG data URL (<c>data:image/png;base64,...</c>)
/// when the assistant needs visual context to answer a question about what is on screen.
/// </summary>
public interface IScreenCaptureService
{
    string? CaptureScreenDataUrl();
}
