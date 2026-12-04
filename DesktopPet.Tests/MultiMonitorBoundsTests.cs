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

    [Fact]
    public void Resolve_LockedScreenIndex_ForcesHardWallsOnBothSides()
    {
        var screens = new[]
        {
            new ScreenArea(0, 0, 1920, 1080, 0, 0, 1920, 1040),
            new ScreenArea(1920, 0, 3840, 1080, 1920, 0, 3840, 1000),
        };

        var lockedRight = MultiMonitorBounds.Resolve(500, 1040, screens, lockedScreenIndex: 1);

        Assert.Equal(1920, lockedRight.Left);
        Assert.Equal(3840, lockedRight.Right);
        Assert.Equal(1000, lockedRight.GroundY);
        Assert.True(lockedRight.HasLeftWall);
        Assert.True(lockedRight.HasRightWall);
    }

    [Fact]
    public void DisplayPrefsStore_SavesAndReloadsAssignedScreenIndex()
    {
        var tempFile = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"desktoppet-display-{System.Guid.NewGuid():N}.json");
        try
        {
            var store = new DesktopPet.Services.DisplayPrefsStore(
                NullLogger<DesktopPet.Services.DisplayPrefsStore>.Instance, tempFile);
            Assert.Null(store.AssignedScreenIndex);

            store.Save(1);
            var reloaded = new DesktopPet.Services.DisplayPrefsStore(
                NullLogger<DesktopPet.Services.DisplayPrefsStore>.Instance, tempFile);
            Assert.Equal(1, reloaded.AssignedScreenIndex);

            reloaded.Save(null);
            var reloadedAll = new DesktopPet.Services.DisplayPrefsStore(
                NullLogger<DesktopPet.Services.DisplayPrefsStore>.Instance, tempFile);
            Assert.Null(reloadedAll.AssignedScreenIndex);
        }
        finally
        {
            if (System.IO.File.Exists(tempFile))
            {
                System.IO.File.Delete(tempFile);
            }
        }
    }

    [Fact]
    public void BehaviourEngine_WalkingIntoOpenSeam_LaunchesParabolicJump()
    {
        var config = new StubConfig(new PetSettings { RunSpeed = 130, JumpVelocity = 650, InactivitySleepSeconds = 300 });
        var body = new PhysicsBody
        {
            X = 1905,
            Y = 1040,
            VelocityX = 60,
            DesiredVelocityX = 60,
            FacingDirection = 1,
            IsGrounded = true,
        };
        var physics = new PhysicsSimulator(config, NullLogger<PhysicsSimulator>.Instance);
        var animation = new StubAnimation();
        var particles = new DesktopPet.Core.Particles.ParticleSystem(config, new System.Random(1));
        var context = new DesktopPet.Core.StateMachine.PetContext
        {
            Body = body,
            Physics = physics,
            Animation = animation,
            Particles = particles,
            Settings = config.Settings,
            Random = new System.Random(1),
            Bounds = new PhysicsBounds(0, 1920, 1040, HasLeftWall: true, HasRightWall: false),
            Cursor = new DesktopPet.Core.StateMachine.CursorSnapshot(500, 500, 1000, false, false),
        };
        var sm = new DesktopPet.Core.StateMachine.PetStateMachine(
            new DesktopPet.Core.StateMachine.IPetState[]
            {
                new DesktopPet.Core.StateMachine.States.IdleState(),
                new DesktopPet.Core.StateMachine.States.WalkingState(),
                new DesktopPet.Core.StateMachine.States.JumpingState(),
            },
            context,
            NullLogger<DesktopPet.Core.StateMachine.PetStateMachine>.Instance);
        sm.ForceTransition(DesktopPet.Core.StateMachine.PetStateId.Walking, new DesktopPet.Core.StateMachine.StateParameters { Duration = 5, Direction = 1 });
        body.VelocityX = 60;

        var engine = new DesktopPet.Core.Behaviour.BehaviourEngine(
            sm, config, new System.Random(1), NullLogger<DesktopPet.Core.Behaviour.BehaviourEngine>.Instance);

        engine.Update(0.033);

        Assert.Equal(DesktopPet.Core.StateMachine.PetStateId.Jumping, sm.CurrentStateId);
        Assert.False(body.IsGrounded);
        Assert.True(body.VelocityY < 0);
        Assert.Equal(1, body.FacingDirection);
    }

    [Fact]
    public void BehaviourEngine_FleeingAcrossOpenSeam_ExitsJumpingAndStopsSprintingOnLanding()
    {
        var config = new StubConfig(new PetSettings { RunSpeed = 130, WalkSpeed = 60, JumpVelocity = 650, Gravity = 1800, InactivitySleepSeconds = 300 });
        config.Behaviour.Behaviours.Add(new BehaviourOption { Name = "Idle", Weight = 100, MinDurationSeconds = 3, MaxDurationSeconds = 5 });

        var body = new PhysicsBody
        {
            X = 1905,
            Y = 1040,
            VelocityX = 60,
            DesiredVelocityX = 60,
            FacingDirection = 1,
            IsGrounded = true,
        };
        var physics = new PhysicsSimulator(config, NullLogger<PhysicsSimulator>.Instance);
        var animation = new StubAnimation();
        var particles = new DesktopPet.Core.Particles.ParticleSystem(config, new System.Random(1));
        var context = new DesktopPet.Core.StateMachine.PetContext
        {
            Body = body,
            Physics = physics,
            Animation = animation,
            Particles = particles,
            Settings = config.Settings,
            Random = new System.Random(1),
            Bounds = new PhysicsBounds(0, 1920, 1040, HasLeftWall: true, HasRightWall: false),
            // Cursor chasing from the left inside fleeDistance -> sets _reactingToProximity = true
            Cursor = new DesktopPet.Core.StateMachine.CursorSnapshot(1850, 1020, 58, IsWithinFleeRange: true, IsWithinHideRange: false),
        };
        var sm = new DesktopPet.Core.StateMachine.PetStateMachine(
            new DesktopPet.Core.StateMachine.IPetState[]
            {
                new DesktopPet.Core.StateMachine.States.IdleState(),
                new DesktopPet.Core.StateMachine.States.WalkingState(),
                new DesktopPet.Core.StateMachine.States.JumpingState(),
            },
            context,
            NullLogger<DesktopPet.Core.StateMachine.PetStateMachine>.Instance);
        var engine = new DesktopPet.Core.Behaviour.BehaviourEngine(
            sm, config, new System.Random(1), NullLogger<DesktopPet.Core.Behaviour.BehaviourEngine>.Instance);

        // Tick 1: enters fleeing walk while _reactingToProximity becomes true
        engine.Update(0.033);
        body.VelocityX = 60;

        // Tick 2: hits open right seam while fleeing -> launches parabolic jump
        engine.Update(0.033);
        Assert.Equal(DesktopPet.Core.StateMachine.PetStateId.Jumping, sm.CurrentStateId);

        // Simulate landing on the destination screen with the cursor left far behind
        context.Bounds = new PhysicsBounds(1920, 3840, 1040, HasLeftWall: false, HasRightWall: true);
        context.Cursor = new DesktopPet.Core.StateMachine.CursorSnapshot(100, 100, 2000, IsWithinFleeRange: false, IsWithinHideRange: false);
        body.X = 2020;
        body.Y = 1040;
        body.IsGrounded = true;

        // Advance past JumpingState.MinAirborneSeconds (0.1s) so StateMachine fires StateFinished(Jumping)
        sm.Update(0.2);

        Assert.Equal(DesktopPet.Core.StateMachine.PetStateId.Idle, sm.CurrentStateId);
        Assert.Equal(0, body.DesiredVelocityX);
    }

    private sealed class StubAnimation : DesktopPet.Core.Animation.IAnimationController
    {
        public string? CurrentClipName => "Walk";
        public Avalonia.Rect CurrentFrameRect => new(0, 0, 32, 32);
        public double CurrentBottomPadding => 0;
        public double CurrentRenderScale => 1;
        public bool IsPlaying => true;
        public double CurrentProgress => 0;
        public event System.Action<string>? AnimationCompleted { add { } remove { } }
        public void Play(string clipName, bool forceRestart = false) { }
        public void PlayAuthoritative(string clipName) { }
        public void PlayAuthoritativeAtEnd(string clipName) { }
        public void PlayAuthoritativeAt(string clipName, double progress) { }
        public void Update(double deltaSeconds) { }
    }
}
