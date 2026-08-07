namespace DesktopPet.Core.Input;

/// <summary>Reads the real, system-wide mouse cursor position, regardless of window focus.</summary>
public interface ICursorTracker
{
    (double X, double Y) GetCursorPosition();
}
