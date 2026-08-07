namespace DesktopPet.Core.Physics;

/// <summary>The walkable area for a physics step: side walls and the ground line.</summary>
public readonly record struct PhysicsBounds(double Left, double Right, double GroundY);
