using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using DesktopPet.Core.Configuration;
using Microsoft.Extensions.Logging;

namespace DesktopPet.Core.Assistant;

public sealed record ProviderPreference(string Model, string ReasoningEffort);

/// <summary>
/// Persists per-provider model and reasoning-effort overrides chosen from the UI in
/// <c>Config/assistant-prefs.json</c>, keeping <c>Config/settings.json</c> (which is versioned
/// and contains comments) untouched while remembering the user's calibration across restarts.
/// </summary>
public sealed class AssistantPrefsStore
{
    private const string FileName = "assistant-prefs.json";
    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = true };

    private readonly Dictionary<string, ProviderPreference> _prefs = new(StringComparer.OrdinalIgnoreCase);
    private readonly ILogger<AssistantPrefsStore> _logger;
    private readonly string _filePath;

    public AssistantPrefsStore(ILogger<AssistantPrefsStore> logger, string? filePath = null)
    {
        _logger = logger;
        _filePath = filePath ?? Path.Combine(AppContext.BaseDirectory, "Config", FileName);
        Load();
    }

    /// <summary>Applies any saved model/effort overrides onto the loaded <see cref="AssistantSettings"/>.</summary>
    public void ApplyTo(AssistantSettings settings)
    {
        foreach (var provider in settings.Providers)
        {
            if (_prefs.TryGetValue(provider.Name, out var pref))
            {
                if (!string.IsNullOrWhiteSpace(pref.Model))
                {
                    provider.Model = pref.Model;
                }

                provider.ReasoningEffort = pref.ReasoningEffort ?? string.Empty;
            }
        }
    }

    /// <summary>Saves the selected model and reasoning effort for <paramref name="provider"/>.</summary>
    public void Save(AssistantProviderSettings provider, string model, string reasoningEffort)
    {
        provider.Model = model.Trim();
        provider.ReasoningEffort = reasoningEffort.Trim();
        _prefs[provider.Name] = new ProviderPreference(provider.Model, provider.ReasoningEffort);

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
            File.WriteAllText(_filePath, JsonSerializer.Serialize(_prefs, SerializerOptions));
            _logger.LogInformation(
                "Saved assistant preferences for {Provider}: model={Model}, reasoningEffort={Effort}",
                provider.Name,
                provider.Model,
                string.IsNullOrEmpty(provider.ReasoningEffort) ? "(default)" : provider.ReasoningEffort);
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
            var parsed = JsonSerializer.Deserialize<Dictionary<string, ProviderPreference>>(File.ReadAllText(_filePath));
            if (parsed is null)
            {
                return;
            }

            foreach (var pair in parsed)
            {
                _prefs[pair.Key] = pair.Value;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not read {Path}", _filePath);
        }
    }
}
