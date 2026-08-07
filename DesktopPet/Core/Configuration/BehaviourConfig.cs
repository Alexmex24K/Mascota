using System.Collections.Generic;

namespace DesktopPet.Core.Configuration;

/// <summary>
/// Root document for Config/behaviour.json — the weighted decision table
/// driving the autonomous AI, plus per-behaviour cooldowns and durations.
/// </summary>
public sealed class BehaviourConfig
{
    public double DecisionIntervalSeconds { get; set; } = 3.0;
    public List<BehaviourOption> Behaviours { get; set; } = new();
}

/// <summary>
/// One weighted, cooldown-gated option in the autonomous behaviour table.
/// </summary>
public sealed class BehaviourOption
{
    public string Name { get; set; } = string.Empty;
    public double Weight { get; set; }
    public double CooldownSeconds { get; set; }
    public double MinDurationSeconds { get; set; } = 1.0;
    public double MaxDurationSeconds { get; set; } = 3.0;
}
