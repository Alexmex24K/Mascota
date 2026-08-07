using System;
using System.Collections.Generic;
using System.Linq;
using DesktopPet.Core.Configuration;

namespace DesktopPet.Helpers;

/// <summary>Picks a single weighted option, e.g. from the behaviour probability table.</summary>
public static class WeightedRandomPicker
{
    public static BehaviourOption? Pick(IReadOnlyList<BehaviourOption> options, Random random)
    {
        var total = options.Sum(o => Math.Max(0, o.Weight));
        if (total <= 0)
        {
            return null;
        }

        var roll = random.NextDouble() * total;
        var cumulative = 0.0;
        foreach (var option in options)
        {
            cumulative += Math.Max(0, option.Weight);
            if (roll <= cumulative)
            {
                return option;
            }
        }

        return options[^1];
    }
}
