namespace DesktopPet.Core.Physics;

/// <summary>
/// The walkable area for a physics step: side walls and the ground line.
/// <paramref name="HasLeftWall"/> and <paramref name="HasRightWall"/> are false on edges that
/// border another monitor, so the pet can walk or flee straight across monitor seams instead of
/// bouncing off an invisible wall in the middle of the desktop.
/// </summary>
public readonly record struct PhysicsBounds(
    double Left,
    double Right,
    double GroundY,
    bool HasLeftWall = true,
    bool HasRightWall = true);
