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

    private readonly Dictionary<string, string> _keys = new(StringComparer.OrdinalIgnoreCase);
    private readonly ILogger<ApiKeyStore> _logger;

    public ApiKeyStore(ILogger<ApiKeyStore> logger)
    {
        _logger = logger;
        LoadFile();
    }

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

        return _keys.TryGetValue(providerName, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value.Trim()
            : null;
    }

    private void LoadFile()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Config", FileName);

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
