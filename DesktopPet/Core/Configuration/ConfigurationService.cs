using System;
using System.IO;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace DesktopPet.Core.Configuration;

/// <inheritdoc cref="IConfigurationService"/>
public sealed class ConfigurationService : IConfigurationService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly ILogger<ConfigurationService> _logger;
    private readonly string _configDirectory;

    public PetSettings Settings { get; private set; } = new();
    public BehaviourConfig Behaviour { get; private set; } = new();
    public AnimationSheetConfig Animations { get; private set; } = new();

    public ConfigurationService(ILogger<ConfigurationService> logger)
    {
        _logger = logger;
        _configDirectory = Path.Combine(AppContext.BaseDirectory, "Config");
    }

    public void Load()
    {
        Settings = LoadOrDefault<PetSettings>("settings.json");
        Behaviour = LoadOrDefault<BehaviourConfig>("behaviour.json");
        Animations = LoadOrDefault<AnimationSheetConfig>("animations.json");

        // These files are hand-edited, so treat them as untrusted input. The validator repairs
        // what it can and reports every repair; the one thing it refuses to continue past is a
        // missing animation clip, which would otherwise surface as a KeyNotFoundException from
        // inside the tick long after startup.
        try
        {
            foreach (var warning in ConfigValidator.Validate(Settings, Behaviour, Animations))
            {
                _logger.LogWarning("{ConfigWarning}", warning);
            }
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogError(ex, "Configuration is unusable: {Reason}", ex.Message);
            throw;
        }

        _logger.LogInformation(
            "Configuration loaded: {AnimationCount} animations, {BehaviourCount} behaviours",
            Animations.Animations.Count, Behaviour.Behaviours.Count);
    }

    private T LoadOrDefault<T>(string fileName) where T : new()
    {
        var path = Path.Combine(_configDirectory, fileName);
        try
        {
            if (!File.Exists(path))
            {
                _logger.LogWarning("Config file {File} not found, using defaults", path);
                return new T();
            }

            var json = File.ReadAllText(path);
            var result = JsonSerializer.Deserialize<T>(json, JsonOptions);
            if (result is null)
            {
                _logger.LogWarning("Config file {File} deserialized to null, using defaults", path);
                return new T();
            }

            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load config file {File}, using defaults", path);
            return new T();
        }
    }
}
