using System;
using System.IO;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace DesktopPet.Services;

public sealed record DisplayPreferences(int? AssignedScreenIndex);

/// <summary>
/// Persists the user's screen assignment (<see langword="null"/> = all screens with parabolic
/// cross-monitor jumping, or a 0-based monitor index) in <c>Config/display-prefs.json</c>.
/// </summary>
public sealed class DisplayPrefsStore
{
    private const string FileName = "display-prefs.json";
    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = true };

    private readonly ILogger<DisplayPrefsStore> _logger;
    private readonly string _filePath;

    public int? AssignedScreenIndex { get; private set; }

    public DisplayPrefsStore(ILogger<DisplayPrefsStore> logger, string? filePath = null)
    {
        _logger = logger;
        _filePath = filePath ?? Path.Combine(AppContext.BaseDirectory, "Config", FileName);
        Load();
    }

    public void Save(int? assignedScreenIndex)
    {
        AssignedScreenIndex = assignedScreenIndex;

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
            File.WriteAllText(
                _filePath,
                JsonSerializer.Serialize(new DisplayPreferences(assignedScreenIndex), SerializerOptions));
            _logger.LogInformation(
                "Saved display preference: {Screen}",
                assignedScreenIndex is null ? "All screens" : $"Screen #{assignedScreenIndex + 1}");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not write {Path}", _filePath);
        }
    }

    private void Load()
    {
        if (!File.Exists(_filePath))
        {
            return;
        }

        try
        {
            var parsed = JsonSerializer.Deserialize<DisplayPreferences>(File.ReadAllText(_filePath));
            if (parsed is not null)
            {
                AssignedScreenIndex = parsed.AssignedScreenIndex;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not read {Path}", _filePath);
        }
    }
}
