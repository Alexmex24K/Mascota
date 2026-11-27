namespace DesktopPet.Core.Particles;

public enum ParticleKind
{
    Sparkle,
    Glow,
    Bubble,
    Splash,
}

/// <summary>A single lightweight visual particle in local (window) space.</summary>
public struct Particle
{
    public double X;
    public double Y;
    public double VelocityX;
    public double VelocityY;
    public double Age;
    public double MaxLife;
    public double Size;
    public ParticleKind Kind;

    public readonly double LifeRatio => MaxLife <= 0 ? 1 : Age / MaxLife;
    public readonly bool IsAlive => Age < MaxLife;
}
