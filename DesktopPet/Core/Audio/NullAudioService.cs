using Microsoft.Extensions.Logging;

namespace DesktopPet.Core.Audio;

/// <summary>No-op audio backend used until real sound assets are added.</summary>
public sealed class NullAudioService : IAudioService
{
    private readonly ILogger<NullAudioService> _logger;

    public NullAudioService(ILogger<NullAudioService> logger)
    {
        _logger = logger;
    }

    public void PlaySound(string soundKey)
    {
        _logger.LogDebug("Audio requested for '{SoundKey}' (no audio backend configured)", soundKey);
    }
}
