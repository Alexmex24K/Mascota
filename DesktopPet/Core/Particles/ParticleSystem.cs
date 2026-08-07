using System;
using System.Collections.Generic;
using DesktopPet.Core.Configuration;

namespace DesktopPet.Core.Particles;

/// <inheritdoc cref="IParticleSystem"/>
public sealed class ParticleSystem : IParticleSystem
{
    private readonly List<Particle> _particles = new();
    private readonly IConfigurationService _config;
    private readonly Random _random;

    public IReadOnlyList<Particle> ActiveParticles => _particles;

    public ParticleSystem(IConfigurationService config, Random random)
    {
        _config = config;
        _random = random;
    }

    public void EmitSparkleBurst(double originX, double originY, int count)
    {
        var settings = _config.Settings.Particles;
        for (var i = 0; i < count && _particles.Count < settings.MaxParticles; i++)
        {
            var angle = _random.NextDouble() * Math.PI * 2;
            var speed = 20 + _random.NextDouble() * 40;
            _particles.Add(new Particle
            {
                X = originX,
                Y = originY,
                VelocityX = Math.Cos(angle) * speed,
                VelocityY = Math.Sin(angle) * speed - 30,
                MaxLife = settings.SparkleLifetimeSeconds,
                Size = 3 + _random.NextDouble() * 3,
                Kind = ParticleKind.Sparkle,
            });
        }
    }

    public void EmitGlow(double originX, double originY)
    {
        var settings = _config.Settings.Particles;
        if (_particles.Count >= settings.MaxParticles)
        {
            return;
        }

        _particles.Add(new Particle
        {
            X = originX,
            Y = originY,
            VelocityX = 0,
            VelocityY = -8,
            MaxLife = settings.SparkleLifetimeSeconds * 2.5,
            Size = 10 + _random.NextDouble() * 6,
            Kind = ParticleKind.Glow,
        });
    }

    public void Update(double deltaSeconds)
    {
        for (var i = _particles.Count - 1; i >= 0; i--)
        {
            var particle = _particles[i];
            particle.Age += deltaSeconds;
            particle.X += particle.VelocityX * deltaSeconds;
            particle.Y += particle.VelocityY * deltaSeconds;

            if (!particle.IsAlive)
            {
                _particles.RemoveAt(i);
                continue;
            }

            _particles[i] = particle;
        }
    }
}
