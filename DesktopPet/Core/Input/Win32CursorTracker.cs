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

    /// <summary>
    /// The last position GetCursorPos actually returned. GetCursorPos fails on a locked
    /// workstation, on a secure desktop (UAC prompt) and during fast user switching, and the old
    /// fallback of (0, 0) is not a neutral value here: it is the top-left corner, so every failed
    /// call read as the cursor teleporting into the corner. Handing back the last known-good
    /// position instead means a transient failure looks like a cursor that stopped moving, which
    /// is what is really happening.
    /// </summary>
    private (double X, double Y) _lastKnownGood = (0, 0);

    public (double X, double Y) GetCursorPosition()
    {
        if (!GetCursorPos(out var point))
        {
            return _lastKnownGood;
        }

        _lastKnownGood = (point.X, point.Y);
        return _lastKnownGood;
    }
}
