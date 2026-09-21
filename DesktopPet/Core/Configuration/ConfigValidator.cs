using System;
using System.Collections.Generic;
using System.Linq;
using DesktopPet.Core.Behaviour;

namespace DesktopPet.Core.Configuration;

/// <summary>
/// Sanity-checks the three JSON documents once, right after they are loaded, and repairs what
/// it can in place.
///
/// The reason this exists is that a hand-edited config used to be able to stop the pet dead.
/// A behaviour row whose <c>name</c> has no entry in <see cref="BehaviourEngine.NameToState"/>
/// was picked by the weighted table like any other, found no state to transition to, and
/// returned — but the "current behaviour finished" notification had already been consumed, so
/// nothing ever asked again and the character stood still for the rest of the session. A typo
/// in a JSON file is not a reason for the app to look broken, so the bad rows are dropped at
/// load time and reported, rather than discovered one at a time at runtime.
///
/// Missing artwork is the one thing it will not paper over: a clip a state needs and cannot
/// find throws <see cref="KeyNotFoundException"/> from deep inside the tick, minutes later,
/// naming only the clip. Better to refuse to start and say exactly which ones are missing.
/// </summary>
public static class ConfigValidator
{
    /// <summary>
    /// Every clip some code path asks for by name. Kept in step with the literals in
    /// States/ (Idle, IdleAlt, Walk, Emerge, Sleep, SleepLoop, Submerge) plus "HidePeek",
    /// which BehaviourEngine plays directly, and "Idle", which PetEngineService and
    /// MainWindow also measure the hide box and the bubble anchor from.
    /// </summary>
    private static readonly string[] RequiredClips =
    {
        "Idle", "IdleAlt", "Walk", "Emerge", "Sleep", "SleepLoop", "Submerge", "HidePeek",
    };

    /// <summary>
    /// The fallback table, weights and durations copied from the shipped
    /// Config/behaviour.json. Used only when validation leaves nothing usable behind — an
    /// empty table means the pet never moves again, which is worse than ignoring the file.
    /// </summary>
    private static IEnumerable<BehaviourOption> DefaultBehaviours() => new[]
    {
        new BehaviourOption { Name = "Idle",    Weight = 30, CooldownSeconds = 0, MinDurationSeconds = 3, MaxDurationSeconds = 8 },
        new BehaviourOption { Name = "IdleAlt", Weight = 25, CooldownSeconds = 0, MinDurationSeconds = 3, MaxDurationSeconds = 8 },
        new BehaviourOption { Name = "Walk",    Weight = 30, CooldownSeconds = 2, MinDurationSeconds = 2, MaxDurationSeconds = 6 },
    };

    /// <summary>
    /// Repairs <paramref name="settings"/> and <paramref name="behaviour"/> in place and
    /// returns one human-readable line per repair, for the caller to log. An empty list means
    /// the configuration was already sound.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// A clip the code needs is missing from animations.json. Nothing can run without it.
    /// </exception>
    public static IReadOnlyList<string> Validate(
        PetSettings settings,
        BehaviourConfig behaviour,
        AnimationSheetConfig animations)
    {
        var warnings = new List<string>();

        ValidateBehaviours(behaviour, warnings);
        ValidateSettings(settings, warnings);
        ValidateAnimations(animations);

        return warnings;
    }

    /// <summary>
    /// The clip check, split out so it can throw with the whole list at once. Finding out
    /// about one missing clip, fixing it and then finding out about the next is a miserable
    /// way to repair an atlas.
    /// </summary>
    public static IReadOnlyList<string> MissingClips(AnimationSheetConfig animations) =>
        RequiredClips.Where(name => !animations.Animations.ContainsKey(name)).ToList();

