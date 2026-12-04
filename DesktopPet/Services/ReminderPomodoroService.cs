using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using DesktopPet.Core.Assistant;
using Microsoft.Extensions.Logging;

namespace DesktopPet.Services;

public enum PomodoroPhase
{
    Idle,
    Work,
    Break,
}

public sealed record ActiveReminder(Guid Id, string Label, DateTime DueUtc);

/// <summary>
/// Drives local Pomodoro work/break cycles and natural-language reminders for the octopus.
/// Fires <see cref="AlertFired"/> when a timer completes so the pet can jump with water bubbles
/// and display the notification in the assistant bubble.
/// </summary>
public sealed class ReminderPomodoroService : IDisposable
{
    private readonly AppPrefsStore _prefs;
    private readonly ILogger<ReminderPomodoroService> _logger;
    private readonly object _gate = new();
    private readonly List<ActiveReminder> _reminders = new();
    private readonly Timer _timer;

    private PomodoroPhase _phase = PomodoroPhase.Idle;
    private DateTime _phaseEndUtc;
    private bool _disposed;

    /// <summary>Raised on a timer thread whenever a reminder or Pomodoro phase finishes.</summary>
    public event Action<string, bool>? AlertFired;

    /// <summary>Raised whenever Pomodoro state or active reminders change.</summary>
    public event Action? StateChanged;

