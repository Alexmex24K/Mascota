using System;
using System.Runtime.InteropServices;
using System.Threading;
using DesktopPet.Core.Input;
using Microsoft.Extensions.Logging;

namespace DesktopPet.Services.Voice;

/// <summary>
/// Global low-level keyboard hook (<c>WH_KEYBOARD_LL</c>) running on its own dedicated STA
/// message-pump thread (matching <see cref="Win32TopEdgeGestureWatcher"/> so it never breaches
/// Windows' <c>LowLevelHooksTimeout</c>). Enables true hold-to-talk (KeyDown -> KeyUp) as well as
/// optional single-tap toggle mode and instant Escape cancellation from any foreground app.
/// </summary>
public sealed class Win32PushToTalkHookService : IDisposable
{
    private const int WhKeyboardLl = 13;
    private const int WmKeyDown = 0x0100;
    private const int WmKeyUp = 0x0101;
    private const int WmSysKeyDown = 0x0104;
    private const int WmSysKeyUp = 0x0105;
    private const uint WmQuit = 0x0012;

    private const uint VkEscape = 0x1B;
    private const uint VkLControl = 0xA2;
    private const uint VkRControl = 0xA3;
    private const uint VkLShift = 0xA0;
    private const uint VkRShift = 0xA1;
    private const uint VkLMenu = 0xA4;
    private const uint VkRMenu = 0xA5;
    private const uint VkLWin = 0x5B;
    private const uint VkRWin = 0x5C;

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    private readonly ILogger<Win32PushToTalkHookService> _logger;
    private readonly LowLevelKeyboardProc _proc;
    private readonly object _gate = new();

    private Thread? _hookThread;
    private uint _hookThreadId;
    private IntPtr _hookHandle;
    private bool _disposed;

    private PushToTalkKeySpec? _binding;
    private bool _toggleMode;
    private bool _isHoldingKey;
    private bool _isToggleActive;
    private volatile bool _pausedForRebind;

    /// <summary>Raised on the hook thread when recording should begin.</summary>
    public event Action? RecordingStarted;

    /// <summary>Raised on the hook thread when recording should stop and transcribe.</summary>
    public event Action? RecordingStopped;

    /// <summary>Raised on the hook thread when Escape is pressed while recording.</summary>
    public event Action? RecordingCancelled;

    public string ActiveBindingLabel
    {
        get
        {
            lock (_gate)
            {
                return _binding?.Format() ?? string.Empty;
            }
        }
    }

    /// <summary>Temporarily bypasses PTT handling while Settings is capturing a new key binding.</summary>
    public bool PausedForRebind
    {
        get => _pausedForRebind;
        set => _pausedForRebind = value;
    }

    public Win32PushToTalkHookService(ILogger<Win32PushToTalkHookService> logger)
    {
        _logger = logger;
        _proc = HookCallback;
    }

    public void Start(string? initialBinding, bool toggleMode)
    {
        Configure(initialBinding, toggleMode);

        lock (_gate)
        {
            if (_hookThread is not null || _disposed)
            {
                return;
            }

            _hookThread = new Thread(RunHookThread)
            {
                Name = "DesktopPet.PushToTalkHook",
                IsBackground = true,
            };
            _hookThread.SetApartmentState(ApartmentState.STA);
            _hookThread.Start();
        }
    }

    public bool Configure(string? bindingText, bool toggleMode)
    {
        PushToTalkKeySpec? parsed = null;
        if (!string.IsNullOrWhiteSpace(bindingText))
        {
            if (!PushToTalkKeySpec.TryParse(bindingText, out var spec))
            {
                return false;
            }

            parsed = spec;
        }

        lock (_gate)
        {
            _binding = parsed;
            _toggleMode = toggleMode;
            _isHoldingKey = false;
            _isToggleActive = false;
        }

        _logger.LogInformation("Push-to-Talk binding configured: {Key} (toggle={Toggle})", parsed?.Format() ?? "(disabled)", toggleMode);
        return true;
    }

    /// <summary>Resets toggle/hold state if recording ended externally (e.g. max duration or error).</summary>
    public void NotifyExternalStop()
    {
        lock (_gate)
        {
            _isHoldingKey = false;
            _isToggleActive = false;
        }
    }

    private void RunHookThread()
    {
        _hookThreadId = GetCurrentThreadId();
        _hookHandle = SetWindowsHookExW(WhKeyboardLl, _proc, GetModuleHandleW(null), 0);

        if (_hookHandle == IntPtr.Zero)
        {
            _logger.LogWarning("Push-to-Talk keyboard hook failed to install (error {Err})", Marshal.GetLastWin32Error());
            return;
        }

        _logger.LogDebug("Push-to-Talk keyboard hook installed on thread {ThreadId}", _hookThreadId);

        while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }

