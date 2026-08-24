using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace DesktopPet.Core.Assistant;

/// <summary>
/// Finds the API keys, kept deliberately apart from <c>settings.json</c>.
///
/// settings.json is committed; keys must never be. Holding them in their own gitignored file
/// means the tunable settings stay versioned and shareable while the secrets simply are not in
/// the repository to leak. An environment variable overrides the file, which is the better
/// option on a shared or work machine where a key on disk is a key anyone with the profile can read.
/// </summary>
public sealed class ApiKeyStore
{
    private const string FileName = "ai-keys.json";

    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = true };

    private readonly Dictionary<string, string> _keys = new(StringComparer.OrdinalIgnoreCase);
    private readonly ILogger<ApiKeyStore> _logger;
    private readonly object _gate = new();

    public ApiKeyStore(ILogger<ApiKeyStore> logger)
    {
        _logger = logger;
        LoadFile();
    }

    private static string FilePath => Path.Combine(AppContext.BaseDirectory, "Config", FileName);

    /// <summary>Raised after a key is saved, so anything caching "is this usable" can re-check.</summary>
    public event Action? Changed;

    /// <summary>
    /// Writes one provider's key to the file and makes it live immediately. Providers read
    /// through this store on every call rather than capturing the key when they are built, so a
    /// key entered from the setup window works on the very next question with no restart.
    /// </summary>
    public void Save(string providerName, string key)
    {
        lock (_gate)
        {
            key = key.Trim();

            if (key.Length == 0)
            {
                _keys.Remove(providerName);
            }
            else
            {
                _keys[providerName] = key;
            }

            try
            {
                var path = FilePath;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, JsonSerializer.Serialize(_keys, SerializerOptions));

                // Name only — never the value.
                _logger.LogInformation("Saved the API key for {Provider}", providerName);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not write Config/{File}", FileName);
            }
        }

        Changed?.Invoke();
    }

    /// <summary>True when this provider has a key from either source, without revealing it.</summary>
    public bool Has(string providerName) => For(providerName) is not null;

    /// <summary>
    /// The key for a provider, or null if it has none. Checks <c>{NAME}_API_KEY</c> in the
    /// environment first, then the file.
    /// </summary>
    public string? For(string providerName)
    {
        var fromEnvironment = Environment.GetEnvironmentVariable($"{providerName.ToUpperInvariant()}_API_KEY");
        if (!string.IsNullOrWhiteSpace(fromEnvironment))
        {
            return fromEnvironment.Trim();
        }

        lock (_gate)
        {
            return _keys.TryGetValue(providerName, out var value) && !string.IsNullOrWhiteSpace(value)
                ? value.Trim()
                : null;
        }
    }

    private void LoadFile()
    {
        var path = FilePath;

        if (!File.Exists(path))
        {
            _logger.LogInformation("No Config/{File} found; the assistant will rely on environment variables", FileName);
            return;
        }

        try
        {
            var parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path));
            if (parsed is null)
            {
                return;
            }

            foreach (var pair in parsed)
            {
                _keys[pair.Key] = pair.Value;
            }

            // Names only. The values are the one thing in this app that must never reach a log file.
            _logger.LogInformation("Loaded API keys for: {Providers}", string.Join(", ", _keys.Keys));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not read Config/{File}", FileName);
        }
    }
}
