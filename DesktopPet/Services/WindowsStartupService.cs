using System;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace DesktopPet.Services;

public interface IWindowsStartupService
{
    bool IsEnabled();
    bool TrySetEnabled(bool enabled, out string? error);
}

/// <summary>
/// Manages per-user Windows auto-start via <c>HKCU\Software\Microsoft\Windows\CurrentVersion\Run</c>
/// without requiring administrator privileges.
/// </summary>
public sealed class WindowsStartupService : IWindowsStartupService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "DesktopPet";

    private readonly ILogger<WindowsStartupService> _logger;

    public WindowsStartupService(ILogger<WindowsStartupService> logger)
    {
        _logger = logger;
    }

    public bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            var existing = key?.GetValue(ValueName) as string;
            return !string.IsNullOrWhiteSpace(existing);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not read Windows startup registry entry");
            return false;
        }
    }

    public bool TrySetEnabled(bool enabled, out string? error)
    {
        error = null;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                ?? Registry.CurrentUser.CreateSubKey(RunKeyPath);

            if (key is null)
            {
                error = "No se pudo abrir la clave de inicio de Windows.";
                return false;
            }

            if (enabled)
            {
                var exePath = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName;
                if (string.IsNullOrWhiteSpace(exePath))
                {
                    error = "No se pudo resolver la ruta de DesktopPet.exe.";
                    return false;
                }

                key.SetValue(ValueName, $"\"{exePath}\"", RegistryValueKind.String);
                _logger.LogInformation("Enabled Windows startup for {ExePath}", exePath);
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
                _logger.LogInformation("Disabled Windows startup");
            }

            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to update Windows startup entry (enabled={Enabled})", enabled);
            error = $"No se pudo actualizar el inicio con Windows: {ex.Message}";
            return false;
        }
    }
}