        UnhookWindowsHookEx(_hookHandle);
        _hookHandle = IntPtr.Zero;
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode < 0 || _pausedForRebind)
        {
            return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        var msg = wParam.ToInt32();
        var isDown = msg is WmKeyDown or WmSysKeyDown;
        var isUp = msg is WmKeyUp or WmSysKeyUp;
        if (!isDown && !isUp)
        {
            return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        var data = Marshal.PtrToStructure<KbdLlHookStruct>(lParam);
        var vk = data.vkCode;

        PushToTalkKeySpec? binding;
        bool toggleMode;
        bool holding;
        bool toggleActive;

        lock (_gate)
        {
            binding = _binding;
            toggleMode = _toggleMode;
            holding = _isHoldingKey;
            toggleActive = _isToggleActive;
        }

        if (binding is null)
        {
            return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        // Escape immediately cancels an active voice capture.
        if (isDown && vk == VkEscape && (holding || toggleActive))
        {
            lock (_gate)
            {
                _isHoldingKey = false;
                _isToggleActive = false;
            }

            FireAsync(() => RecordingCancelled?.Invoke());
            return (IntPtr)1;
        }

        var target = binding.Value;

        if (isDown && vk == target.VirtualKey && AreRequiredModifiersPressed(target))
        {
            if (toggleMode)
            {
                if (holding)
                {
                    // Ignore keyboard auto-repeat while key stays down in toggle mode.
                    return (IntPtr)1;
                }

                bool startNow;
                lock (_gate)
                {
                    _isHoldingKey = true;
                    _isToggleActive = !_isToggleActive;
                    startNow = _isToggleActive;
                }

                FireAsync(startNow ? () => RecordingStarted?.Invoke() : () => RecordingStopped?.Invoke());
                return (IntPtr)1;
            }

            if (!holding)
            {
                lock (_gate)
                {
                    _isHoldingKey = true;
                }

                FireAsync(() => RecordingStarted?.Invoke());
            }

            // Swallow the matched PTT key so F8 / combo doesn't trigger random app actions while holding.
            return (IntPtr)1;
        }

        if (isUp && vk == target.VirtualKey)
        {
            if (toggleMode)
            {
                if (holding)
                {
                    lock (_gate)
                    {
                        _isHoldingKey = false;
                    }

                    return (IntPtr)1;
                }
            }
            else if (holding)
            {
                lock (_gate)
                {
                    _isHoldingKey = false;
                }

                FireAsync(() => RecordingStopped?.Invoke());
                return (IntPtr)1;
            }
        }

        return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }

    private static bool AreRequiredModifiersPressed(PushToTalkKeySpec target)
    {
        var required = target.Modifiers;
        if (required == HotkeyModifiers.None)
        {
            // For standalone keys like F8 or RightCtrl, ignore the target key itself and ensure no
            // other modifier is held so Ctrl+F8 / Alt+F8 still work normally in other apps.
            var vk = target.VirtualKey;
            return (vk == VkLControl || !IsKeyDown(VkLControl)) &&
                   (vk == VkRControl || !IsKeyDown(VkRControl)) &&
                   (vk == VkLMenu || !IsKeyDown(VkLMenu)) &&
                   (vk == VkRMenu || !IsKeyDown(VkRMenu)) &&
                   (vk == VkLShift || !IsKeyDown(VkLShift)) &&
                   (vk == VkRShift || !IsKeyDown(VkRShift)) &&
                   (vk == VkLWin || !IsKeyDown(VkLWin)) &&
                   (vk == VkRWin || !IsKeyDown(VkRWin));
        }

        if ((required & HotkeyModifiers.Control) != 0 && !(IsKeyDown(VkLControl) || IsKeyDown(VkRControl))) return false;
        if ((required & HotkeyModifiers.Alt) != 0 && !(IsKeyDown(VkLMenu) || IsKeyDown(VkRMenu))) return false;
        if ((required & HotkeyModifiers.Shift) != 0 && !(IsKeyDown(VkLShift) || IsKeyDown(VkRShift))) return false;
        if ((required & HotkeyModifiers.Win) != 0 && !(IsKeyDown(VkLWin) || IsKeyDown(VkRWin))) return false;
        return true;
    }

    private static bool IsKeyDown(uint vk) => (GetAsyncKeyState((int)vk) & 0x8000) != 0;

    /// <summary>
    /// Never run audio/UI work synchronously inside the low-level keyboard hook callback — dispatch
    /// onto the ThreadPool so <c>HookCallback</c> returns in microseconds.
    /// </summary>
    private static void FireAsync(Action callback)
    {
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                callback();
            }
            catch
            {
                // Logged by subscriber.
            }
        });
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_hookThreadId != 0)
        {
            PostThreadMessageW(_hookThreadId, WmQuit, IntPtr.Zero, IntPtr.Zero);
            _hookThreadId = 0;
        }

        _hookThread = null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KbdLlHookStruct
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMsg
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int ptX;
        public int ptY;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookExW(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern int GetMessageW(out NativeMsg lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref NativeMsg lpMsg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessageW(ref NativeMsg lpMsg);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostThreadMessageW(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);
}
