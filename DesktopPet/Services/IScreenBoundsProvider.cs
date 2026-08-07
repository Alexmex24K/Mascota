using DesktopPet.Core.Physics;

namespace DesktopPet.Services;

/// <summary>
/// Resolves the walkable bounds (side walls + ground line) for whichever
/// monitor currently contains the pet, giving multi-monitor support without
/// the engine needing to know about Avalonia's windowing types.
/// </summary>
public interface IScreenBoundsProvider
{
    PhysicsBounds GetBounds(double petX, double petY);
}
