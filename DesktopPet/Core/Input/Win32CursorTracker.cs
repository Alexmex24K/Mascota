using System.Runtime.InteropServices;

namespace DesktopPet.Core.Input;

/// <inheritdoc cref="ICursorTracker"/>
public sealed partial class Win32CursorTracker : ICursorTracker
{
    [StructLayout(LayoutKind.Sequential)]
    private struct PointInt32
    {
        public int X;
        public int Y;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorPos(out PointInt32 point);

    public (double X, double Y) GetCursorPosition()
    {
        return GetCursorPos(out var point) ? (point.X, point.Y) : (0, 0);
    }
}
