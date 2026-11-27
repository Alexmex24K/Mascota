using DesktopPet.Core.Configuration;
using DesktopPet.Core.Physics;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopPet.Tests;

public sealed class PhysicsSimulatorTests
{
    private sealed class StubConfig(PetSettings settings) : IConfigurationService
    {
        public PetSettings Settings { get; } = settings;
        public BehaviourConfig Behaviour { get; } = new();
        public AnimationSheetConfig Animations { get; } = new();
        public void Load() { }
    }

    private static PhysicsSimulator CreateSimulator(PetSettings? settings = null) =>
        new(new StubConfig(settings ?? new PetSettings()), NullLogger<PhysicsSimulator>.Instance);

    [Fact]
    public void Jump_WhenGrounded_SetsNegativeVelocityAndUnsetsGrounded()
    {
        var settings = new PetSettings { JumpVelocity = 400 };
        var sim = CreateSimulator(settings);
        var body = new PhysicsBody { IsGrounded = true };

        sim.Jump(body);

        Assert.Equal(-400, body.VelocityY);
        Assert.False(body.IsGrounded);
    }

    [Fact]
    public void Jump_WhenAirborne_DoesNothing()
    {
        var sim = CreateSimulator(new PetSettings { JumpVelocity = 400 });
        var body = new PhysicsBody { IsGrounded = false, VelocityY = 50 };

        sim.Jump(body);

        Assert.Equal(50, body.VelocityY);
    }

    [Fact]
    public void Step_WhenWeightless_LeavesBodyUntouched()
    {
        var sim = CreateSimulator();
        var body = new PhysicsBody { X = 100, Y = 50, VelocityX = 200, VelocityY = 300, IsWeightless = true };
        var bounds = new PhysicsBounds(0, 1920, 1080);

        sim.Step(body, bounds, 0.5);

        Assert.Equal(100, body.X);
        Assert.Equal(50, body.Y);
        Assert.Equal(200, body.VelocityX);
        Assert.Equal(300, body.VelocityY);
    }

    [Fact]
    public void Step_HitsRightWall_ClampsAndFlipsFacingLeft()
    {
        var sim = CreateSimulator(new PetSettings { Acceleration = 10000, GroundOffset = 0 });
        var body = new PhysicsBody
        {
            X = 1915,
            Y = 1080,
            VelocityX = 100,
            DesiredVelocityX = 100,
            FacingDirection = 1,
            IsGrounded = true,
        };

        sim.Step(body, new PhysicsBounds(0, 1920, 1080), 0.1);

        Assert.Equal(1920, body.X);
        Assert.True(body.VelocityX < 0);
        Assert.True(body.DesiredVelocityX < 0);
        Assert.Equal(-1, body.FacingDirection);
    }

    [Fact]
    public void Step_FallingOntoGround_SnapsToGroundAndLands()
    {
        var sim = CreateSimulator(new PetSettings { Gravity = 1000, BounceRestitution = 0, GroundOffset = 0 });
        var body = new PhysicsBody { X = 500, Y = 1070, VelocityY = 200, IsGrounded = false };

        sim.Step(body, new PhysicsBounds(0, 1920, 1080), 0.1);

        Assert.Equal(1080, body.Y);
        Assert.Equal(0, body.VelocityY);
        Assert.True(body.IsGrounded);
    }
}
