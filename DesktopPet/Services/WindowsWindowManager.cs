using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace DesktopPet.Services;

public sealed record OpenWindowInfo(IntPtr Handle, string Title, string ProcessName);

/// <summary>
/// Native Win32 window manager, screen lock, and system vitals provider (CPU/RAM top processes,
/// battery, free memory) modeled after modern Windows desktop agents.
/// </summary>
public sealed class WindowsWindowManager
{
    private const int SwRestore = 9;
    private const int SwMinimize = 6;
    private const int SwMaximize = 3;

    public IReadOnlyList<OpenWindowInfo> ListVisibleWindows()
    {
        var result = new List<OpenWindowInfo>();
        var selfPid = Environment.ProcessId;

        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd))
            {
                return true;
            }

            var len = GetWindowTextLengthW(hwnd);
            if (len <= 0)
            {
                return true;
            }

            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == selfPid)
            {
                return true;
            }

            var sb = new StringBuilder(len + 1);
            GetWindowTextW(hwnd, sb, sb.Capacity);
            var title = sb.ToString().Trim();
            if (title.Length == 0 || title == "Program Manager")
            {
                return true;
            }

            var procName = string.Empty;
            try
            {
                using var proc = Process.GetProcessById((int)pid);
                procName = proc.ProcessName;
            }
            catch
            {
            }

            result.Add(new OpenWindowInfo(hwnd, title, procName));
            return true;
        }, IntPtr.Zero);

        return result;
    }

    public (bool Ok, string Message) ControlWindow(string mode, string query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return (false, "Indica el nombre de la ventana o aplicacion.");
        }

        var windows = ListVisibleWindows();
        var q = query.Trim();
        var match = windows.FirstOrDefault(w =>
            w.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            w.ProcessName.Contains(q, StringComparison.OrdinalIgnoreCase));

        if (match is null)
        {
            return (false, $"No encontre ninguna ventana abierta con '{q}'.");
        }

        switch (mode.Trim().ToLowerInvariant())
        {
            case "minimize":
                ShowWindow(match.Handle, SwMinimize);
                return (true, $"Minimice '{TrimTitle(match.Title)}'.");

            case "maximize":
                ShowWindow(match.Handle, SwMaximize);
                SetForegroundWindow(match.Handle);
                return (true, $"Maximice '{TrimTitle(match.Title)}'.");

            default:
                ShowWindow(match.Handle, SwRestore);
                SetForegroundWindow(match.Handle);
                return (true, $"Traje al frente '{TrimTitle(match.Title)}'.");
        }
    }

    public (bool Ok, string Message) LockScreen()
    {
        var ok = LockWorkStation();
        return ok
            ? (true, "Pantalla bloqueada.")
            : (false, "No se pudo bloquear la pantalla.");
    }

    public string BuildSystemVitalsSummary(IReadOnlyList<SyncedCloudInfo> clouds)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Hora: {DateTime.Now:HH:mm} · {DateTime.Now:dd/MM/yyyy}");

        if (GetSystemPowerStatus(out var pwr) && pwr.BatteryLifePercent <= 100)
        {
            var charging = pwr.ACLineStatus == 1 ? "conectado a corriente" : "con bateria";
            sb.AppendLine($"Bateria: {pwr.BatteryLifePercent}% ({charging})");
        }

        var mem = new MemoryStatusEx { dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (GlobalMemoryStatusEx(ref mem))
        {
            var totalGb = mem.ullTotalPhys / (1024.0 * 1024.0 * 1024.0);
            var availGb = mem.ullAvailPhys / (1024.0 * 1024.0 * 1024.0);
            sb.AppendLine($"RAM: {mem.dwMemoryLoad}% usada ({availGb:0.0} GB libres de {totalGb:0.0} GB)");
        }

        try
        {
            var top = Process.GetProcesses()
                .Select(p =>
                {
                    try
                    {
                        var mb = p.WorkingSet64 / (1024 * 1024);
                        var name = p.ProcessName;
                        p.Dispose();
                        return (Name: name, Mb: mb);
                    }
                    catch
                    {
                        p.Dispose();
                        return (Name: string.Empty, Mb: 0L);
                    }
                })
                .Where(x => x.Name.Length > 0)
                .GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                .Select(g => (Name: g.Key, Mb: g.Sum(x => x.Mb)))
                .OrderByDescending(x => x.Mb)
                .Take(4)
                .Select(x => $"{x.Name} ({x.Mb} MB)");

            sb.AppendLine("Top RAM: " + string.Join(", ", top));
        }
        catch
        {
        }

        if (clouds.Count > 0)
        {
            sb.Append("Nubes sincronizadas: " + string.Join(", ", clouds.Select(c => c.Name)));
        }

        return sb.ToString().Trim();
    }

    private static string TrimTitle(string title) => title.Length <= 42 ? title : title[..42] + "…";

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLengthW(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool LockWorkStation();

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus lpSystemPowerStatus);

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);
}
