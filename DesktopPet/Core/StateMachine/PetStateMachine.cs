using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.Logging;

namespace DesktopPet.Core.StateMachine;

/// <summary>
/// The finite state machine coordinating the pet's behaviour. Transitions
/// are priority-gated so, for example, a click-triggered IdleAlt reaction
/// breaks through a lower-priority Idle, while an Idle request can never
/// cut off an in-progress Walking bout.
/// </summary>
public sealed class PetStateMachine
{
    private readonly Dictionary<PetStateId, IPetState> _states;
    private readonly PetContext _context;
    private readonly ILogger<PetStateMachine> _logger;

    private IPetState _current;
    private double _elapsed;
    private bool _finishedNotified;

    /// <summary>Raised once when the active state completes naturally, so the behaviour engine can pick the next action.</summary>
    public event Action<PetStateId>? StateFinished;

    public PetStateId CurrentStateId => _current.Id;
    public double ElapsedInState => _elapsed;
    public PetContext Context => _context;

    public PetStateMachine(IEnumerable<IPetState> states, PetContext context, ILogger<PetStateMachine> logger)
    {
        _states = states.ToDictionary(s => s.Id);
        _context = context;
        _logger = logger;

        _current = _states[PetStateId.Idle];
        _current.Enter(_context, StateParameters.None);
    }

    public bool RequestTransition(PetStateId id, StateParameters? parameters = null)
    {
        var target = _states[id];

        if (!ReferenceEquals(target, _current) && target.Priority < _current.Priority && !_current.IsFinished(_context))
        {
            _logger.LogDebug("Transition to {Requested} blocked by higher-priority state {Current}", id, _current.Id);
            return false;
        }

        Switch(target, parameters);
        return true;
    }

    /// <summary>
    /// Switches state unconditionally, bypassing the priority gate. Reserved
    /// for the two edges that must always win regardless of what's currently
    /// playing: forcing sleep on prolonged mouse inactivity, and forcing a
    /// wake-up the instant the mouse moves again.
    /// </summary>
    public void ForceTransition(PetStateId id, StateParameters? parameters = null)
    {
        Switch(_states[id], parameters);
    }

    private void Switch(IPetState target, StateParameters? parameters)
    {
        parameters ??= StateParameters.None;
        _logger.LogInformation("State transition: {From} -> {To}", _current.Id, target.Id);

        _current.Exit(_context);
        _current = target;
        _elapsed = 0;
        _finishedNotified = false;
        _context.StateElapsedSeconds = 0;
        _current.Enter(_context, parameters);
    }

    public void Update(double deltaSeconds)
    {
        _elapsed += deltaSeconds;
        _context.StateElapsedSeconds = _elapsed;
        _current.Update(_context, deltaSeconds);

        if (!_finishedNotified && _current.IsFinished(_context))
        {
            _finishedNotified = true;
            StateFinished?.Invoke(_current.Id);
        }
    }
}