    public ReminderPomodoroService(AppPrefsStore prefs, ILogger<ReminderPomodoroService> logger)
    {
        _prefs = prefs;
        _logger = logger;
        _timer = new Timer(OnTick, null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
    }

    public PomodoroPhase Phase
    {
        get { lock (_gate) return _phase; }
    }

    public TimeSpan RemainingPomodoro
    {
        get
        {
            lock (_gate)
            {
                if (_phase == PomodoroPhase.Idle)
                {
                    return TimeSpan.Zero;
                }

                var rem = _phaseEndUtc - DateTime.UtcNow;
                return rem > TimeSpan.Zero ? rem : TimeSpan.Zero;
            }
        }
    }

    public int PendingReminderCount
    {
        get { lock (_gate) return _reminders.Count; }
    }

    public string FormatStatusSummary()
    {
        lock (_gate)
        {
            var parts = new List<string>();
            if (_phase != PomodoroPhase.Idle)
            {
                var rem = _phaseEndUtc - DateTime.UtcNow;
                if (rem < TimeSpan.Zero) rem = TimeSpan.Zero;
                var kind = _phase == PomodoroPhase.Work ? "Enfoque" : "Descanso";
                parts.Add($"Pomodoro ({kind}): {FormatSpan(rem)} restantes");
            }

            if (_reminders.Count > 0)
            {
                var next = _reminders.OrderBy(r => r.DueUtc).First();
                var rem = next.DueUtc - DateTime.UtcNow;
                if (rem < TimeSpan.Zero) rem = TimeSpan.Zero;
                parts.Add($"Recordatorios activos: {_reminders.Count} (proximo '{next.Label}' en {FormatSpan(rem)})");
            }

            return parts.Count == 0
                ? "No tienes ningun Pomodoro ni recordatorio activo ahora mismo."
                : string.Join("\n", parts);
        }
    }

    public string StartPomodoroWork(TimeSpan? overrideDuration = null)
    {
        var duration = overrideDuration ?? TimeSpan.FromMinutes(Math.Max(1, _prefs.Current.PomodoroWorkMinutes));
        lock (_gate)
        {
            _phase = PomodoroPhase.Work;
            _phaseEndUtc = DateTime.UtcNow + duration;
        }

        _logger.LogInformation("Started Pomodoro work session ({Minutes:0.#} min)", duration.TotalMinutes);
        StateChanged?.Invoke();
        return $"Pomodoro iniciado: {FormatSpan(duration)} de enfoque. Te avisare saltando cuando toque descanso.";
    }

    public string StartPomodoroBreak(TimeSpan? overrideDuration = null)
    {
        var duration = overrideDuration ?? TimeSpan.FromMinutes(Math.Max(1, _prefs.Current.PomodoroBreakMinutes));
        lock (_gate)
        {
            _phase = PomodoroPhase.Break;
            _phaseEndUtc = DateTime.UtcNow + duration;
        }

        _logger.LogInformation("Started Pomodoro break session ({Minutes:0.#} min)", duration.TotalMinutes);
        StateChanged?.Invoke();
        return $"Descanso iniciado: {FormatSpan(duration)}. Relaja la vista, te aviso cuando toque volver.";
    }

    public string CancelPomodoro()
    {
        bool hadActive;
        lock (_gate)
        {
            hadActive = _phase != PomodoroPhase.Idle;
            _phase = PomodoroPhase.Idle;
        }

        StateChanged?.Invoke();
        return hadActive ? "Pomodoro cancelado." : "No habia ningun Pomodoro en marcha.";
    }

    public string AddReminder(TimeSpan duration, string label)
    {
        var cleanLabel = string.IsNullOrWhiteSpace(label) ? "Recordatorio" : label.Trim();
        lock (_gate)
        {
            _reminders.Add(new ActiveReminder(Guid.NewGuid(), cleanLabel, DateTime.UtcNow + duration));
        }

        _logger.LogInformation("Scheduled reminder '{Label}' in {Duration}", cleanLabel, duration);
        StateChanged?.Invoke();
        return $"Listo! Te recordare '{cleanLabel}' en {FormatSpan(duration)}.";
    }

    public string CancelAllReminders()
    {
        int count;
        lock (_gate)
        {
            count = _reminders.Count;
            _reminders.Clear();
        }

        StateChanged?.Invoke();
        return count > 0
            ? $"Listo, cancele {count} recordatorio(s)."
            : "No tenias recordatorios pendientes.";
    }

    /// <summary>
    /// Handles local Pomodoro / reminder prompts directly in 0 ms without calling the remote AI.
    /// Returns null if the prompt is an ordinary question meant for the AI provider.
    /// </summary>
    public string? TryHandlePrompt(string prompt)
    {
        var cmd = ReminderIntentParser.Parse(prompt);
        return cmd.Kind switch
        {
            ReminderCommandKind.StartPomodoroWork => StartPomodoroWork(cmd.Duration),
            ReminderCommandKind.StartPomodoroBreak => StartPomodoroBreak(cmd.Duration),
            ReminderCommandKind.CancelPomodoro => CancelPomodoro(),
            ReminderCommandKind.CancelAllReminders => CancelAllReminders(),
            ReminderCommandKind.QueryStatus => FormatStatusSummary(),
            ReminderCommandKind.AddReminder when cmd.Duration is { } d => AddReminder(d, cmd.Label),
            _ => null,
        };
    }

    private void OnTick(object? state)
    {
        if (_disposed)
        {
            return;
        }

        var now = DateTime.UtcNow;
        List<(string Msg, bool IsPomodoro)> due = new();

        lock (_gate)
        {
            if (_phase != PomodoroPhase.Idle && now >= _phaseEndUtc)
            {
                if (_phase == PomodoroPhase.Work)
                {
                    var breakMin = Math.Max(1, _prefs.Current.PomodoroBreakMinutes);
                    _phase = PomodoroPhase.Break;
                    _phaseEndUtc = now + TimeSpan.FromMinutes(breakMin);
                    due.Add(($"Tiempo de enfoque completado! Descansa {breakMin} min y estira un poco.", true));
                }
                else
                {
                    _phase = PomodoroPhase.Idle;
                    due.Add(("Descanso terminado! Listo para el siguiente bloque de enfoque.", true));
                }
            }

            for (var i = _reminders.Count - 1; i >= 0; i--)
            {
                if (now >= _reminders[i].DueUtc)
                {
                    var item = _reminders[i];
                    _reminders.RemoveAt(i);
                    due.Add(($"Recordatorio: {item.Label}", false));
                }
            }
        }

        if (due.Count > 0)
        {
            StateChanged?.Invoke();
            foreach (var (msg, isPomodoro) in due)
            {
                try
                {
                    AlertFired?.Invoke(msg, isPomodoro);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Reminder alert callback failed");
                }
            }
        }
    }

    public static string FormatSpan(TimeSpan span)
    {
        if (span.TotalHours >= 1)
        {
            var h = (int)span.TotalHours;
            var m = span.Minutes;
            return m > 0 ? $"{h} h {m} min" : $"{h} h";
        }

        if (span.TotalMinutes >= 1)
        {
            var m = (int)span.TotalMinutes;
            var s = span.Seconds;
            return s > 0 && m < 5 ? $"{m} min {s} s" : $"{m} min";
        }

        return $"{Math.Max(1, (int)Math.Ceiling(span.TotalSeconds))} s";
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Dispose();
    }
}
