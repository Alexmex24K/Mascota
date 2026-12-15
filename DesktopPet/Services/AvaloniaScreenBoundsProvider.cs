using System;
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

    // Cache the resolved monitor's horizontal span with a short TTL (1s) so we avoid enumerating
    // OS monitors 30 times a second while still reacting immediately when the pet crosses onto a
    // neighbor, the user changes monitors in settings, Explorer restarts, or the taskbar registers
    // after Windows boot.
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(1.0);
    private int _cachedLeft;
    private int _cachedRight;
    private int _cachedScreenCount;
    private DateTime _cacheUpdatedUtc;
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
        var win32 = Win32MonitorBoundsReader.ReadMonitors();
        if (win32.Count > 0)
        {
            var list = new List<DisplayScreenInfo>(win32.Count);
            for (var i = 0; i < win32.Count; i++)
            {
                var m = win32[i];
                var a = m.Area;
                var w = a.BoundsRight - a.BoundsLeft;
                var h = a.BoundsBottom - a.BoundsTop;
                var tag = m.IsPrimary ? "Principal · " : string.Empty;
                var label = $"Pantalla {i + 1} ({tag}{w}x{h})";
                list.Add(new DisplayScreenInfo(
                    i,
                    label,
                    m.IsPrimary,
                    new PhysicsBounds(a.WorkLeft, a.WorkRight, a.WorkBottom)));
            }

            return list;
        }

        if (_window is null)
        {
            return new[]
            {
                new DisplayScreenInfo(0, "Pantalla 1 (Principal · 1920x1080)", true, new PhysicsBounds(0, 1920, 1080)),
            };
        }

        var all = _window.Screens.All;
        var fallback = new List<DisplayScreenInfo>(all.Count);
        for (var i = 0; i < all.Count; i++)
        {
            var s = all[i];
            var w = s.WorkingArea;
            var b = s.Bounds;
            var tag = s.IsPrimary ? "Principal · " : string.Empty;
            var label = $"Pantalla {i + 1} ({tag}{b.Width}x{b.Height})";
            fallback.Add(new DisplayScreenInfo(
                i,
                label,
                s.IsPrimary,
                new PhysicsBounds(w.X, w.X + w.Width, w.Y + w.Height)));
        }

        return fallback;
    }

    public PhysicsBounds GetBounds(double petX, double petY)
    {
        var now = DateTime.UtcNow;
        if (_hasCache &&
            now - _cacheUpdatedUtc < CacheTtl &&
            (_assignedScreenIndex is not null || (petX >= _cachedLeft && petX < _cachedRight)))
        {
            return _cachedResult;
        }

        var areas = ReadLiveScreenAreas();
        if (areas.Count == 0)
        {
            _logger.LogWarning("No screens reported for point {X},{Y}; falling back to default bounds", petX, petY);
            return _hasCache ? _cachedResult : new PhysicsBounds(0, 1920, 1080);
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
        _cachedScreenCount = areas.Count;
        _cacheUpdatedUtc = now;
        _cachedResult = resolved;
        _hasCache = true;
        return resolved;
    }

    private List<ScreenArea> ReadLiveScreenAreas()
    {
        var win32 = Win32MonitorBoundsReader.ReadMonitors();
        if (win32.Count > 0)
        {
            var list = new List<ScreenArea>(win32.Count);
            foreach (var m in win32)
            {
                list.Add(m.Area);
            }

            return list;
        }

        var fallback = new List<ScreenArea>();
        if (_window is null)
        {
            return fallback;
        }

        foreach (var screen in _window.Screens.All)
        {
            var b = screen.Bounds;
            var w = screen.WorkingArea;
            fallback.Add(new ScreenArea(
                b.X, b.Y, b.X + b.Width, b.Y + b.Height,
                w.X, w.Y, w.X + w.Width, w.Y + w.Height));
        }

        return fallback;
    }
}
