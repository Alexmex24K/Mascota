using System;
using DesktopPet.Core.Animation;
using DesktopPet.Core.Configuration;
using DesktopPet.Core.Particles;
using DesktopPet.Core.Physics;

namespace DesktopPet.Core.StateMachine;

/// <summary>
/// Shared, mutable world the states read from and act on: physics body,
/// animation controller, particle system, settings and the latest cursor
/// snapshot. One instance lives for the lifetime of the pet.
/// </summary>
public sealed class PetContext
{
    public required PhysicsBody Body { get; init; }
    public required IPhysicsSimulator Physics { get; init; }
    public required IAnimationController Animation { get; init; }
    public required IParticleSystem Particles { get; init; }
    public required PetSettings Settings { get; init; }
    public required Random Random { get; init; }

    public PhysicsBounds Bounds { get; set; }
    public CursorSnapshot Cursor { get; set; }

    /// <summary>How long the real mouse cursor has sat still, in seconds. Drives the sleep-on-inactivity trigger.</summary>
    public double CursorIdleSeconds { get; set; }

    /// <summary>Seconds spent in the currently active state. Maintained by <see cref="PetStateMachine"/>.</summary>
    public double StateElapsedSeconds { get; internal set; }

    /// <summary>True when music is playing and MusicVibe is enabled, switching Idle to the headphones animation.</summary>
    public bool IsMusicVibing { get; set; }
}