    private static void ValidateBehaviours(BehaviourConfig behaviour, List<string> warnings)
    {
        var table = behaviour.Behaviours;

        // (a) Names with no state behind them. Dropped rather than left to be picked later.
        for (var i = table.Count - 1; i >= 0; i--)
        {
            if (!BehaviourEngine.NameToState.ContainsKey(table[i].Name))
            {
                warnings.Add(
                    $"behaviour.json: '{table[i].Name}' is not a behaviour this build knows " +
                    $"(known names: {string.Join(", ", BehaviourEngine.NameToState.Keys)}). Entry ignored.");
                table.RemoveAt(i);
            }
        }

        // (c) Ranges that cannot be sampled, and cooldowns that would never expire.
        foreach (var option in table)
        {
            if (option.MinDurationSeconds > option.MaxDurationSeconds)
            {
                warnings.Add(
                    $"behaviour.json: '{option.Name}' has minDurationSeconds " +
                    $"({option.MinDurationSeconds:0.##}) above maxDurationSeconds " +
                    $"({option.MaxDurationSeconds:0.##}). Swapped.");
                (option.MinDurationSeconds, option.MaxDurationSeconds) =
                    (option.MaxDurationSeconds, option.MinDurationSeconds);
            }

            if (option.CooldownSeconds < 0)
            {
                warnings.Add($"behaviour.json: '{option.Name}' has a negative cooldownSeconds ({option.CooldownSeconds:0.##}). Using 0.");
                option.CooldownSeconds = 0;
            }
        }

        // (b) Nothing left to pick from, or nothing with any weight: the weighted picker would
        // return null every time and the pet would only ever be handed a 3-second Idle.
        var totalWeight = table.Sum(o => o.Weight);
        if (table.Count == 0 || totalWeight <= 0)
        {
            warnings.Add(table.Count == 0
                ? "behaviour.json: no usable entries left. Falling back to the built-in Idle/IdleAlt/Walk table."
                : $"behaviour.json: the weights add up to {totalWeight:0.##}, so nothing could ever be picked. Falling back to the built-in Idle/IdleAlt/Walk table.");

            table.Clear();
            table.AddRange(DefaultBehaviours());
        }
    }

    private static void ValidateSettings(PetSettings settings, List<string> warnings)
    {
        settings.TargetFrameRate = Clamp(
            settings.TargetFrameRate, 1, 120, "settings.json: targetFrameRate", warnings);

        settings.WindowSize = ClampMin(
            settings.WindowSize, 64, "settings.json: windowSize", warnings);

        settings.SpriteScale = ClampMin(
            settings.SpriteScale, 0.5, "settings.json: spriteScale", warnings);

        settings.FleeDistance = ClampMin(
            settings.FleeDistance, 1.0, "settings.json: fleeDistance", warnings);

        settings.InactivitySleepSeconds = ClampMin(
            settings.InactivitySleepSeconds, 5.0, "settings.json: inactivitySleepSeconds", warnings);

        settings.WalkSpeed = ClampMin(
            settings.WalkSpeed, 0.0, "settings.json: walkSpeed", warnings);

        settings.Acceleration = ClampMin(
            settings.Acceleration, 0.0, "settings.json: acceleration", warnings);

        settings.Deceleration = ClampMin(
            settings.Deceleration, 0.0, "settings.json: deceleration", warnings);
    }

    private static void ValidateAnimations(AnimationSheetConfig animations)
    {
        var missing = MissingClips(animations);
        if (missing.Count == 0)
        {
            return;
        }

        throw new InvalidOperationException(
            "animations.json is missing clips the pet cannot run without: " +
            string.Join(", ", missing) +
            ". Every clip named in Config/animations.json is sliced from the atlas at startup, and " +
            "these are the ones the code asks for by name. Restore them (or the whole file from the " +
            "repository) and start again.");
    }

    private static int Clamp(int value, int min, int max, string label, List<string> warnings)
    {
        if (value < min)
        {
            warnings.Add($"{label} is {value}, below the minimum {min}. Using {min}.");
            return min;
        }

        if (value > max)
        {
            warnings.Add($"{label} is {value}, above the maximum {max}. Using {max}.");
            return max;
        }

        return value;
    }

    private static int ClampMin(int value, int min, string label, List<string> warnings)
    {
        if (value >= min)
        {
            return value;
        }

        warnings.Add($"{label} is {value}, below the minimum {min}. Using {min}.");
        return min;
    }

    private static double ClampMin(double value, double min, string label, List<string> warnings)
    {
        if (value >= min && !double.IsNaN(value))
        {
            return value;
        }

        warnings.Add($"{label} is {value:0.##}, below the minimum {min:0.##}. Using {min:0.##}.");
        return min;
    }
}
