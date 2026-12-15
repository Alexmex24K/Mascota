using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using DesktopPet.Core.Physics;

namespace DesktopPet.Services;

/// <summary>Snapshot of a single Win32 monitor returned by <see cref="Win32MonitorBoundsReader"/>.</summary>
public readonly record struct Win32MonitorSnapshot(ScreenArea Area, bool IsPrimary);

/// <summary>Screen-space rectangle of a visible Windows taskbar (<c>Shell_TrayWnd</c> / <c>Shell_SecondaryTrayWnd</c>).</summary>
public readonly record struct TaskbarRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
}

/// <summary>
/// Reads live monitor bounds and working areas directly from Win32 (<c>EnumDisplayMonitors</c> +
/// <c>GetMonitorInfoW</c>), bypassing Avalonia's internal screen cache. Also applies a safety clamp
/// against visible non-autohide bottom taskbars so the pet never gets trapped walking inside the
/// taskbar if <c>WorkingArea</c> lagged during Windows startup, Explorer restarts, or fullscreen exit.
/// </summary>
public static class Win32MonitorBoundsReader
{
    private const uint MonitorInfoFPrimary = 0x00000001;
    private const uint AbmGetState = 0x00000004;
    private const int AbsAutoHide = 0x00000001;
    private const int MaxReasonableTaskbarHeightPx = 180;

    public static IReadOnlyList<Win32MonitorSnapshot> ReadMonitors()
    {
        var raw = new List<Win32MonitorSnapshot>();

        try
        {
            EnumDisplayMonitors(
                IntPtr.Zero,
                IntPtr.Zero,
                (IntPtr hMon, IntPtr _, ref Rect _, IntPtr _) =>
                {
                    var info = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
                    if (GetMonitorInfoW(hMon, ref info))
                    {
                        var area = new ScreenArea(
                            info.rcMonitor.Left,
                            info.rcMonitor.Top,
                            info.rcMonitor.Right,
                            info.rcMonitor.Bottom,
                            info.rcWork.Left,
                            info.rcWork.Top,
                            info.rcWork.Right,
                            info.rcWork.Bottom);
                        raw.Add(new Win32MonitorSnapshot(area, (info.dwFlags & MonitorInfoFPrimary) != 0));
                    }

                    return true;
                },
                IntPtr.Zero);
        }
        catch
        {
            return Array.Empty<Win32MonitorSnapshot>();
        }

        if (raw.Count == 0)
        {
            return raw;
        }

        // Put primary monitor first for consistent indexing with Avalonia's Screens.Primary.
        raw.Sort((a, b) =>
        {
            if (a.IsPrimary != b.IsPrimary) return a.IsPrimary ? -1 : 1;
            var cmpX = a.Area.BoundsLeft.CompareTo(b.Area.BoundsLeft);
            return cmpX != 0 ? cmpX : a.Area.BoundsTop.CompareTo(b.Area.BoundsTop);
        });

        var isAutoHide = IsTaskbarAutoHide();
        var visibleTaskbars = isAutoHide ? Array.Empty<TaskbarRect>() : ReadVisibleTaskbars();

        if (visibleTaskbars.Count == 0)
        {
            return raw;
        }

        var clamped = new List<Win32MonitorSnapshot>(raw.Count);
        foreach (var mon in raw)
        {
            clamped.Add(new Win32MonitorSnapshot(ApplyTaskbarClamp(mon.Area, visibleTaskbars, isAutoHide), mon.IsPrimary));
        }

        return clamped;
    }

