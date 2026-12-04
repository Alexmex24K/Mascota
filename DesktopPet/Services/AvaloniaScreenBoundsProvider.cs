using System.Collections.Generic;
using Avalonia.Controls;
using DesktopPet.Core.Physics;
using Microsoft.Extensions.Logging;

namespace DesktopPet.Services;

/// <summary>Descriptor of a connected monitor exposed to the settings UI.</summary>
public sealed record DisplayScreenInfo(int Index, string Label, bool IsPrimary, PhysicsBounds Bounds);

/// <inheritdoc cref="IScreenBoundsProvider"/>
public sealed class AvaloniaScreenBoundsProvider : IScreenBoundsProvider
{
    private readonly ILogger<AvaloniaScreenBoundsProvider> _logger;
    private Window? _window;

    // Cache the resolved monitor's horizontal span and the monitor count so we avoid enumerating
    // OS monitors 30 times a second while the pet stays on the same screen, while still reacting
    // immediately when the pet crosses onto a neighbor, a monitor is plugged/unplugged, or the
    // user changes the assigned screen in settings.
    private int _cachedLeft;
    private int _cachedRight;
    private int _cachedScreenCount;
    private int? _assignedScreenIndex;
    private PhysicsBounds _cachedResult;
    private bool _hasCache;

    public AvaloniaScreenBoundsProvider(ILogger<AvaloniaScreenBoundsProvider> logger)
    {
        _logger = logger;
    }

    /// <summary><see langword="null"/> for all screens (free multi-monitor crossing), or a 0-based screen index.</summary>
    public int? AssignedScreenIndex
    {
        get => _assignedScreenIndex;
        set
        {
            if (_assignedScreenIndex == value)
            {
                return;
            }

            _assignedScreenIndex = value;
            _hasCache = false;
        }
    }

    /// <summary>Wired up once by the composition root after the main window exists.</summary>
    public void Attach(Window window)
    {
        _window = window;
        _hasCache = false;
    }

    /// <summary>Lists all currently connected screens for the settings dropdown.</summary>
    public IReadOnlyList<DisplayScreenInfo> GetAvailableScreens()
    {
        if (_window is null)
        {
            return new[]
            {
                new DisplayScreenInfo(0, "Pantalla 1 (Principal · 1920x1080)", true, new PhysicsBounds(0, 1920, 1080)),
            };
        }

        var all = _window.Screens.All;
        var list = new List<DisplayScreenInfo>(all.Count);
        for (var i = 0; i < all.Count; i++)
        {
            var s = all[i];
            var w = s.WorkingArea;
            var b = s.Bounds;
            var tag = s.IsPrimary ? "Principal · " : string.Empty;
            var label = $"Pantalla {i + 1} ({tag}{b.Width}x{b.Height})";
            list.Add(new DisplayScreenInfo(
                i,
                label,
                s.IsPrimary,
                new PhysicsBounds(w.X, w.X + w.Width, w.Y + w.Height)));
        }

        return list;
    }

    public PhysicsBounds GetBounds(double petX, double petY)
    {
        if (_window is null)
        {
            return new PhysicsBounds(0, 1920, 1080);
        }

        var all = _window.Screens.All;
        if (all.Count == 0)
        {
            _logger.LogWarning("No screens reported for point {X},{Y}; falling back to default bounds", petX, petY);
            return _hasCache ? _cachedResult : new PhysicsBounds(0, 1920, 1080);
        }

        if (_hasCache &&
            _cachedScreenCount == all.Count &&
            (_assignedScreenIndex is not null || (petX >= _cachedLeft && petX < _cachedRight)))
        {
            return _cachedResult;
        }

        var areas = new List<ScreenArea>(all.Count);
        foreach (var screen in all)
        {
            var b = screen.Bounds;
            var w = screen.WorkingArea;
            areas.Add(new ScreenArea(
                b.X, b.Y, b.X + b.Width, b.Y + b.Height,
                w.X, w.Y, w.X + w.Width, w.Y + w.Height));
        }

        // If the saved screen index was disconnected, fall back cleanly to the primary monitor.
        int? effectiveIndex = _assignedScreenIndex;
        if (effectiveIndex is { } idx && (idx < 0 || idx >= areas.Count))
        {
            effectiveIndex = null;
        }

        var resolved = MultiMonitorBounds.Resolve(petX, petY, areas, effectiveIndex);
        _cachedLeft = (int)resolved.Left;
        _cachedRight = (int)resolved.Right;
        _cachedScreenCount = all.Count;
        _cachedResult = resolved;
        _hasCache = true;
        return resolved;
    }
}
