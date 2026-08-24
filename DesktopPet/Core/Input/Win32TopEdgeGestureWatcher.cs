using System;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Extensions.Logging;

namespace DesktopPet.Core.Input;

/// <inheritdoc cref="ITopEdgeGestureWatcher"/>
public sealed partial class Win32TopEdgeGestureWatcher : ITopEdgeGestureWatcher
{
    private const int WhMouseLl = 14;
    private const int WmMouseMove = 0x0200;
    private const int WmLButtonDown = 0x0201;
    private const int WmQuit = 0x0012;
    private const int SmCxscreen = 0;

    /// <summary>
    /// Y at or below which the cursor counts as touching the ceiling. Windows clamps the pointer
    /// to Y=0 at the top of the screen, so a deliberate shove upwards always lands here however
    /// hard it's thrown; one extra row of slack absorbs the odd coalesced move event that reports
    /// the position just before the clamp.
    /// </summary>
    private const int TopEdgeTouchY = 1;

    /// <summary>
    /// Y the cursor has to drop back below before another touch can register. Deliberately far
    /// from <see cref="TopEdgeTouchY"/> rather than one pixel under it: without that hysteresis
    /// band, a pointer resting against the top edge jitters across the threshold on its own and
    /// reads as an endless stream of taps.
    /// </summary>
    private const int ReArmY = 24;

    /// <summary>How far either side of horizontal screen-center a touch may land to qualify.</summary>
    private const int CenterToleranceX = 200;

    /// <summary>
    /// Milliseconds allowed between the two touches. Much longer than the system double-click
    /// time, which describes two clicks of a stationary mouse — this gesture needs the pointer
    /// physically dragged down off the edge and shoved back up in between, and holding it to
    /// button-tapping speed makes it feel broken rather than precise.
    /// </summary>
    private const int DoubleTouchWindowMs = 900;

    [StructLayout(LayoutKind.Sequential)]
    private struct PointInt32
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MsllHookStruct
    {
        public PointInt32 Pt;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public IntPtr DwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public IntPtr Hwnd;
        public uint Message;
        public IntPtr WParam;
        public IntPtr LParam;
        public uint Time;
        public PointInt32 Pt;
    }

    private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial IntPtr SetWindowsHookExW(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnhookWindowsHookEx(IntPtr hhk);

    [LibraryImport("user32.dll")]
    private static partial IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [LibraryImport("kernel32.dll", EntryPoint = "GetModuleHandleW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr GetModuleHandle(string? lpModuleName);

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int nIndex);

    [LibraryImport("user32.dll", EntryPoint = "GetMessageW")]
    private static partial int GetMessage(out Msg lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [LibraryImport("user32.dll", EntryPoint = "TranslateMessage")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TranslateMessage(ref Msg lpMsg);

    [LibraryImport("user32.dll", EntryPoint = "DispatchMessageW")]
    private static partial IntPtr DispatchMessage(ref Msg lpMsg);

    [LibraryImport("user32.dll", EntryPoint = "PostThreadMessageW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostThreadMessage(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();

    private readonly ILogger<Win32TopEdgeGestureWatcher> _logger;

    // Kept alive for the hook's whole lifetime — native code holds a raw function pointer to
    // this delegate, and letting it get garbage-collected would crash the process on the next move.
    private readonly LowLevelMouseProc _proc;

    private IntPtr _hookHandle;
    private Thread? _hookThread;
    private uint _hookThreadId;

    /// <summary>False while the cursor is still up against the edge from the previous touch — see <see cref="ReArmY"/>.</summary>
    private bool _armed = true;

    private DateTime _lastTouchUtc;

    /// <summary>Raised on the hook's own thread — subscribers touching UI must marshal.</summary>
    public event Action? DoubleTappedTopEdge;

    /// <inheritdoc/>
    public event Action<int, int>? LeftButtonPressed;

    public Win32TopEdgeGestureWatcher(ILogger<Win32TopEdgeGestureWatcher> logger)
    {
        _logger = logger;
        _proc = HookCallback;
    }

    public void Start()
    {
        if (_hookThread is not null)
        {
            return;
        }

        _hookThread = new Thread(RunHookThread)
        {
            IsBackground = true,
            Name = "TopEdgeGestureHook",
        };

        _hookThread.SetApartmentState(ApartmentState.STA);
        _hookThread.Start();
    }

    /// <summary>
    /// Owns the hook for its whole life: installs it, pumps messages until asked to quit, then
    /// tears it down on the same thread that created it.
    ///
    /// The dedicated thread is the entire point. Windows only ever calls a low-level hook on a
    /// thread that is pumping messages, and it silently stops delivering to any hook whose thread
    /// fails to answer within LowLevelHooksTimeout — 300ms by default. Installed from the UI
    /// thread, this hook shares that thread with the pet's 30fps render loop and the drawer's and
    /// bubble's animation timers, blows the deadline under load, and gets quietly cut off: the
    /// gesture then does nothing at all until the app is restarted, with no error anywhere. Here
    /// the thread does nothing but wait on <c>GetMessage</c>, so it always answers instantly.
    /// </summary>
    private void RunHookThread()
    {
        _hookThreadId = GetCurrentThreadId();
        _hookHandle = SetWindowsHookExW(WhMouseLl, _proc, GetModuleHandle(null), 0);

        if (_hookHandle == IntPtr.Zero)
        {
            _logger.LogWarning("Top-edge gesture hook failed to install: {Error}", Marshal.GetLastWin32Error());
            return;
        }

        _logger.LogDebug("Top-edge gesture hook installed on thread {ThreadId}", _hookThreadId);

        while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessage(ref msg);
        }

        UnhookWindowsHookEx(_hookHandle);
        _hookHandle = IntPtr.Zero;
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            if (wParam == WmMouseMove)
            {
                var data = Marshal.PtrToStructure<MsllHookStruct>(lParam);
                HandleMove(data.Pt.X, data.Pt.Y);
            }
            else if (wParam == WmLButtonDown)
            {
                var data = Marshal.PtrToStructure<MsllHookStruct>(lParam);
                LeftButtonPressed?.Invoke(data.Pt.X, data.Pt.Y);
            }
        }

        return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }

    private void HandleMove(int x, int y)
    {
        if (y > ReArmY)
        {
            _armed = true;
            return;
        }

        if (y > TopEdgeTouchY || !_armed)
        {
            return;
        }

        // Any contact with the ceiling consumes the arm, even off to the side. Disarming only on
        // center hits would let the pointer slide along the top edge in and out of the center
        // zone and rack up "taps" without ever leaving the edge.
        _armed = false;

        var screenCenterX = GetSystemMetrics(SmCxscreen) / 2;
        if (Math.Abs(x - screenCenterX) > CenterToleranceX)
        {
            return;
        }

        var now = DateTime.UtcNow;
        if ((now - _lastTouchUtc).TotalMilliseconds <= DoubleTouchWindowMs)
        {
            // Reset rather than chain — a third tap shortly after shouldn't fire again immediately.
            _lastTouchUtc = default;
            _logger.LogDebug("Top edge tapped twice at ({X},{Y}) — opening drawer", x, y);
            DoubleTappedTopEdge?.Invoke();
            return;
        }

        _lastTouchUtc = now;
    }

    public void Dispose()
    {
        // Breaks the pump's GetMessage loop, which then unhooks on the same thread that installed
        // the hook — the only thread allowed to.
        if (_hookThreadId != 0)
        {
            PostThreadMessage(_hookThreadId, WmQuit, IntPtr.Zero, IntPtr.Zero);
            _hookThreadId = 0;
        }

        _hookThread = null;
    }
}
