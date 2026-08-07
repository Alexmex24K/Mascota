using System;
using DesktopPet.Core.Configuration;
using DesktopPet.Core.StateMachine;

namespace DesktopPet.Core.Animation;

/// <summary>A subtle per-frame breathing scale, sway rotation and levitation bob, computed on top of whichever discrete clip is playing so the pet is never perfectly static.</summary>
public readonly record struct LivingMotionSample(double ScaleY, double RotationDegrees, double OffsetY);

/// <summary>
/// Procedural "still alive" motion layered on top of the discrete sprite
/// animations. Cheap, continuous, and independent of the state machine's
/// clip switching — this is what keeps a held idle frame from reading as
/// a static image.
/// </summary>
public sealed class LivingMotionAnimator
{
    private readonly IConfigurationService _config;
    private double _clock;

    public LivingMotionAnimator(IConfigurationService config)
    {
        _config = config;
    }

    public LivingMotionSample Sample(double deltaSeconds, PetStateId currentState)
    {
        _clock += deltaSeconds;
        var breathing = _config.Settings.Breathing;

        var isRestful = currentState is PetStateId.Idle or PetStateId.IdleAlt;

        if (!isRestful)
        {
            return new LivingMotionSample(1.0, 0.0, 0.0);
        }

        var breathPhase = _clock / breathing.BreathPeriodSeconds * Math.PI * 2;
        var scaleY = 1.0 + Math.Sin(breathPhase) * breathing.BreathScaleAmplitude;
        var sway = Math.Sin(breathPhase * 0.5) * breathing.SwayAmplitudeDegrees;

        return new LivingMotionSample(scaleY, sway, 0.0);
    }
}
