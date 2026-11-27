using System;
using DesktopPet.Core.Configuration;
using DesktopPet.Core.Particles;
using Xunit;

namespace DesktopPet.Tests;

public sealed class ParticleSystemTests
{
    private sealed class StubConfig(PetSettings settings) : IConfigurationService
    {
        public PetSettings Settings { get; } = settings;
        public BehaviourConfig Behaviour { get; } = new();
        public AnimationSheetConfig Animations { get; } = new();
        public void Load() { }
    }

    [Fact]
    public void EmitBubble_CreatesRisingBubbleAndExpiresAfterLifetime()
    {
        var settings = new PetSettings { Particles = new ParticleSettings { SparkleLifetimeSeconds = 1.0, MaxParticles = 10 } };
        var system = new ParticleSystem(new StubConfig(settings), new Random(7));

        system.EmitBubble(0, 10);

        Assert.Single(system.ActiveParticles);
        var initial = system.ActiveParticles[0];
        Assert.Equal(ParticleKind.Bubble, initial.Kind);
        Assert.True(initial.VelocityY < 0);

        system.Update(0.5);
        Assert.Single(system.ActiveParticles);
        Assert.True(system.ActiveParticles[0].Y < initial.Y);

        system.Update(2.0);
        Assert.Empty(system.ActiveParticles);
    }

    [Fact]
    public void EmitSplashBurst_RespectsMaxParticlesAndAppliesGravity()
    {
        var settings = new PetSettings { Particles = new ParticleSettings { SparkleLifetimeSeconds = 1.0, MaxParticles = 4 } };
        var system = new ParticleSystem(new StubConfig(settings), new Random(11));

        system.EmitSplashBurst(0, 0, 10);

        Assert.Equal(4, system.ActiveParticles.Count);
        var initialVy = system.ActiveParticles[0].VelocityY;
        Assert.True(initialVy < 0);

        system.Update(0.1);
        Assert.True(system.ActiveParticles[0].VelocityY > initialVy);
    }
}
