using System;
using System.Collections.Generic;
using DesktopPet.Core.Configuration;
using Xunit;

namespace DesktopPet.Tests;

public sealed class ConfigValidatorTests
{
    private static AnimationSheetConfig ValidAnimations() => new()
    {
        Animations = new Dictionary<string, AnimationClipConfig>
        {
            ["Idle"] = new(),
            ["IdleAlt"] = new(),
            ["Walk"] = new(),
            ["Emerge"] = new(),
            ["Sleep"] = new(),
            ["SleepLoop"] = new(),
            ["Submerge"] = new(),
            ["HidePeek"] = new(),
        },
    };

    private static BehaviourConfig ValidBehaviours() => new()
    {
        Behaviours =
        [
            new BehaviourOption { Name = "Idle", Weight = 30, CooldownSeconds = 0, MinDurationSeconds = 3, MaxDurationSeconds = 8 },
            new BehaviourOption { Name = "Walk", Weight = 30, CooldownSeconds = 2, MinDurationSeconds = 2, MaxDurationSeconds = 6 },
        ],
    };

    [Fact]
    public void Validate_ValidConfig_ReturnsNoWarnings()
    {
        var warnings = ConfigValidator.Validate(new PetSettings(), ValidBehaviours(), ValidAnimations());
        Assert.Empty(warnings);
    }

    [Fact]
    public void Validate_UnknownBehaviour_DropsEntryAndWarns()
    {
        var behaviour = ValidBehaviours();
        behaviour.Behaviours.Add(new BehaviourOption { Name = "Dance", Weight = 50, MinDurationSeconds = 2, MaxDurationSeconds = 4 });

        var warnings = ConfigValidator.Validate(new PetSettings(), behaviour, ValidAnimations());

        Assert.Single(warnings);
        Assert.Contains("Dance", warnings[0]);
        Assert.DoesNotContain(behaviour.Behaviours, b => b.Name == "Dance");
    }

    [Fact]
    public void Validate_AllUnknownOrZeroWeights_FallsBackToDefaultTable()
    {
        var behaviour = new BehaviourConfig
        {
            Behaviours =
            [
                new BehaviourOption { Name = "Idle", Weight = 0, MinDurationSeconds = 2, MaxDurationSeconds = 4 },
            ],
        };

        var warnings = ConfigValidator.Validate(new PetSettings(), behaviour, ValidAnimations());

        Assert.NotEmpty(warnings);
        Assert.Equal(3, behaviour.Behaviours.Count);
        Assert.Contains(behaviour.Behaviours, b => b.Name == "Idle");
        Assert.Contains(behaviour.Behaviours, b => b.Name == "IdleAlt");
        Assert.Contains(behaviour.Behaviours, b => b.Name == "Walk");
    }

    [Fact]
    public void Validate_SwappedDurationsAndNegativeCooldown_RepairsInPlace()
    {
        var behaviour = new BehaviourConfig
        {
            Behaviours =
            [
                new BehaviourOption { Name = "Idle", Weight = 10, CooldownSeconds = -5, MinDurationSeconds = 10, MaxDurationSeconds = 2 },
            ],
        };

        var warnings = ConfigValidator.Validate(new PetSettings(), behaviour, ValidAnimations());

        Assert.Equal(2, warnings.Count);
        Assert.Equal(2, behaviour.Behaviours[0].MinDurationSeconds);
        Assert.Equal(10, behaviour.Behaviours[0].MaxDurationSeconds);
        Assert.Equal(0, behaviour.Behaviours[0].CooldownSeconds);
    }

    [Fact]
    public void Validate_OutOfRangeSettings_ClampsWithWarnings()
    {
        var settings = new PetSettings
        {
            TargetFrameRate = 500,
            WindowSize = 10,
            SpriteScale = 0,
            FleeDistance = -20,
            InactivitySleepSeconds = 1,
            WalkSpeed = -5,
            Acceleration = -1,
            Deceleration = -1,
        };

        var warnings = ConfigValidator.Validate(settings, ValidBehaviours(), ValidAnimations());

        Assert.Equal(8, warnings.Count);
        Assert.Equal(120, settings.TargetFrameRate);
        Assert.Equal(64, settings.WindowSize);
        Assert.Equal(0.5, settings.SpriteScale);
        Assert.Equal(1.0, settings.FleeDistance);
        Assert.Equal(5.0, settings.InactivitySleepSeconds);
        Assert.Equal(0.0, settings.WalkSpeed);
        Assert.Equal(0.0, settings.Acceleration);
        Assert.Equal(0.0, settings.Deceleration);
    }

    [Fact]
    public void Validate_MissingRequiredClip_ThrowsWithMissingNames()
    {
        var animations = ValidAnimations();
        animations.Animations.Remove("HidePeek");
        animations.Animations.Remove("Submerge");

        var ex = Assert.Throws<InvalidOperationException>(() =>
            ConfigValidator.Validate(new PetSettings(), ValidBehaviours(), animations));

        Assert.Contains("HidePeek", ex.Message);
        Assert.Contains("Submerge", ex.Message);
    }
}
