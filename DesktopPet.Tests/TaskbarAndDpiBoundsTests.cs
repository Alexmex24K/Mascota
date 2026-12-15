using System;
using System.Collections.Generic;
using DesktopPet.Core.Physics;
using DesktopPet.Core.Rendering;
using DesktopPet.Services;
using Xunit;

namespace DesktopPet.Tests;

public sealed class TaskbarAndDpiBoundsTests
{
    [Fact]
    public void ApplyTaskbarClamp_RaisesStaleWorkBottomAboveVisibleBottomTaskbar()
    {
        // Simulates Windows boot / Explorer lag where WorkingArea momentarily equals full monitor (0..900)
        // even though the 40px taskbar occupies 860..900.
        var staleMonitor = new ScreenArea(0, 0, 1600, 900, 0, 0, 1600, 900);
        var taskbars = new[] { new TaskbarRect(0, 860, 1600, 900) };

        var fixedArea = Win32MonitorBoundsReader.ApplyTaskbarClamp(staleMonitor, taskbars, isAutoHide: false);

        Assert.Equal(860, fixedArea.WorkBottom);
    }

    [Fact]
    public void ApplyTaskbarClamp_DoesNotClampWhenTaskbarIsAutoHide()
    {
        var monitor = new ScreenArea(0, 0, 1600, 900, 0, 0, 1600, 900);
        var taskbars = new[] { new TaskbarRect(0, 860, 1600, 900) };

        var result = Win32MonitorBoundsReader.ApplyTaskbarClamp(monitor, taskbars, isAutoHide: true);

        Assert.Equal(900, result.WorkBottom);
    }

    [Fact]
    public void ApplyTaskbarClamp_IgnoresTaskbarOnNeighborMonitor()
    {
        var monitor1 = new ScreenArea(0, 0, 1600, 900, 0, 0, 1600, 860);
        // Monitor 2 is higher vertically (bottom at 754, taskbar at 714..754) — must NOT affect monitor 1!
        var monitor2Taskbar = new[] { new TaskbarRect(1600, 714, 2624, 754) };

        var result = Win32MonitorBoundsReader.ApplyTaskbarClamp(monitor1, monitor2Taskbar, isAutoHide: false);

        Assert.Equal(860, result.WorkBottom);
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(2.0)]
    public void ComputePetWindowPosition_KeepsFeetPinnedExactlyToGroundYAcrossAllDpiScales(double renderScaling)
    {
        const double groundY = 860.0;
        const double bodyX = 800.0;
        const double logicalSize = 130.0;

        var (winX, winY) = Win32MonitorBoundsReader.ComputePetWindowPosition(
            bodyX,
            bodyY: groundY,
            groundY: groundY,
            logicalWidth: logicalSize,
            logicalHeight: logicalSize,
            groundAnchorRatio: RenderConstants.GroundAnchorRatio,
            renderScaling: renderScaling);

        // Verify the physical screen Y where PetCanvas draws feet equals GroundY within 1px rounding.
        var physicalFeetY = winY + (logicalSize * RenderConstants.GroundAnchorRatio * renderScaling);
        Assert.InRange(Math.Abs(physicalFeetY - groundY), 0, 1.0);

        // Verify center X aligns with bodyX.
        var physicalCenterX = winX + (logicalSize * renderScaling / 2.0);
        Assert.InRange(Math.Abs(physicalCenterX - bodyX), 0, 1.0);

        // Verify hit-test cursor conversion maps body feet back to exact local DIP ground anchor.
        var (localX, localY) = Win32MonitorBoundsReader.ScreenToLocalDip(bodyX, groundY, winX, winY, renderScaling);
        Assert.InRange(Math.Abs(localX - logicalSize / 2.0), 0, 1.0);
        Assert.InRange(Math.Abs(localY - logicalSize * RenderConstants.GroundAnchorRatio), 0, 1.0);
    }

    [Fact]
    public void RealWin32MonitorBoundsReader_ReportsPrimaryWorkingAreaAboveTaskbar()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var monitors = Win32MonitorBoundsReader.ReadMonitors();
        Assert.NotEmpty(monitors);

        var primary = monitors[0];
        Assert.True(primary.IsPrimary);
        Assert.True(primary.Area.BoundsRight > primary.Area.BoundsLeft);
        Assert.True(primary.Area.BoundsBottom > primary.Area.BoundsTop);
        Assert.True(primary.Area.WorkBottom <= primary.Area.BoundsBottom);
    }
}
