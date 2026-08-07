using System.Linq;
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

    // Avalonia's Screens.ScreenFromPoint touches the OS monitor-enumeration API — cheap once,
    // wasteful to redo 60 times a second when the pet is on the same monitor virtually every
    // tick. Cache the last resolved monitor's own pixel rect and only re-resolve when the pet's
    // position actually falls outside it (a plain bounds check), which only happens on the rare
    // tick where it's genuinely crossing onto a different monitor.
    private PixelRect _cachedScreenBounds;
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

        var point = new PixelPoint((int)petX, (int)petY);

        if (_hasCache && _cachedScreenBounds.Contains(point))
        {
            return _cachedResult;
        }

        var screen = _window.Screens.ScreenFromPoint(point)
            ?? _window.Screens.Primary
            ?? _window.Screens.All.FirstOrDefault();

        if (screen is null)
        {
            _logger.LogWarning("No screen resolved for point {X},{Y}; falling back to default bounds", petX, petY);
            return _hasCache ? _cachedResult : new PhysicsBounds(0, 1920, 1080);
        }

        var area = screen.WorkingArea;
        _cachedScreenBounds = area;
        _cachedResult = new PhysicsBounds(area.X, area.X + area.Width, area.Y + area.Height);
        _hasCache = true;
        return _cachedResult;
    }
}
