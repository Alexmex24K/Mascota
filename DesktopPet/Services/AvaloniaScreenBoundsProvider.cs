using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using DesktopPet.Core.Physics;
using Microsoft.Extensions.Logging;

namespace DesktopPet.Services;

/// <inheritdoc cref="IScreenBoundsProvider"/>
public sealed class AvaloniaScreenBoundsProvider : IScreenBoundsProvider
{
    private readonly ILogger<AvaloniaScreenBoundsProvider> _logger;
    private Window? _window;

    // Cache the resolved monitor's horizontal span and the monitor count so we avoid enumerating
    // OS monitors 30 times a second while the pet stays on the same screen, while still reacting
    // immediately when the pet crosses onto a neighbor or a monitor is plugged/unplugged.
    private int _cachedLeft;
    private int _cachedRight;
    private int _cachedScreenCount;
    private PhysicsBounds _cachedResult;
    private bool _hasCache;

    public AvaloniaScreenBoundsProvider(ILogger<AvaloniaScreenBoundsProvider> logger)
    {
        _logger = logger;
    }

    /// <summary>Wired up once by the composition root after the main window exists.</summary>
    public void Attach(Window window)
    {
        _window = window;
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
            petX >= _cachedLeft &&
            petX < _cachedRight)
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

        var resolved = MultiMonitorBounds.Resolve(petX, petY, areas);
        _cachedLeft = (int)resolved.Left;
        _cachedRight = (int)resolved.Right;
        _cachedScreenCount = all.Count;
        _cachedResult = resolved;
        _hasCache = true;
        return resolved;
    }
}
