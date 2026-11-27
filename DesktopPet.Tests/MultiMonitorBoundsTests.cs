using DesktopPet.Core.Configuration;
using DesktopPet.Core.Physics;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopPet.Tests;

public sealed class MultiMonitorBoundsTests
{
    private sealed class StubConfig(PetSettings settings) : IConfigurationService
    {
        public PetSettings Settings { get; } = settings;
        public BehaviourConfig Behaviour { get; } = new();
        public AnimationSheetConfig Animations { get; } = new();
        public void Load() { }
    }

    [Fact]
    public void Resolve_SingleMonitor_HasBothWalls()
    {
        var screens = new[]
        {
            new ScreenArea(0, 0, 1920, 1080, 0, 0, 1920, 1040),
        };

        var bounds = MultiMonitorBounds.Resolve(500, 1040, screens);

        Assert.Equal(0, bounds.Left);
        Assert.Equal(1920, bounds.Right);
        Assert.Equal(1040, bounds.GroundY);
        Assert.True(bounds.HasLeftWall);
        Assert.True(bounds.HasRightWall);
    }

    [Fact]
    public void Resolve_TwoSideBySideMonitors_LeavesInnerSeamOpen()
    {
        var screens = new[]
        {
            new ScreenArea(0, 0, 1920, 1080, 0, 0, 1920, 1040),
            new ScreenArea(1920, 0, 3840, 1080, 1920, 0, 3840, 1000),
        };

        var leftBounds = MultiMonitorBounds.Resolve(1000, 1040, screens);
        Assert.True(leftBounds.HasLeftWall);
        Assert.False(leftBounds.HasRightWall);

        var rightBounds = MultiMonitorBounds.Resolve(1925, 1040, screens);
        Assert.Equal(1920, rightBounds.Left);
        Assert.Equal(3840, rightBounds.Right);
        Assert.Equal(1000, rightBounds.GroundY);
        Assert.False(rightBounds.HasLeftWall);
        Assert.True(rightBounds.HasRightWall);
    }

    [Fact]
    public void PhysicsStep_CrossingOpenRightSeam_DoesNotBounceBack()
    {
        var sim = new PhysicsSimulator(
            new StubConfig(new PetSettings { Acceleration = 10000, GroundOffset = 0 }),
            NullLogger<PhysicsSimulator>.Instance);

        var body = new PhysicsBody
        {
            X = 1915,
            Y = 1040,
            VelocityX = 100,
            DesiredVelocityX = 100,
            FacingDirection = 1,
            IsGrounded = true,
        };

        var openRight = new PhysicsBounds(0, 1920, 1040, HasLeftWall: true, HasRightWall: false);
        sim.Step(body, openRight, 0.1);

        Assert.Equal(1925, body.X, precision: 3);
        Assert.Equal(1, body.FacingDirection);
        Assert.True(body.VelocityX > 0);
    }
}