    /// <summary>
    /// Pure helper (unit-testable without Win32): when a visible, non-autohide taskbar sits along
    /// the bottom edge of <paramref name="area"/> and Windows reported an unclamped <c>WorkBottom</c>,
    /// raises <c>WorkBottom</c> to the top edge of the taskbar so the pet walks above it.
    /// </summary>
    public static ScreenArea ApplyTaskbarClamp(
        ScreenArea area,
        IReadOnlyList<TaskbarRect> visibleTaskbars,
        bool isAutoHide)
    {
        if (isAutoHide || visibleTaskbars.Count == 0)
        {
            return area;
        }

        var workBottom = area.WorkBottom;
        var monitorWidth = Math.Max(1, area.BoundsRight - area.BoundsLeft);

        foreach (var tb in visibleTaskbars)
        {
            if (tb.Width <= 0 || tb.Height <= 0 || tb.Height > MaxReasonableTaskbarHeightPx)
            {
                continue;
            }

            // Require significant horizontal overlap with this monitor so an adjacent monitor's
            // taskbar never clamps a neighbor with a different vertical alignment.
            var overlapLeft = Math.Max(area.BoundsLeft, tb.Left);
            var overlapRight = Math.Min(area.BoundsRight, tb.Right);
            if (overlapRight - overlapLeft < monitorWidth * 0.4)
            {
                continue;
            }

            var touchesMonitorBottom = tb.Bottom >= area.BoundsBottom - 6 && tb.Bottom <= area.BoundsBottom + 6;
            var sitsInsideMonitor = tb.Top > area.BoundsTop && tb.Top < area.BoundsBottom;
            if (touchesMonitorBottom && sitsInsideMonitor && tb.Top < workBottom)
            {
                workBottom = tb.Top;
            }
        }

        return workBottom == area.WorkBottom
            ? area
            : area with { WorkBottom = workBottom };
    }

    /// <summary>
    /// Converts logical window coordinates to physical screen-space <c>PixelPoint</c> coordinates
    /// accounting for DPI <paramref name="renderScaling"/> so the pet's feet stay locked on
    /// <paramref name="groundY"/> across 100%, 125%, 150%, and 200% displays.
    /// </summary>
    public static (int WinX, int WinY) ComputePetWindowPosition(
        double bodyX,
        double bodyY,
        double groundY,
        double logicalWidth,
        double logicalHeight,
        double groundAnchorRatio,
        double renderScaling)
    {
        var scale = Math.Max(0.5, renderScaling);
        var physicalWidth = logicalWidth * scale;
        var physicalGroundLocalY = logicalHeight * groundAnchorRatio * scale;
        var physicsHeight = Math.Max(0, groundY - bodyY);
        var winX = bodyX - physicalWidth / 2.0;
        var winY = groundY - physicalGroundLocalY - physicsHeight;
        return ((int)Math.Round(winX), (int)Math.Round(winY));
    }

    /// <summary>
    /// Converts a physical screen cursor point into window-local DIP coordinates for alpha hit-testing.
    /// </summary>
    public static (double LocalX, double LocalY) ScreenToLocalDip(
        double screenX,
        double screenY,
        int windowPosX,
        int windowPosY,
        double renderScaling)
    {
        var scale = Math.Max(0.5, renderScaling);
        return ((screenX - windowPosX) / scale, (screenY - windowPosY) / scale);
    }

    private static bool IsTaskbarAutoHide()
    {
        try
        {
            var data = new AppBarData { cbSize = (uint)Marshal.SizeOf<AppBarData>() };
            var state = SHAppBarMessage(AbmGetState, ref data);
            return (state.ToInt64() & AbsAutoHide) != 0;
        }
        catch
        {
            return false;
        }
    }

    private static IReadOnlyList<TaskbarRect> ReadVisibleTaskbars()
    {
        var list = new List<TaskbarRect>(2);
        try
        {
            var sb = new StringBuilder(64);
            EnumWindows((hwnd, _) =>
            {
                if (!IsWindowVisible(hwnd))
                {
                    return true;
                }

                sb.Clear();
                if (GetClassNameW(hwnd, sb, sb.Capacity) <= 0)
                {
                    return true;
                }

                var cls = sb.ToString();
                if (!cls.Equals("Shell_TrayWnd", StringComparison.Ordinal) &&
                    !cls.Equals("Shell_SecondaryTrayWnd", StringComparison.Ordinal))
                {
                    return true;
                }

                if (GetWindowRect(hwnd, out var rect) && rect.Right > rect.Left && rect.Bottom > rect.Top)
                {
                    list.Add(new TaskbarRect(rect.Left, rect.Top, rect.Right, rect.Bottom));
                }

                return true;
            }, IntPtr.Zero);
        }
        catch
        {
            // Fall back cleanly to whatever GetMonitorInfoW already reported.
        }

        return list;
    }

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref Rect lprcMonitor, IntPtr dwData);
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int cbSize;
        public Rect rcMonitor;
        public Rect rcWork;
        public uint dwFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AppBarData
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uCallbackMessage;
        public uint uEdge;
        public Rect rc;
        public IntPtr lParam;
    }

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MonitorInfo lpmi);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out Rect lpRect);

    [DllImport("shell32.dll")]
    private static extern IntPtr SHAppBarMessage(uint dwMessage, ref AppBarData pData);
}
