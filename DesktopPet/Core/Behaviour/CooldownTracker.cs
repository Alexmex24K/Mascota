using System;
using System.Collections.Generic;
using System.Linq;

namespace DesktopPet.Core.Behaviour;

/// <summary>Per-name countdown timers so no behaviour can be picked back-to-back.</summary>
public sealed class CooldownTracker
{
    private readonly Dictionary<string, double> _remaining = new(StringComparer.OrdinalIgnoreCase);

    public void Tick(double deltaSeconds)
    {
        if (_remaining.Count == 0)
        {
            return;
        }

        foreach (var key in _remaining.Keys.ToList())
        {
            _remaining[key] = Math.Max(0, _remaining[key] - deltaSeconds);
        }
    }

    public bool IsReady(string name) => !_remaining.TryGetValue(name, out var value) || value <= 0;

    public void Start(string name, double cooldownSeconds) => _remaining[name] = cooldownSeconds;
}
