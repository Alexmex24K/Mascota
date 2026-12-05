using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using DesktopPet.Core.Actions;
using DesktopPet.Core.Assistant;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace DesktopPet.Services;

/// <summary>
/// Full native Windows executor for all 22 allowlisted desktop agent tools. Enforces the 3-tier
/// safety policy, user permission toggles from <see cref="AppPrefsStore"/>, and Level-2 user
/// confirmation callbacks before touching files, clouds, lock screen, or CLI commands.
/// </summary>
public sealed class WindowsDesktopActionExecutor : IDesktopActionExecutor
{
    private static readonly Dictionary<string, string> KnownAppMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["calculadora"] = "calc.exe",
        ["calc"] = "calc.exe",
        ["bloc de notas"] = "notepad.exe",
        ["notepad"] = "notepad.exe",
        ["paint"] = "mspaint.exe",
        ["explorador"] = "explorer.exe",
        ["explorer"] = "explorer.exe",
        ["archivos"] = "explorer.exe",
        ["chrome"] = "chrome.exe",
        ["google chrome"] = "chrome.exe",
        ["edge"] = "msedge.exe",
        ["microsoft edge"] = "msedge.exe",
        ["firefox"] = "firefox.exe",
        ["vs code"] = "code",
        ["vscode"] = "code",
        ["visual studio code"] = "code",
        ["spotify"] = "spotify:",
        ["whatsapp"] = "whatsapp:",
        ["discord"] = "discord:",
        ["word"] = "winword.exe",
        ["excel"] = "excel.exe",
        ["powerpoint"] = "powerpnt.exe",
        ["configuracion"] = "ms-settings:",
    };

    private static readonly Dictionary<string, string> SettingsUris = new(StringComparer.OrdinalIgnoreCase)
    {
        ["settings"] = "ms-settings:",
        ["wifi"] = "ms-settings:network-wifi",
        ["bluetooth"] = "ms-settings:bluetooth",
        ["display"] = "ms-settings:display",
        ["sound"] = "ms-settings:sound",
    };

    private readonly AppPrefsStore _appPrefs;
    private readonly WindowsAudioControl _audio;
    private readonly WindowsMediaControl _media;
    private readonly WindowsWindowManager _windows;
    private readonly WebResearchService _web;
    private readonly CloudAndFileService _files;
    private readonly IScreenCaptureService _screenCapture;
    private readonly ILogger<WindowsDesktopActionExecutor> _logger;

    /// <summary>Optional UI provider wired by App so clipboard tools can use Avalonia's clipboard on the UI thread.</summary>
    public Func<TopLevel?>? TopLevelProvider { get; set; }

    public WindowsDesktopActionExecutor(
        AppPrefsStore appPrefs,
        WindowsAudioControl audio,
        WindowsMediaControl media,
        WindowsWindowManager windows,
        WebResearchService web,
        CloudAndFileService files,
        IScreenCaptureService screenCapture,
        ILogger<WindowsDesktopActionExecutor> logger)
    {
        _appPrefs = appPrefs;
        _audio = audio;
        _media = media;
        _windows = windows;
        _web = web;
        _files = files;
        _screenCapture = screenCapture;
        _logger = logger;
    }

    public bool CommandsEnabled => _appPrefs.Current.DesktopCommandsEnabled;

    public string GetProgressLabel(DesktopAction action) => action.Kind switch
    {
        DesktopActionKind.WebSearchRead => "Buscando en la web…",
        DesktopActionKind.FetchWebpage => "Leyendo pagina web…",
        DesktopActionKind.OpenUrl or DesktopActionKind.WebSearchOpen => "Abriendo navegador…",
        DesktopActionKind.YoutubePlay => "Buscando en YouTube…",
        DesktopActionKind.SpotifyPlay => "Abriendo Spotify…",
        DesktopActionKind.FindFiles or DesktopActionKind.ListDirectory or DesktopActionKind.SearchInFiles => "Buscando archivos…",
        DesktopActionKind.ReadTextFile => "Leyendo archivo…",
        DesktopActionKind.WriteTextFile or DesktopActionKind.FileOrganize => "Preparando accion de archivo…",
        DesktopActionKind.CloudUpload => "Preparando subida a la nube…",
        DesktopActionKind.RunCliCommand => "Preparando comando…",
        _ => "Ejecutando accion…",
    };

    public async Task<DesktopActionResult> ExecuteAsync(
        DesktopAction action,
        Func<ActionConfirmationRequest, Task<bool>>? confirmAsync,
        CancellationToken token)
    {
        if (!_appPrefs.Current.DesktopCommandsEnabled)
        {
            return new DesktopActionResult(false, "Los comandos del pulpo estan desactivados en Configuracion -> Atajos y Sistema.");
        }

        // Granular permission checks
        if (action.Kind is DesktopActionKind.WriteTextFile or DesktopActionKind.FileOrganize or DesktopActionKind.CloudUpload &&
            !_appPrefs.Current.FileAndCloudCommandsEnabled)
        {
            return new DesktopActionResult(false, "La gestion de archivos y subida a la nube esta desactivada en Configuracion.");
        }

        if (action.Kind == DesktopActionKind.RunCliCommand && !_appPrefs.Current.CliCommandsEnabled)
        {
            return new DesktopActionResult(false, "Los comandos de terminal CLI estan desactivados. Activalos en Configuracion -> Atajos y Sistema.");
        }

        // Immutable 3-tier safety policy
        var (risk, denyReason) = ActionSafetyPolicy.Classify(action, _files.UserProfile);
        if (risk == ActionRiskLevel.Blocked)
        {
            _logger.LogWarning("Blocked desktop action {Kind}: {Reason}", action.Kind, denyReason);
            return new DesktopActionResult(false, denyReason ?? "Accion bloqueada por politica de seguridad.");
        }

        _logger.LogInformation("Executing desktop action {Kind} (risk={Risk}, arg={Arg})", action.Kind, risk, TruncateLog(action.Argument));

        switch (action.Kind)
        {
            case DesktopActionKind.WebSearchRead:
            {
                var q = action.GetParam("query", action.Argument);
                var results = await _web.SearchWebAsync(q, token);
                return new DesktopActionResult(true, $"Resultados encontrados para '{q}'.", results);
            }

            case DesktopActionKind.FetchWebpage:
            {
                var url = action.GetParam("url", action.Argument);
                var text = await _web.FetchWebpageTextAsync(url, token);
                return new DesktopActionResult(true, $"Lei el contenido de {url}.", text);
            }

            case DesktopActionKind.OpenUrl:
            {
                var url = NormalizeHttpUrl(action.GetParam("url", action.Argument));
                LaunchShell(url);
                return new DesktopActionResult(true, $"Abri {url} en tu navegador.", $"Se abrio la URL {url} en el navegador.");
            }

            case DesktopActionKind.WebSearchOpen:
            {
                var q = action.GetParam("query", action.Argument);
                var url = $"https://www.google.com/search?q={Uri.EscapeDataString(q)}";
                LaunchShell(url);
                return new DesktopActionResult(true, $"Buscando '{q}' en Google.", $"Se abrio Google con la busqueda '{q}'.");
            }

            case DesktopActionKind.SpotifyPlay:
                return await ExecuteSpotifyPlayAsync(action.GetParam("query", action.Argument));

            case DesktopActionKind.YoutubePlay:
            {
                var q = action.GetParam("query", action.Argument);
                var videoUrl = await _web.ResolveFirstYoutubeVideoUrlAsync(q, token);
                LaunchShell(videoUrl);
                return new DesktopActionResult(true, $"Reproduciendo '{q}' en YouTube.", $"Se abrio {videoUrl} en el navegador.");
            }

            case DesktopActionKind.MediaControl:
            {
                var cmd = action.GetParam("action", action.Argument);
                var (ok, msg) = await _media.ExecuteAsync(cmd);
                return new DesktopActionResult(ok, msg, msg);
            }

            case DesktopActionKind.VolumeControl:
                return ExecuteVolumeControl(action);

            case DesktopActionKind.OpenApp:
                return ExecuteOpenApp(action.GetParam("name", action.Argument));

            case DesktopActionKind.OpenFolder:
                return ExecuteOpenFolder(action.GetParam("folder", action.Argument));

            case DesktopActionKind.ComposeEmail:
            {
                var to = action.GetParam("to", action.Argument);
                var subject = action.GetParam("subject");
                var body = action.GetParam("body");
                var mailto = $"mailto:{Uri.EscapeDataString(to)}?subject={Uri.EscapeDataString(subject)}&body={Uri.EscapeDataString(body)}";
                LaunchShell(mailto);
                return new DesktopActionResult(true, $"Abri un borrador de correo para {to}.", $"Se abrio borrador de correo para {to}.");
            }

            case DesktopActionKind.ListWindows:
            {
                var list = _windows.ListVisibleWindows();
                var summary = list.Count == 0
                    ? "No detecte ventanas visibles abiertas."
                    : "Ventanas abiertas:\n" + string.Join("\n", list.Take(12).Select(w => $"- {w.ProcessName}: {w.Title}"));
                return new DesktopActionResult(true, summary, summary);
            }

            case DesktopActionKind.WindowControl:
            {
                var mode = action.GetParam("mode", "focus");
                var title = action.GetParam("title", action.Argument);
                var (ok, msg) = _windows.ControlWindow(mode, title);
                return new DesktopActionResult(ok, msg, msg);
            }

            case DesktopActionKind.ClipboardRead:
                return await ExecuteClipboardReadAsync();

            case DesktopActionKind.ClipboardWrite:
                return await ExecuteClipboardWriteAsync(action.GetParam("text", action.Argument));

            case DesktopActionKind.ListDirectory:
            {
                var folder = action.GetParam("folder", action.Argument);
                var listing = _files.ListDirectory(folder);
                return new DesktopActionResult(true, listing, listing);
            }

            case DesktopActionKind.FindFiles:
            {
                var q = action.GetParam("query", action.Argument);
                var folder = action.GetParam("folder");
                var matches = _files.FindFiles(q, string.IsNullOrWhiteSpace(folder) ? null : folder);
                var msg = matches.Count == 0
                    ? $"No encontre ningun archivo que coincida con '{q}'."
                    : $"Archivos encontrados para '{q}':\n" + string.Join("\n", matches);
                return new DesktopActionResult(matches.Count > 0, msg, msg);
            }

            case DesktopActionKind.SearchInFiles:
            {
                var q = action.GetParam("query", action.Argument);
                var folder = action.GetParam("folder");
                var res = _files.SearchInFiles(q, string.IsNullOrWhiteSpace(folder) ? null : folder);
                return new DesktopActionResult(true, res, res);
            }

            case DesktopActionKind.ReadTextFile:
            {
                var path = action.GetParam("path", action.Argument);
                var (ok, content) = _files.ReadTextFile(path);
                return new DesktopActionResult(ok, ok ? $"Lei '{Path.GetFileName(path)}'." : content, content);
            }

            case DesktopActionKind.RevealInExplorer:
            {
                var path = action.GetParam("path", action.Argument);
                var (ok, msg) = _files.RevealInExplorer(path);
                return new DesktopActionResult(ok, msg, msg);
            }

            case DesktopActionKind.SystemVitals:
            {
                var summary = _windows.BuildSystemVitalsSummary(_files.DetectSyncedClouds());
                return new DesktopActionResult(true, summary, summary);
            }

            case DesktopActionKind.TakeScreenshot:
                return await ExecuteTakeScreenshotAsync(token);

            // --- LEVEL 2 ACTIONS (ALWAYS REQUIRE USER CONFIRMATION) ---
            case DesktopActionKind.WriteTextFile:
            {
                var path = action.GetParam("path", action.Argument);
                var content = action.GetParam("content");
                var resolved = _files.ResolveUserFilePath(path);
                var approved = await AskConfirmAsync(
                    confirmAsync,
                    "GUARDAR ARCHIVO / NOTA",
                    $"Destino: {resolved}\nTamano: {content.Length} caracteres",
                    "write_text_file");
                if (!approved) return CancelledResult();
                var (ok, msg) = _files.WriteTextFile(resolved, content);
                return new DesktopActionResult(ok, msg, msg);
            }

            case DesktopActionKind.FileOrganize:
            {
                var op = action.GetParam("operation", "copy");
                var src = action.GetParam("source");
                var dst = action.GetParam("destination", action.Argument);
                var detail = op.Equals("create_folder", StringComparison.OrdinalIgnoreCase)
                    ? $"Crear carpeta:\n{_files.ResolveUserFilePath(dst)}"
                    : $"Operacion: {op.ToUpperInvariant()}\nOrigen: {src}\nDestino: {dst}";
                var approved = await AskConfirmAsync(confirmAsync, "ORGANIZAR ARCHIVOS", detail, "file_organize");
                if (!approved) return CancelledResult();
                var (ok, msg) = _files.OrganizeFile(op, src, dst);
                return new DesktopActionResult(ok, msg, msg);
            }

            case DesktopActionKind.CloudUpload:
            {
                var file = action.GetParam("file", action.Argument);
                var cloud = action.GetParam("cloud", "OneDrive");
                var prep = _files.PrepareCloudUpload(file, cloud);
                if (!prep.Ok || prep.ResolvedFile is null || prep.TargetPathOrUrl is null)
                {
                    return new DesktopActionResult(false, prep.Message, prep.Message);
                }

                var approved = await AskConfirmAsync(confirmAsync, $"SUBIR A {cloud.ToUpperInvariant()}", prep.Message, "cloud_upload");
                if (!approved) return CancelledResult();
                var (ok, msg) = _files.ExecutePreparedCloudUpload(prep.SyncedLocally, prep.ResolvedFile, prep.TargetPathOrUrl, cloud);
                return new DesktopActionResult(ok, msg, msg);
            }

            case DesktopActionKind.LockScreen:
            {
                var approved = await AskConfirmAsync(confirmAsync, "BLOQUEAR PANTALLA", "Se bloqueara la sesion actual de Windows.", "lock_screen");
                if (!approved) return CancelledResult();
                var (ok, msg) = _windows.LockScreen();
                return new DesktopActionResult(ok, msg, msg);
            }

            case DesktopActionKind.RunCliCommand:
            {
                var cmd = action.GetParam("command", action.Argument);
                var approved = await AskConfirmAsync(confirmAsync, "EJECUTAR COMANDO TERMINAL", $"PowerShell ejecutara:\n{cmd}", "run_cli_command");
                if (!approved) return CancelledResult();
                return await ExecuteSafeCliAsync(cmd, token);
            }

            default:
                return new DesktopActionResult(false, "Accion no soportada.");
        }
    }

    private async Task<DesktopActionResult> ExecuteSpotifyPlayAsync(string query)
    {
        var q = query.Trim();
        if (q.Length == 0)
        {
            return new DesktopActionResult(false, "Dime que cancion o artista buscar en Spotify.");
        }

        var hasDesktop = HasSpotifyDesktopProtocol();
        if (hasDesktop)
        {
            LaunchShell($"spotify:search:{Uri.EscapeDataString(q)}");
            await Task.Delay(700);
            await _media.ExecuteAsync("play");
            return new DesktopActionResult(true, $"Buscando '{q}' en Spotify Desktop.", $"Se abrio Spotify Desktop buscando '{q}'.");
        }

        var webUrl = $"https://open.spotify.com/search/{Uri.EscapeDataString(q)}";
        LaunchShell(webUrl);
        return new DesktopActionResult(true, $"Abri Spotify Web buscando '{q}' (Spotify Desktop no esta instalado en este PC).", $"Se abrio Spotify Web en {webUrl}.");
    }

    private DesktopActionResult ExecuteVolumeControl(DesktopAction action)
    {
        var mode = action.GetParam("mode", action.Argument).ToLowerInvariant();
        if (mode == "mute")
        {
            var (ok, msg) = _audio.SetMute(true);
            return new DesktopActionResult(ok, msg, msg);
        }

        if (mode == "unmute")
        {
            var (ok, msg) = _audio.SetMute(false);
            return new DesktopActionResult(ok, msg, msg);
        }

        if (mode == "up")
        {
            var (ok, msg) = _audio.AdjustVolume(+10);
            return new DesktopActionResult(ok, msg, msg);
        }

        if (mode == "down")
        {
            var (ok, msg) = _audio.AdjustVolume(-10);
            return new DesktopActionResult(ok, msg, msg);
        }

        if (int.TryParse(action.GetParam("level", mode), out var pct))
        {
            var (ok, msg) = _audio.SetVolumePercent(pct);
            return new DesktopActionResult(ok, msg, msg);
        }

        return new DesktopActionResult(false, "No entendi el nivel de volumen deseado.");
    }

    private DesktopActionResult ExecuteOpenApp(string appName)
    {
        var clean = appName.Trim();
        if (KnownAppMap.TryGetValue(clean, out var knownTarget))
        {
            var resolvedKnown = ResolveAppPathFromRegistry(knownTarget) ?? knownTarget;
            if (TryLaunch(resolvedKnown))
            {
                return new DesktopActionResult(true, $"Abriendo {clean}.", $"Se lanzo la aplicacion {clean}.");
            }
        }

        var exeCandidate = clean.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? clean : clean + ".exe";
        var fromReg = ResolveAppPathFromRegistry(exeCandidate);
        if (fromReg is not null && TryLaunch(fromReg))
        {
            return new DesktopActionResult(true, $"Abriendo {clean}.", $"Se abrio {fromReg}.");
        }

        var lnk = FindStartMenuShortcut(clean);
        if (lnk is not null && TryLaunch(lnk))
        {
            return new DesktopActionResult(true, $"Abriendo {Path.GetFileNameWithoutExtension(lnk)}.", $"Se abrio {lnk}.");
        }

        return new DesktopActionResult(false, $"No encontre la aplicacion '{clean}' instalada en este PC.");
    }

    private static string? ResolveAppPathFromRegistry(string exeName)
    {
        if (exeName.EndsWith(':')) return null;
        try
        {
            using var k1 = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\{exeName}");
            var p1 = k1?.GetValue(null) as string;
            if (!string.IsNullOrWhiteSpace(p1) && File.Exists(p1.Trim('"'))) return p1.Trim('"');

            using var k2 = Registry.CurrentUser.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\{exeName}");
            var p2 = k2?.GetValue(null) as string;
            if (!string.IsNullOrWhiteSpace(p2) && File.Exists(p2.Trim('"'))) return p2.Trim('"');
        }
        catch
        {
        }

        return null;
    }

    private DesktopActionResult ExecuteOpenFolder(string folderKey)
    {
        var key = folderKey.Trim();
        if (SettingsUris.TryGetValue(key, out var settingsUri))
        {
            LaunchShell(settingsUri);
            return new DesktopActionResult(true, $"Abriendo configuracion de Windows ({key}).", $"Se abrio {settingsUri}.");
        }

        var path = _files.ResolveUserFolder(key);
        if (!Directory.Exists(path))
        {
            return new DesktopActionResult(false, $"No encontre la carpeta '{key}'.");
        }

        LaunchShell(path);
        return new DesktopActionResult(true, $"Abriendo carpeta: {path}", $"Se abrio la carpeta {path}.");
    }

    private async Task<DesktopActionResult> ExecuteClipboardReadAsync()
    {
        var topLevel = TopLevelProvider?.Invoke();
        if (topLevel?.Clipboard is null)
        {
            return new DesktopActionResult(false, "No pude acceder al portapapeles.");
        }

        var text = await Dispatcher.UIThread.InvokeAsync(async () => await topLevel.Clipboard.GetTextAsync());
        if (string.IsNullOrWhiteSpace(text))
        {
            return new DesktopActionResult(false, "El portapapeles esta vacio o no contiene texto.");
        }

        var masked = ActionSafetyPolicy.MaskSensitiveClipboard(text);
        if (masked.Length > 4000) masked = masked[..4000] + "…";
        return new DesktopActionResult(true, "Lei el texto del portapapeles.", masked);
    }

    private async Task<DesktopActionResult> ExecuteClipboardWriteAsync(string text)
    {
        var topLevel = TopLevelProvider?.Invoke();
        if (topLevel?.Clipboard is null || string.IsNullOrEmpty(text))
        {
            return new DesktopActionResult(false, "No pude escribir en el portapapeles.");
        }

        await Dispatcher.UIThread.InvokeAsync(async () => await topLevel.Clipboard.SetTextAsync(text));
        return new DesktopActionResult(true, "Texto copiado al portapapeles.", "Texto copiado al portapapeles.");
    }

    private async Task<DesktopActionResult> ExecuteTakeScreenshotAsync(CancellationToken token)
    {
        var dataUrl = await Task.Run(() => _screenCapture.CaptureScreenDataUrl(), token);
        if (string.IsNullOrWhiteSpace(dataUrl))
        {
            return new DesktopActionResult(false, "No pude capturar la pantalla ahora mismo.");
        }

        var comma = dataUrl.IndexOf(',');
        if (comma < 0) return new DesktopActionResult(false, "Formato de captura no valido.");

        var isJpeg = dataUrl.StartsWith("data:image/jpeg", StringComparison.OrdinalIgnoreCase);
        var bytes = Convert.FromBase64String(dataUrl[(comma + 1)..]);
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Capturas de DesktopPet");
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, $"Captura_{DateTime.Now:yyyyMMdd_HHmmss}.{(isJpeg ? "jpg" : "png")}");
        await File.WriteAllBytesAsync(file, bytes, token);
        return new DesktopActionResult(true, $"Captura guardada en:\n{file}", $"Captura guardada en {file}.");
    }

    private static async Task<DesktopActionResult> ExecuteSafeCliAsync(string command, CancellationToken token)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
        cts.CancelAfter(TimeSpan.FromSeconds(12));

        try
        {
            var psi = new ProcessStartInfo("powershell.exe")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-NonInteractive");
            psi.ArgumentList.Add("-Command");
            psi.ArgumentList.Add(command);

            using var proc = Process.Start(psi);
            if (proc is null) return new DesktopActionResult(false, "No se pudo iniciar PowerShell.");

            var stdoutTask = proc.StandardOutput.ReadToEndAsync(cts.Token);
            var stderrTask = proc.StandardError.ReadToEndAsync(cts.Token);
            await proc.WaitForExitAsync(cts.Token);

            var output = (await stdoutTask).Trim();
            var err = (await stderrTask).Trim();
            var combined = string.IsNullOrWhiteSpace(output) ? err : output;
            if (combined.Length > 3500) combined = combined[..3500] + "…";
            var ok = proc.ExitCode == 0;
            return new DesktopActionResult(ok, ok ? "Comando ejecutado." : $"El comando termino con codigo {proc.ExitCode}.", combined);
        }
        catch (OperationCanceledException)
        {
            return new DesktopActionResult(false, "El comando tardo demasiado y se cancelo.");
        }
        catch (Exception ex)
        {
            return new DesktopActionResult(false, $"Error ejecutando comando: {ex.Message}");
        }
    }

    private static async Task<bool> AskConfirmAsync(
        Func<ActionConfirmationRequest, Task<bool>>? confirmAsync,
        string title,
        string detail,
        string tag)
    {
        if (confirmAsync is null)
        {
            return false;
        }

        return await confirmAsync(new ActionConfirmationRequest(title, detail, tag));
    }

    private static DesktopActionResult CancelledResult() =>
        new(false, "Accion cancelada por el usuario.", "El usuario cancelo la confirmacion.", UserCancelled: true);

    private static bool HasSpotifyDesktopProtocol()
    {
        try
        {
            using var k1 = Registry.ClassesRoot.OpenSubKey("spotify");
            if (k1 is not null) return true;
            using var k2 = Registry.CurrentUser.OpenSubKey(@"Software\Classes\spotify");
            return k2 is not null;
        }
        catch
        {
            return false;
        }
    }

    private static string? FindStartMenuShortcut(string appName)
    {
        var dirs = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs"),
        };

        foreach (var dir in dirs)
        {
            if (!Directory.Exists(dir)) continue;
            try
            {
                var match = Directory.EnumerateFiles(dir, "*.lnk", SearchOption.AllDirectories)
                    .FirstOrDefault(f => Path.GetFileNameWithoutExtension(f).Contains(appName, StringComparison.OrdinalIgnoreCase));
                if (match is not null) return match;
            }
            catch
            {
            }
        }

        return null;
    }

    private static string NormalizeHttpUrl(string url)
    {
        var t = url.Trim();
        return t.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || t.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            ? t
            : "https://" + t;
    }

    private static void LaunchShell(string target)
    {
        Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
    }

    private static bool TryLaunch(string target)
    {
        try
        {
            LaunchShell(target);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string TruncateLog(string s) => s.Length <= 80 ? s : s[..80] + "…";
}
