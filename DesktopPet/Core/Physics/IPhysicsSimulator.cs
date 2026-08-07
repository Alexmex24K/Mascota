namespace DesktopPet.Core.Physics;

/// <summary>
/// Lightweight kinematic physics: gravity, jump arcs, acceleration-based
/// walking, ground collision with soft landing, and screen-edge bounce.
/// </summary>
public interface IPhysicsSimulator
{
    /// <summary>Instantly launches the body upward at the configured jump velocity.</summary>
    void Jump(PhysicsBody body);

    void Step(PhysicsBody body, PhysicsBounds bounds, double deltaSeconds);
}
