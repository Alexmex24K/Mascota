namespace DesktopPet.Core.Audio;

/// <summary>
/// Extensibility seam for future sound effects (state transitions, clicks,
/// ambient audio). No sounds ship today — this keeps the rest of the
/// engine ready to call into audio without any later rework.
/// </summary>
public interface IAudioService
{
    void PlaySound(string soundKey);
}
