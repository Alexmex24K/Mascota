using System;
using System.Collections.Generic;

namespace DesktopPet.Core.Actions;

/// <summary>
/// Closed allowlist of desktop actions the octopus assistant can execute on Windows.
/// No arbitrary shell or destructive operation exists outside this enum.
/// </summary>
public enum DesktopActionKind
{
    None,

    // 1. Web & Research (Level 1)
    WebSearchRead,
    FetchWebpage,
    OpenUrl,
    WebSearchOpen,

    // 2. Files, Notes & Search
    ListDirectory,
    FindFiles,
    SearchInFiles,
    ReadTextFile,
    RevealInExplorer,
    WriteTextFile,     // Level 2
    FileOrganize,      // Level 2

    // 3. Cloud Upload
    CloudUpload,       // Level 2

    // 4. Windows & Clipboard (Level 1)
    ListWindows,
    WindowControl,
    ClipboardRead,
    ClipboardWrite,

    // 5. Apps & System
    OpenApp,
    OpenFolder,
    ComposeEmail,
    SystemVitals,
    TakeScreenshot,
    LockScreen,        // Level 2
    RunCliCommand,     // Level 2 + opt-in setting

    // 6. Music & Media (Level 1)
    SpotifyPlay,
    YoutubePlay,
    MediaControl,
    VolumeControl,
}

public enum ActionRiskLevel
{
    /// <summary>Read-only or reversible action executed automatically without prompting.</summary>
    SafeAuto,

    /// <summary>Modifies user files, uploads to cloud, locks screen, or runs CLI — requires explicit user confirmation.</summary>
    RequiresConfirmation,

    /// <summary>Always denied by immutable safety policy (destructive commands, secrets, system paths).</summary>
    Blocked,
}

public sealed record DesktopAction(
    DesktopActionKind Kind,
    string Argument = "",
    IReadOnlyDictionary<string, string>? Params = null)
{
    public string GetParam(string key, string fallback = "")
    {
        if (Params is not null && Params.TryGetValue(key, out var val) && !string.IsNullOrWhiteSpace(val))
        {
            return val.Trim();
        }

        return fallback;
    }
}

public sealed record DesktopActionResult(
    bool Ok,
    string Summary,
    string? ObservationForAi = null,
    bool UserCancelled = false);

public sealed record ActionConfirmationRequest(
    string Title,
    string Detail,
    string ActionTag);
