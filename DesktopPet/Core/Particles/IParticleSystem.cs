using System.Collections.Generic;

namespace DesktopPet.Core.Particles;

/// <summary>
/// A small, capped particle pool for magical flourishes — sparkle bursts on
/// excitement and a soft ambient glow during magic idle.
/// </summary>
public interface IParticleSystem
{
    IReadOnlyList<Particle> ActiveParticles { get; }

    void EmitSparkleBurst(double originX, double originY, int count);
    void EmitGlow(double originX, double originY);
    void EmitBubble(double originX, double originY);
    void EmitSplashBurst(double originX, double originY, int count);
    void Update(double deltaSeconds);
}
