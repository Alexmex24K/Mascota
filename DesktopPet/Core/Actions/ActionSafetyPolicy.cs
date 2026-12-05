using System;
using System.IO;
using System.Text.RegularExpressions;

namespace DesktopPet.Core.Actions;

/// <summary>
/// Enforces the 3-tier security boundary (Level 1 Auto, Level 2 Confirmation, Level 3 Blocked)
/// for every desktop tool call before it ever reaches the operating system.
/// </summary>
public static class ActionSafetyPolicy
{
    private static readonly string[] SensitivePathFragments =
    {
        "ai-keys.json",
        ".env",
        ".ssh",
        "id_rsa",
        "id_ed25519",
        ".pem",
        ".key",
        ".pfx",
        ".p12",
        "credentials",
        "ntuser.dat",
        @"\windows\",
        @"\system32\",
        @"\program files",
        @"\programdata\",
    };

    private static readonly string[] BlockedApps =
    {
        "cmd", "cmd.exe", "powershell", "powershell.exe", "pwsh", "pwsh.exe",
        "regedit", "regedit.exe", "wscript", "cscript", "mshta", "diskpart", "format",
    };

    private static readonly Regex DangerousCliRegex = new(
        @"(?i)(\bremove-item\b|\brm\b|\bdel\b|\berase\b|\brmdir\b|\brd\b|\bformat\b|\bdiskpart\b|" +
        @"\breg\s+(delete|add|import)\b|\bshutdown\b|\brestart-computer\b|\bstop-computer\b|" +
        @"\btaskkill\b|\bstop-process\b|\binvoke-expression\b|\biex\b|\biwr\b|\bdownloadstring\b|" +
        @"\bnet\s+user\b|\bbcdedit\b|\btakeown\b|\bicacls\b|\bformat-volume\b|\bclear-disk\b|" +
        @"ai-keys\.json|\.ssh|>\s*\\\\)",
        RegexOptions.Compiled);

    private static readonly Regex SecretMaskRegex = new(
        @"(AIza[0-9A-Za-z_\-]{20,}|sk-[0-9A-Za-z_\-]{20,}|ghp_[0-9A-Za-z]{20,}|Bearer\s+[0-9A-Za-z._\-]{16,})",
        RegexOptions.Compiled);

    public static (ActionRiskLevel Level, string? Reason) Classify(DesktopAction action, string? userProfileOverride = null)
    {
        var userRoot = Path.GetFullPath(
            string.IsNullOrWhiteSpace(userProfileOverride)
                ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
                : userProfileOverride);

        switch (action.Kind)
        {
            case DesktopActionKind.None:
                return (ActionRiskLevel.Blocked, "Accion vacia.");

            case DesktopActionKind.OpenUrl:
            case DesktopActionKind.FetchWebpage:
            {
                var url = action.GetParam("url", action.Argument);
                if (!IsSafeHttpUrl(url))
                {
                    return (ActionRiskLevel.Blocked, "Solo se permiten enlaces http:// o https://.");
                }

                return (ActionRiskLevel.SafeAuto, null);
            }

            case DesktopActionKind.OpenApp:
            {
                var app = action.GetParam("name", action.Argument).Trim().ToLowerInvariant();
                if (app.Length == 0 || Array.Exists(BlockedApps, b => app == b || app.EndsWith("\\" + b)))
                {
                    return (ActionRiskLevel.Blocked, "Por seguridad no se permite abrir shells ni herramientas de sistema desde open_app.");
                }

                return (ActionRiskLevel.SafeAuto, null);
            }

            case DesktopActionKind.ReadTextFile:
            {
                var path = action.GetParam("path", action.Argument);
                if (IsSensitivePath(path))
                {
                    return (ActionRiskLevel.Blocked, "Por seguridad el pulpo nunca lee archivos de claves, credenciales o del sistema.");
                }

                return (ActionRiskLevel.SafeAuto, null);
            }

            case DesktopActionKind.WriteTextFile:
            {
                var path = action.GetParam("path", action.Argument);
                if (IsSensitivePath(path))
                {
                    return (ActionRiskLevel.Blocked, "Ruta sensible bloqueada por seguridad.");
                }

                if (!IsWithinAllowedUserArea(path, userRoot))
                {
                    return (ActionRiskLevel.Blocked, "Solo se permite guardar archivos dentro de tu carpeta de usuario.");
                }

                return (ActionRiskLevel.RequiresConfirmation, null);
            }

            case DesktopActionKind.FileOrganize:
            {
                var op = action.GetParam("operation", "copy").ToLowerInvariant();
                if (op is not ("create_folder" or "copy" or "move"))
                {
                    return (ActionRiskLevel.Blocked, "Solo se permite crear carpeta, copiar o mover archivos (nunca borrar).");
                }

                var src = action.GetParam("source");
                var dst = action.GetParam("destination", action.Argument);
                if ((!string.IsNullOrWhiteSpace(src) && (IsSensitivePath(src) || !IsWithinAllowedUserArea(src, userRoot))) ||
                    IsSensitivePath(dst) || !IsWithinAllowedUserArea(dst, userRoot))
                {
                    return (ActionRiskLevel.Blocked, "Solo se permiten operaciones dentro de tus carpetas de usuario y fuera de archivos sensibles.");
                }

                return (ActionRiskLevel.RequiresConfirmation, null);
            }

            case DesktopActionKind.CloudUpload:
            {
                var file = action.GetParam("file", action.Argument);
                if (IsSensitivePath(file))
                {
                    return (ActionRiskLevel.Blocked, "Por seguridad no se suben archivos de claves ni del sistema.");
                }

                return (ActionRiskLevel.RequiresConfirmation, null);
            }

            case DesktopActionKind.LockScreen:
                return (ActionRiskLevel.RequiresConfirmation, null);

            case DesktopActionKind.RunCliCommand:
            {
                var cmd = action.GetParam("command", action.Argument).Trim();
                if (cmd.Length == 0)
                {
                    return (ActionRiskLevel.Blocked, "Comando vacio.");
                }

                if (DangerousCliRegex.IsMatch(cmd))
                {
                    return (ActionRiskLevel.Blocked, "Comando bloqueado por politica de seguridad (destructivo o sensible).");
                }

                return (ActionRiskLevel.RequiresConfirmation, null);
            }

            default:
                return (ActionRiskLevel.SafeAuto, null);
        }
    }

    public static bool IsSafeHttpUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        var trimmed = url.Trim();
        if (!trimmed.Contains("://", StringComparison.Ordinal) && trimmed.Contains('.'))
        {
            trimmed = "https://" + trimmed;
        }

        return Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            && !string.IsNullOrWhiteSpace(uri.Host);
    }

    public static bool IsSensitivePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var normalized = path.Replace('/', '\\').ToLowerInvariant();
        foreach (var frag in SensitivePathFragments)
        {
            if (normalized.Contains(frag, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsWithinAllowedUserArea(string? path, string userProfileRoot)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        try
        {
            // Relative names (like "Escritorio/nota.md" or "nota.md") are resolved inside userProfileRoot by the executor.
            if (!Path.IsPathRooted(path))
            {
                return !path.Contains("..", StringComparison.Ordinal);
            }

            var full = Path.GetFullPath(path);
            var normRoot = Path.GetFullPath(userProfileRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return full.StartsWith(normRoot, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Masks obvious API keys / bearer tokens before sending clipboard contents to an LLM.</summary>
    public static string MaskSensitiveClipboard(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        return SecretMaskRegex.Replace(text, "[CLAVE_OCULTA]");
    }
}
