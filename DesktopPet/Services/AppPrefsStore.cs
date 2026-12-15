using System;
using System.IO;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace DesktopPet.Services;

public sealed class AppPrefsData
{
    public string PaletteId { get; set; } = "classic";
    public bool MusicVibeEnabled { get; set; } = true;
    public bool FastModeDefault { get; set; } = true;
    public string GlobalHotkey { get; set; } = "Alt+Space";
    public int PomodoroWorkMinutes { get; set; } = 25;
    public int PomodoroBreakMinutes { get; set; } = 5;
    public bool DesktopCommandsEnabled { get; set; } = true;
    public bool FileAndCloudCommandsEnabled { get; set; } = true;
    public bool CliCommandsEnabled { get; set; } = false;

    // Push-to-Talk voice preferences
    public string PushToTalkHotkey { get; set; } = "F8";
    public bool PushToTalkToggleMode { get; set; } = false;
    public bool VoiceAutoSend { get; set; } = true;
    public string VoiceEngine { get; set; } = "auto";
    public string VoiceMicrophoneName { get; set; } = "";
    public bool VoicePauseMusicWhileTalking { get; set; } = false;
}

/// <summary>
/// Persists user-facing desktop preferences (theme palette, global prompt hotkey, Pomodoro
/// durations, music reaction toggle, and fast-mode default) in <c>Config/app-prefs.json</c>.
/// Preserved across portable exe refreshes and excluded from git.
/// </summary>
public sealed class AppPrefsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _path;
    private readonly ILogger<AppPrefsStore> _logger;
    private AppPrefsData _data = new();

    public AppPrefsStore(ILogger<AppPrefsStore> logger, string? customPath = null)
    {
        _logger = logger;
        _path = customPath ?? Path.Combine(AppContext.BaseDirectory, "Config", "app-prefs.json");
        Load();
    }

    public AppPrefsData Current => _data;

    public void Save()
    {
        try
        {
            _data.PomodoroWorkMinutes = Math.Clamp(_data.PomodoroWorkMinutes, 1, 180);
            _data.PomodoroBreakMinutes = Math.Clamp(_data.PomodoroBreakMinutes, 1, 60);
            var dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            File.WriteAllText(_path, JsonSerializer.Serialize(_data, JsonOptions));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not save app preferences to {Path}", _path);
        }
    }

    private void Load()
    {
        if (!File.Exists(_path))
        {
            return;
        }

        try
        {
            var loaded = JsonSerializer.Deserialize<AppPrefsData>(File.ReadAllText(_path), JsonOptions);
            if (loaded is not null)
            {
                loaded.PomodoroWorkMinutes = Math.Clamp(loaded.PomodoroWorkMinutes, 1, 180);
                loaded.PomodoroBreakMinutes = Math.Clamp(loaded.PomodoroBreakMinutes, 1, 60);
                loaded.PaletteId = string.IsNullOrWhiteSpace(loaded.PaletteId) ? "classic" : loaded.PaletteId.Trim();
                loaded.GlobalHotkey ??= "Alt+Space";
                loaded.PushToTalkHotkey ??= "F8";
                loaded.VoiceEngine = string.IsNullOrWhiteSpace(loaded.VoiceEngine) ? "auto" : loaded.VoiceEngine.Trim();
                loaded.VoiceMicrophoneName ??= string.Empty;
                _data = loaded;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not read app preferences from {Path}; using defaults", _path);
        }
    }
}
