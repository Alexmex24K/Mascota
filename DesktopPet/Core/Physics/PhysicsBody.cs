namespace DesktopPet.Core.Physics;

/// <summary>
/// Mutable kinematic state for the pet. Position is the character's feet
/// (baseline) point in virtual-desktop coordinates, where Y grows downward
/// as is conventional for screen space.
/// </summary>
public sealed class PhysicsBody
{
    public double X { get; set; }
    public double Y { get; set; }

    /// <summary>Horizontal velocity in pixels/second. Positive is rightward.</summary>
    public double VelocityX { get; set; }

    /// <summary>Vertical velocity in pixels/second. Positive is downward (falling).</summary>
    public double VelocityY { get; set; }

    /// <summary>Horizontal velocity the current behaviour/state wants; physics eases toward it.</summary>
    public double DesiredVelocityX { get; set; }

    public bool IsGrounded { get; set; } = true;

    /// <summary>1 for facing right, -1 for facing left. Drives which walk clip plays.</summary>
    public int FacingDirection { get; set; } = 1;
}
