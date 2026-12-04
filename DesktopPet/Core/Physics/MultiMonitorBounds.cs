using System;
using System.Collections.Generic;

namespace DesktopPet.Core.Physics;

/// <summary>Screen geometry stripped of Avalonia types so multi-monitor layout math lives in Core and can be unit-tested.</summary>
public readonly record struct ScreenArea(
    int BoundsLeft,
    int BoundsTop,
    int BoundsRight,
    int BoundsBottom,
    int WorkLeft,
    int WorkTop,
    int WorkRight,
    int WorkBottom);

/// <summary>
/// Resolves which monitor owns a given pet position and whether its left/right edges are outer
/// desktop boundaries (hard walls) or seams leading to an adjacent monitor (open passages).
/// </summary>
public static class MultiMonitorBounds
{
    /// <summary>Pixel tolerance when checking whether two monitors share a vertical seam.</summary>
    private const int SeamTolerancePixels = 4;

    public static PhysicsBounds Resolve(
        double petX,
        double petY,
        IReadOnlyList<ScreenArea> screens,
        int? lockedScreenIndex = null)
    {
        if (screens.Count == 0)
        {
            return new PhysicsBounds(0, 1920, 1080);
        }

        // Single-screen mode: confine the pet to the chosen monitor with hard walls on both sides.
        if (lockedScreenIndex is { } idx && idx >= 0 && idx < screens.Count)
        {
            var chosen = screens[idx];
            return new PhysicsBounds(
                chosen.WorkLeft,
                chosen.WorkRight,
                chosen.WorkBottom,
                HasLeftWall: true,
                HasRightWall: true);
        }

        var current = FindContainingScreen(petX, petY, screens);
        var hasLeftNeighbor = false;
        var hasRightNeighbor = false;

        foreach (var other in screens)
        {
            if (other == current)
            {
                continue;
            }

            var overlapsVertically = other.WorkBottom > current.WorkTop && other.WorkTop < current.WorkBottom;
            if (!overlapsVertically)
            {
                continue;
            }

            if (Math.Abs(other.BoundsRight - current.BoundsLeft) <= SeamTolerancePixels ||
                Math.Abs(other.WorkRight - current.WorkLeft) <= SeamTolerancePixels)
            {
                hasLeftNeighbor = true;
            }

            if (Math.Abs(other.BoundsLeft - current.BoundsRight) <= SeamTolerancePixels ||
                Math.Abs(other.WorkLeft - current.WorkRight) <= SeamTolerancePixels)
            {
                hasRightNeighbor = true;
            }
        }

        return new PhysicsBounds(
            current.WorkLeft,
            current.WorkRight,
            current.WorkBottom,
            HasLeftWall: !hasLeftNeighbor,
            HasRightWall: !hasRightNeighbor);
    }

    private static ScreenArea FindContainingScreen(double petX, double petY, IReadOnlyList<ScreenArea> screens)
    {
        // 1. Exact hit inside full monitor bounds (working area excludes taskbar, which the pet's
        // feet sit right on top of).
        foreach (var screen in screens)
        {
            if (petX >= screen.BoundsLeft && petX < screen.BoundsRight &&
                petY >= screen.BoundsTop && petY <= screen.BoundsBottom)
            {
                return screen;
            }
        }

        // 2. Horizontal column match — happens on the exact tick the pet crosses from a taller
        // monitor onto a shorter neighbor whose bottom edge is higher than the old ground line.
        ScreenArea? bestHorizontal = null;
        var bestVerticalDistance = double.MaxValue;
        foreach (var screen in screens)
        {
            if (petX >= screen.BoundsLeft && petX < screen.BoundsRight)
            {
                var dist = DistanceToRange(petY, screen.BoundsTop, screen.BoundsBottom);
                if (dist < bestVerticalDistance)
                {
                    bestVerticalDistance = dist;
                    bestHorizontal = screen;
                }
            }
        }

        if (bestHorizontal is { } matched)
        {
            return matched;
        }

        // 3. Fallback: nearest monitor horizontally.
        var nearest = screens[0];
        var nearestDist = DistanceToRange(petX, nearest.BoundsLeft, nearest.BoundsRight);
        for (var i = 1; i < screens.Count; i++)
        {
            var dist = DistanceToRange(petX, screens[i].BoundsLeft, screens[i].BoundsRight);
            if (dist < nearestDist)
            {
                nearestDist = dist;
                nearest = screens[i];
            }
        }

        return nearest;
    }

    private static double DistanceToRange(double value, double min, double max)
    {
        if (value < min) return min - value;
        if (value > max) return value - max;
        return 0;
    }
}
