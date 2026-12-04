using System;
using System.Runtime.InteropServices;
using System.Threading;
using DesktopPet.Core.Input;
using Microsoft.Extensions.Logging;

namespace DesktopPet.Services;

/// <summary>
/// Registers a single customizable Win32 global hotkey (via <c>RegisterHotKey</c>) on a dedicated
/// lightweight message-only thread so the user can summon the assistant prompt from any desktop
/// application, and rebind or disable the shortcut live from Settings without restarting.
/// </summary>
public sealed class Win32GlobalHotkeyService : IDisposable
{
    private const int HotkeyId = 0x4D50; // "MP"
    private const uint WmHotkey = 0x0312;
    private const uint WmAppRebind = 0x8001;
    private const uint WmQuit = 0x0012;

    private readonly ILogger<Win32GlobalHotkeyService> _logger;
    private readonly object _gate = new();
    private readonly ManualResetEventSlim _threadReady = new(false);

    private Thread? _thread;
    private uint _threadId;
    private bool _disposed;

    private HotkeySpec? _pendingSpec;
    private bool _lastRegisterOk;
    private int _lastWin32Error;
    private readonly ManualResetEventSlim _rebindDone = new(false);

    /// <summary>Raised on the hotkey listener thread whenever the registered shortcut is pressed.</summary>
    public event Action? Pressed;

    /// <summary>Currently active hotkey formatted for display, or empty when disabled/unregistered.</summary>
    public string ActiveHotkeyLabel { get; private set; } = string.Empty;

    public Win32GlobalHotkeyService(ILogger<Win32GlobalHotkeyService> logger)
    {
        _logger = logger;
    }

    public void Start(string? initialHotkey)
    {
        lock (_gate)
        {
            if (_thread is not null || _disposed)
            {
                return;
            }

            _thread = new Thread(MessageLoop)
            {
                Name = "DesktopPet.GlobalHotkey",
                IsBackground = true,
            };
            _thread.Start();
        }

        _threadReady.Wait(TimeSpan.FromSeconds(2));

        if (!string.IsNullOrWhiteSpace(initialHotkey))
        {
            TryRegister(initialHotkey, out _);
        }
    }

    /// <summary>
    /// Registers or unregisters (when empty) the global hotkey. Returns <see langword="false"/>
    /// with a user-facing Spanish reason if Windows or another application already owns the combo.
    /// </summary>
    public bool TryRegister(string? hotkeyText, out string? error)
    {
        error = null;
        if (_disposed || _threadId == 0)
        {
            error = "El servicio de atajos no esta activo.";
            return false;
        }

        HotkeySpec? parsed = null;
        if (!string.IsNullOrWhiteSpace(hotkeyText))
        {
            if (!HotkeySpec.TryParse(hotkeyText, out var spec))
            {
                error = "Combinacion invalida. Usa al menos Ctrl, Alt o Shift + una tecla.";
                return false;
            }

            parsed = spec;
        }

        lock (_gate)
        {
            _pendingSpec = parsed;
            _lastRegisterOk = false;
            _lastWin32Error = 0;
            _rebindDone.Reset();
            PostThreadMessage(_threadId, WmAppRebind, IntPtr.Zero, IntPtr.Zero);
        }

        if (!_rebindDone.Wait(TimeSpan.FromSeconds(2)))
        {
            error = "No se pudo aplicar el atajo a tiempo.";
            return false;
        }

        if (!_lastRegisterOk)
        {
            error = _lastWin32Error == 1409
                ? $"El atajo '{parsed!.Value.Format()}' ya esta en uso por Windows u otra app. Elige otro."
                : $"Windows rechazo el atajo '{parsed!.Value.Format()}' (codigo {_lastWin32Error}).";
            return false;
        }

        ActiveHotkeyLabel = parsed?.Format() ?? string.Empty;
        return true;
    }

    private void MessageLoop()
    {
        _threadId = GetCurrentThreadId();
        // Force message queue creation before signaling ready.
        PeekMessage(out _, IntPtr.Zero, 0, 0, 0);
        _threadReady.Set();

        var registered = false;

        try
        {
            while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                if (msg.message == WmHotkey && msg.wParam == (IntPtr)HotkeyId)
                {
                    try
                    {
                        Pressed?.Invoke();
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug(ex, "Global hotkey callback failed");
                    }
                }
                else if (msg.message == WmAppRebind)
                {
                    if (registered)
                    {
                        UnregisterHotKey(IntPtr.Zero, HotkeyId);
                        registered = false;
                    }

                    var target = _pendingSpec;
                    if (target is null)
                    {
                        _lastRegisterOk = true;
                        _logger.LogInformation("Global hotkey disabled");
                    }
                    else
                    {
                        var mods = (uint)(target.Value.Modifiers | HotkeyModifiers.NoRepeat);
                        if (RegisterHotKey(IntPtr.Zero, HotkeyId, mods, target.Value.VirtualKey))
                        {
                            registered = true;
                            _lastRegisterOk = true;
                            _logger.LogInformation("Registered global hotkey {Hotkey}", target.Value.Format());
                        }
                        else
                        {
                            _lastWin32Error = Marshal.GetLastWin32Error();
                            _lastRegisterOk = false;
                            _logger.LogWarning("Could not register global hotkey {Hotkey} (Win32 error {Err})", target.Value.Format(), _lastWin32Error);
                        }
                    }

                    _rebindDone.Set();
                }
            }
        }
        finally
        {
            if (registered)
            {
                UnregisterHotKey(IntPtr.Zero, HotkeyId);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_threadId != 0)
        {
            PostThreadMessage(_threadId, WmQuit, IntPtr.Zero, IntPtr.Zero);
        }

        _threadReady.Dispose();
        _rebindDone.Dispose();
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

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll")]
    private static extern int GetMessage(out NativeMsg lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    private static extern bool PeekMessage(out NativeMsg lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

    [DllImport("user32.dll")]
    private static extern bool PostThreadMessage(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);
}
