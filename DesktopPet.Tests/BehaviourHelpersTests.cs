using System;
using DesktopPet.Core.Behaviour;
using DesktopPet.Core.Configuration;
using DesktopPet.Helpers;
using Xunit;

namespace DesktopPet.Tests;

public sealed class BehaviourHelpersTests
{
    [Fact]
    public void CooldownTracker_StartsNotReadyAndBecomesReadyAfterTick()
    {
        var tracker = new CooldownTracker();
        Assert.True(tracker.IsReady("Walk"));

        tracker.Start("Walk", 2.0);
        Assert.False(tracker.IsReady("Walk"));

        tracker.Tick(1.5);
        Assert.False(tracker.IsReady("Walk"));

        tracker.Tick(0.6);
        Assert.True(tracker.IsReady("Walk"));
    }

    [Fact]
    public void WeightedRandomPicker_ZeroTotalWeight_ReturnsNull()
    {
        var options = new[]
        {
            new BehaviourOption { Name = "Idle", Weight = 0 },
            new BehaviourOption { Name = "Walk", Weight = -5 },
        };

        Assert.Null(WeightedRandomPicker.Pick(options, new Random(42)));
    }

    [Fact]
    public void WeightedRandomPicker_SinglePositiveWeight_AlwaysReturnsThatOption()
    {
        var options = new[]
        {
            new BehaviourOption { Name = "Idle", Weight = 0 },
            new BehaviourOption { Name = "Walk", Weight = 10 },
        };

        var picked = WeightedRandomPicker.Pick(options, new Random(123));

        Assert.NotNull(picked);
        Assert.Equal("Walk", picked!.Name);
    }
}
