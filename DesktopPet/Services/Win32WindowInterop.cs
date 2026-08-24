using System;
using System.Runtime.InteropServices;

namespace DesktopPet.Services;

/// <summary>
/// Thin Win32 layer for the one thing Avalonia doesn't expose directly:
/// toggling WS_EX_TRANSPARENT at runtime so the window becomes click-through
/// while idle and clickable the instant the cursor is over an opaque pixel
/// of the sprite.
/// </summary>
public static partial class Win32WindowInterop
{
    private const int GwlExStyle = -20;
    private const long WsExLayered = 0x00080000;
    private const long WsExTransparent = 0x00000020;
    private const long WsExToolWindow = 0x00000080;

    private static readonly IntPtr HwndTopmost = new(-1);
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoActivate = 0x0010;

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static partial IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static partial IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    /// <summary>
    /// Re-asserts topmost ordering. Some full-screen apps/games or other
    /// always-on-top utilities can knock a window out of the topmost band;
    /// calling this periodically keeps the pet above everything regardless.
    /// </summary>
    public static void KeepTopmost(IntPtr hwnd)
    {
        SetWindowPos(hwnd, HwndTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
    }

    public static void EnsureLayered(IntPtr hwnd)
    {
        var current = GetWindowLongPtr(hwnd, GwlExStyle).ToInt64();
        if ((current & WsExLayered) == 0)
        {
            SetWindowLongPtr(hwnd, GwlExStyle, new IntPtr(current | WsExLayered));
        }
    }

    /// <summary>
    /// Avalonia's ShowInTaskbar="False" only removes the taskbar button — it doesn't
    /// stop the window from getting its own Alt+Tab entry. WS_EX_TOOLWINDOW is the
    /// actual flag the task switcher checks, so both the pet window and the music
    /// bubble window need it or each shows up as a separate ghost entry.
    /// </summary>
    public static void HideFromAltTab(IntPtr hwnd)
    {
        var current = GetWindowLongPtr(hwnd, GwlExStyle).ToInt64();
        if ((current & WsExToolWindow) == 0)
        {
            SetWindowLongPtr(hwnd, GwlExStyle, new IntPtr(current | WsExToolWindow));
        }
    }

    public static void SetClickThrough(IntPtr hwnd, bool clickThrough)
    {
        var current = GetWindowLongPtr(hwnd, GwlExStyle).ToInt64();
        var updated = clickThrough ? current | WsExTransparent : current & ~WsExTransparent;
        if (updated != current)
        {
            SetWindowLongPtr(hwnd, GwlExStyle, new IntPtr(updated));
        }
    }
}
