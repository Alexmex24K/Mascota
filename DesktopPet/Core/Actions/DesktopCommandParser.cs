using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DesktopPet.Core.Actions;

/// <summary>
/// Dual parser supporting:
/// 1. Instant 0 ms local parsing for direct unambiguous Windows commands (Spotify, YouTube, media,
///    volume, opening apps/folders, window management, system vitals, lock screen).
/// 2. Structured <c>[[TOOL:tool_name|{...}]]</c> extraction from AI replies during multi-step agent
///    reasoning, plus live SSE stripping so internal tool tags never flash in the speech bubble.
/// </summary>
public static class DesktopCommandParser
{
    private static readonly Regex VolumePercentRegex = new(
        @"(?:volumen|volume).{0,18}?\b(?<pct>\d{1,3})\s*%?",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex SpotifyQueryRegex = new(
        @"^(?:busca(?:me)?|pon(?:me)?|reproduce|escucha(?:r)?|coloca(?:me)?|play)\s+(?<q>.+?)\s+en\s+spotify(?:\s+y\s+(?:reproducelo|reproducela|ponlo|ponla|play))?[.!?]*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex SpotifyInvertedRegex = new(
        @"^(?:busca(?:me)?|pon(?:me)?|reproduce|escucha(?:r)?|coloca(?:me)?|play)\s+en\s+(?:mi\s+)?spotify\s+(?<q>.+?)[.!?]*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex YoutubeQueryRegex = new(
        @"^(?:busca(?:me)?|pon(?:me)?|reproduce|abre|coloca(?:me)?|play)\s+(?<q>.+?)\s+en\s+youtube(?:\s+y\s+(?:reproducelo|reproducela|ponlo|ponla|play))?[.!?]*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex YoutubeInvertedRegex = new(
        @"^(?:busca(?:me)?|pon(?:me)?|reproduce|abre|coloca(?:me)?|play)\s+en\s+(?:mi\s+)?youtube\s+(?<q>.+?)[.!?]*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex GoogleSearchRegex = new(
        @"^(?:busca(?:me)?\s+en\s+google|googlea)\s+(?<q>.+?)[.!?]*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex OpenCommandRegex = new(
        @"^(?:abre(?:me)?|inicia|lanza|ejecuta|open)\s+(?:el\s+|la\s+|los\s+|las\s+)?(?<target>.+?)[.!?]*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex WindowActionRegex = new(
        @"^(?<verb>minimiza|maximiza|enfoca|trae\s+al\s+frente|muestra)\s+(?:el\s+|la\s+)?(?<target>.+?)[.!?]*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // Tolerates all common LLM tool-tag variants while preserving single ']' inside JSON values:
    // [[TOOL:name|{"k":"v"}]], [[TOOL:name{"k":"v"}]], [[TOOL:name {"k":"v"}]],
    // [[TOOL:name:{"k":"v"}]], [[TOOL:name|plain arg]], and single-bracket [TOOL:name|...].
    private static readonly Regex ToolTagRegex = new(
        @"\[\[\s*TOOL\s*:\s*(?<name>[a-zA-Z0-9_]+)(?:\s*(?:\||:|\s)\s*(?<payload>[\s\S]*?)|(?<payload>\{[\s\S]*?\}))?\s*\]\]|\[\s*TOOL\s*:\s*(?<name>[a-zA-Z0-9_]+)(?:\s*(?:\||:|\s)\s*(?<payload>[^\]]*?)|(?<payload>\{[^\]]*?\}))?\s*\]",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Dictionary<string, string> KnownFolderAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["descargas"] = "downloads",
        ["downloads"] = "downloads",
        ["documentos"] = "documents",
        ["documents"] = "documents",
        ["escritorio"] = "desktop",
        ["desktop"] = "desktop",
        ["imagenes"] = "pictures",
        ["fotos"] = "pictures",
        ["pictures"] = "pictures",
        ["musica"] = "music",
        ["videos"] = "videos",
        ["onedrive"] = "onedrive",
        ["configuracion de windows"] = "settings",
        ["ajustes de windows"] = "settings",
        ["wifi"] = "wifi",
        ["wi-fi"] = "wifi",
        ["bluetooth"] = "bluetooth",
        ["pantalla"] = "display",
        ["sonido"] = "sound",
    };

    private static readonly Dictionary<string, string> KnownSiteAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["youtube"] = "https://www.youtube.com",
        ["spotify"] = "https://open.spotify.com",
        ["gmail"] = "https://mail.google.com",
        ["google"] = "https://www.google.com",
        ["google drive"] = "https://drive.google.com",
        ["drive"] = "https://drive.google.com",
        ["github"] = "https://github.com",
        ["chatgpt"] = "https://chatgpt.com",
        ["whatsapp web"] = "https://web.whatsapp.com",
    };

    /// <summary>
    /// Attempts to parse an immediate single-step local command (0 ms, no AI round-trip).
    /// Returns null for conversational prompts or multi-step requests that should go through the AI agent.
    /// </summary>
    public static DesktopAction? ParseLocal(string? prompt)
    {
        if (string.IsNullOrWhiteSpace(prompt))
        {
            return null;
        }

        var trimmed = prompt.Trim();
        var norm = Normalize(trimmed).TrimStart('¿', '¡', '"', '\'', ' ');

        // Never intercept educational / explanatory questions or multi-step prompts asking for AI reasoning.
        if (norm.StartsWith("que es ") || norm.StartsWith("como ") ||
            norm.StartsWith("explica") || norm.StartsWith("resume") ||
            norm.StartsWith("traduce") || norm.StartsWith("what is ") ||
            norm.Contains(" y explica") || norm.Contains(" y resum") ||
            norm.Contains(" y guarda") || norm.Contains(" y sub") ||
            norm.Contains(" para explicar"))
        {
            return null;
        }

        // 1. Spotify / YouTube direct play (both word orders)
        var sp = SpotifyQueryRegex.Match(norm);
        if (!sp.Success) sp = SpotifyInvertedRegex.Match(norm);
        if (sp.Success)
        {
            return new DesktopAction(DesktopActionKind.SpotifyPlay, sp.Groups["q"].Value.Trim());
        }

        var yt = YoutubeQueryRegex.Match(norm);
        if (!yt.Success) yt = YoutubeInvertedRegex.Match(norm);
        if (yt.Success)
        {
            return new DesktopAction(DesktopActionKind.YoutubePlay, yt.Groups["q"].Value.Trim());
        }

        // 2. Native SMTC media control (flexible phrasing including "en mi spotify", "la musica", etc.)
        if (norm is "pausa" or "pausar" or "pause" ||
            norm.StartsWith("pausa la musica") || norm.StartsWith("pausar la musica") ||
            norm.StartsWith("pausa spotify") || norm.StartsWith("pausa mi spotify") ||
            norm.StartsWith("deten la musica") || norm.StartsWith("para la musica"))
        {
            return new DesktopAction(DesktopActionKind.MediaControl, "pause");
        }

        if (norm is "reproduce" or "play" or "reanuda" or "resume" ||
            norm.StartsWith("reanuda la musica") || norm.StartsWith("pon play") ||
            norm.StartsWith("continua la musica") || norm.StartsWith("reproduce la musica"))
        {
            return new DesktopAction(DesktopActionKind.MediaControl, "play");
        }

        if (norm is "siguiente" or "next" or "next song" ||
            norm.Contains("siguiente cancion") || norm.Contains("cambia de cancion") ||
            norm.Contains("cambia la cancion") || norm.Contains("pasa la cancion") ||
            norm.Contains("pasa de cancion") || norm.Contains("pasar de cancion") ||
            norm.Contains("siguiente tema"))
        {
            return new DesktopAction(DesktopActionKind.MediaControl, "next");
        }

        if (norm is "anterior" or "previous" or "prev" ||
            norm.Contains("cancion anterior") || norm.Contains("regresa la cancion") ||
            norm.Contains("vuelve a la cancion anterior") || norm.Contains("tema anterior"))
        {
            return new DesktopAction(DesktopActionKind.MediaControl, "prev");
        }

        // 3. Volume control (exact % or step or mute)
        if (norm.Contains("silencia") || norm is "mute" or "pon mute" or "sin sonido")
        {
            return new DesktopAction(DesktopActionKind.VolumeControl, "mute");
        }

        if (norm.Contains("quita el silencio") || norm.Contains("quitar silencio") || norm is "unmute" or "activa el sonido")
        {
            return new DesktopAction(DesktopActionKind.VolumeControl, "unmute");
        }

        var volPct = VolumePercentRegex.Match(norm);
        if (volPct.Success && int.TryParse(volPct.Groups["pct"].Value, out var pct))
        {
            pct = Math.Clamp(pct, 0, 100);
            return new DesktopAction(DesktopActionKind.VolumeControl, "set", new Dictionary<string, string> { ["level"] = pct.ToString(CultureInfo.InvariantCulture) });
        }

        if (norm.Contains("sube el volumen") || norm.Contains("subir volumen") || norm.Contains("mas volumen") || norm is "volume up")
        {
            return new DesktopAction(DesktopActionKind.VolumeControl, "up");
        }

        if (norm.Contains("baja el volumen") || norm.Contains("bajar volumen") || norm.Contains("menos volumen") || norm is "volume down")
        {
            return new DesktopAction(DesktopActionKind.VolumeControl, "down");
        }

        // 4. Direct Google search
        var gg = GoogleSearchRegex.Match(norm);
        if (gg.Success)
        {
            return new DesktopAction(DesktopActionKind.WebSearchOpen, gg.Groups["q"].Value.Trim());
        }

        // 5. Window management
        if (norm.Contains("que ventanas") || norm.Contains("ventanas abiertas") || norm is "lista ventanas")
        {
            return new DesktopAction(DesktopActionKind.ListWindows);
        }

        var winMatch = WindowActionRegex.Match(norm);
        if (winMatch.Success)
        {
            var verb = winMatch.Groups["verb"].Value;
            var mode = verb.StartsWith("minimiza") ? "minimize"
                : verb.StartsWith("maximiza") ? "maximize"
                : "focus";
            return new DesktopAction(
                DesktopActionKind.WindowControl,
                winMatch.Groups["target"].Value.Trim(),
                new Dictionary<string, string> { ["mode"] = mode, ["title"] = winMatch.Groups["target"].Value.Trim() });
        }

        // 6. Screenshot / Vitals / Lock screen
        if (norm.Contains("toma una captura") || norm.Contains("tomar captura") || norm.Contains("guarda captura") || norm is "captura de pantalla")
        {
            return new DesktopAction(DesktopActionKind.TakeScreenshot);
        }

        if (norm.Contains("cuanta bateria") || norm.Contains("estado del sistema") || norm.Contains("consume mas ram") || norm.Contains("procesos pesados"))
        {
            return new DesktopAction(DesktopActionKind.SystemVitals);
        }

        if (norm is "bloquea la pantalla" or "bloquear pantalla" or "bloquea el pc" or "bloquea la computadora" or "lock screen")
        {
            return new DesktopAction(DesktopActionKind.LockScreen);
        }

        // 7. Open folder / known site / URL / installed app
        var openMatch = OpenCommandRegex.Match(norm);
        if (openMatch.Success)
        {
            var target = openMatch.Groups["target"].Value.Trim();
            if (target.Length > 0 && !target.Contains(" y "))
            {
                if (KnownFolderAliases.TryGetValue(target, out var folderKey))
                {
                    return new DesktopAction(DesktopActionKind.OpenFolder, folderKey);
                }

                if (KnownSiteAliases.TryGetValue(target, out var siteUrl))
                {
                    return new DesktopAction(DesktopActionKind.OpenUrl, siteUrl);
                }

                if (target.Contains('.') && !target.Contains(' ') && ActionSafetyPolicy.IsSafeHttpUrl(target))
                {
                    var fullUrl = target.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? target : "https://" + target;
                    return new DesktopAction(DesktopActionKind.OpenUrl, fullUrl);
                }

                return new DesktopAction(DesktopActionKind.OpenApp, target);
            }
        }

        return null;
    }

    /// <summary>
    /// Extracts one or more structured <c>[[TOOL:name|payload]]</c> directives emitted by the AI
    /// model (tolerating missing pipe/space/colon variants), returning the clean user-facing text.
    /// </summary>
    public static string ExtractAiToolCall(string rawReply, out DesktopAction? action)
    {
        var cleaned = ExtractAiToolCalls(rawReply, out var actions);
        action = actions.Count > 0 ? actions[0] : null;
        return cleaned;
    }

    public static string ExtractAiToolCalls(string rawReply, out IReadOnlyList<DesktopAction> actions)
    {
        var list = new List<DesktopAction>();
        actions = list;
        if (string.IsNullOrWhiteSpace(rawReply))
        {
            return string.Empty;
        }

        foreach (Match match in ToolTagRegex.Matches(rawReply))
        {
            var toolName = match.Groups["name"].Value.Trim();
            var payload = match.Groups["payload"].Value.Trim();
            if (TryMapToolName(toolName, out var kind))
            {
                var dict = ParsePayloadParams(payload, out var primaryArg);
                list.Add(new DesktopAction(kind, primaryArg, dict));
            }
        }

        var cleaned = ToolTagRegex.Replace(rawReply, string.Empty).Trim();
        return cleaned;
    }

    /// <summary>Hides complete or partial <c>[[TOOL:...</c> / <c>[TOOL:...</c> directives while streaming so internal syntax never flashes on screen.</summary>
    public static string StripLiveToolTag(string partialText)
    {
        if (string.IsNullOrEmpty(partialText))
        {
            return partialText;
        }

        var withoutComplete = ToolTagRegex.Replace(partialText, string.Empty);
        var openIdx = withoutComplete.IndexOf("[[TOOL", StringComparison.OrdinalIgnoreCase);
        if (openIdx < 0)
        {
            openIdx = withoutComplete.IndexOf("[TOOL", StringComparison.OrdinalIgnoreCase);
        }

        if (openIdx >= 0)
        {
            return withoutComplete[..openIdx].TrimEnd();
        }

        if (withoutComplete.EndsWith("[[", StringComparison.Ordinal))
        {
            return withoutComplete[..^2].TrimEnd();
        }

        return withoutComplete.TrimEnd();
    }

    private static Dictionary<string, string>? ParsePayloadParams(string payload, out string primaryArg)
    {
        primaryArg = payload;
        if (string.IsNullOrWhiteSpace(payload) || !payload.StartsWith('{'))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(payload);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                dict[prop.Name] = prop.Value.ValueKind == JsonValueKind.String
                    ? (prop.Value.GetString() ?? string.Empty)
                    : prop.Value.ToString();
            }

            // Pick a sensible primary argument for convenience
            foreach (var key in new[] { "query", "url", "path", "file", "name", "command", "text", "title", "target", "action", "mode", "folder" })
            {
                if (dict.TryGetValue(key, out var val) && !string.IsNullOrWhiteSpace(val))
                {
                    primaryArg = val;
                    break;
                }
            }

            return dict;
        }
        catch
        {
            return null;
        }
    }

    private static bool TryMapToolName(string name, out DesktopActionKind kind)
    {
        kind = name.ToLowerInvariant() switch
        {
            "web_search_read" => DesktopActionKind.WebSearchRead,
            "fetch_webpage" => DesktopActionKind.FetchWebpage,
            "open_url" => DesktopActionKind.OpenUrl,
            "web_search_open" or "web_search" => DesktopActionKind.WebSearchOpen,
            "list_directory" => DesktopActionKind.ListDirectory,
            "find_files" => DesktopActionKind.FindFiles,
            "search_in_files" => DesktopActionKind.SearchInFiles,
            "read_text_file" => DesktopActionKind.ReadTextFile,
            "reveal_in_explorer" => DesktopActionKind.RevealInExplorer,
            "write_text_file" => DesktopActionKind.WriteTextFile,
            "file_organize" => DesktopActionKind.FileOrganize,
            "cloud_upload" => DesktopActionKind.CloudUpload,
            "list_windows" => DesktopActionKind.ListWindows,
            "window_control" => DesktopActionKind.WindowControl,
            "clipboard_read" => DesktopActionKind.ClipboardRead,
            "clipboard_write" => DesktopActionKind.ClipboardWrite,
            "open_app" => DesktopActionKind.OpenApp,
            "open_folder" => DesktopActionKind.OpenFolder,
            "compose_email" => DesktopActionKind.ComposeEmail,
            "system_vitals" or "list_top_processes" => DesktopActionKind.SystemVitals,
            "take_screenshot" => DesktopActionKind.TakeScreenshot,
            "lock_screen" => DesktopActionKind.LockScreen,
            "run_cli_command" => DesktopActionKind.RunCliCommand,
            "spotify_play" => DesktopActionKind.SpotifyPlay,
            "youtube_play" => DesktopActionKind.YoutubePlay,
            "media_control" => DesktopActionKind.MediaControl,
            "volume_control" => DesktopActionKind.VolumeControl,
            _ => DesktopActionKind.None,
        };
        return kind != DesktopActionKind.None;
    }

    private static string Normalize(string text)
    {
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
            {
                sb.Append(char.ToLowerInvariant(ch));
            }
        }

        return sb.ToString().Normalize(NormalizationForm.FormC);
    }
}
