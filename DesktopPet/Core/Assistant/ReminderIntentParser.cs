using System;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace DesktopPet.Core.Assistant;

public enum ReminderCommandKind
{
    None,
    AddReminder,
    StartPomodoroWork,
    StartPomodoroBreak,
    CancelPomodoro,
    CancelAllReminders,
    QueryStatus,
}

public sealed record ReminderCommand(
    ReminderCommandKind Kind,
    TimeSpan? Duration = null,
    string Label = "");

/// <summary>
/// Pure natural-language parser for local octopus reminders and Pomodoro commands so prompts like
/// "avisame en 25 min tomar agua" or "pon un pomodoro" execute in 0 ms without spending an API call.
/// </summary>
public static class ReminderIntentParser
{
    private static readonly Regex RelativeDurationRegex = new(
        @"\ben\s+(?<num>\d+)\s*(?<unit>segundos?|segs?|s\b|minutos?|mins?|m\b|horas?|hrs?|h\b)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex EnglishDurationRegex = new(
        @"\bin\s+(?<num>\d+)\s*(?<unit>seconds?|secs?|s\b|minutes?|mins?|m\b|hours?|hrs?|h\b)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex BareMinutesRegex = new(
        @"\b(?<num>\d+)\s*(?<unit>minutos?|mins?|m\b|horas?|hrs?|h\b)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static ReminderCommand Parse(string? prompt)
    {
        if (string.IsNullOrWhiteSpace(prompt))
        {
            return new ReminderCommand(ReminderCommandKind.None);
        }

        var trimmed = prompt.Trim();
        var norm = Normalize(trimmed).TrimStart('¿', '¡', '"', '\'', ' ');

        // Never intercept educational / explanatory questions about the technique itself.
        if (norm.StartsWith("que es ") || norm.StartsWith("como funciona ") ||
            norm.StartsWith("explica") || norm.StartsWith("historia ") ||
            norm.StartsWith("what is ") || norm.StartsWith("explain "))
        {
            return new ReminderCommand(ReminderCommandKind.None);
        }

        // Cancel commands
        if (norm.Contains("cancela") || norm.Contains("deten") || norm.Contains("parar") || norm.Contains("cancel ") || norm.StartsWith("stop "))
        {
            if (norm.Contains("pomodoro") || norm.Contains("temporizador") || norm.Contains("timer"))
            {
                return new ReminderCommand(ReminderCommandKind.CancelPomodoro);
            }

            if (norm.Contains("recordatorio"))
            {
                return new ReminderCommand(ReminderCommandKind.CancelAllReminders);
            }
        }

        // Status queries
        if ((norm.Contains("pomodoro") || norm.Contains("recordatorio") || norm.Contains("temporizador")) &&
            (norm.Contains("cuanto falta") || norm.Contains("cuanto queda") || norm.Contains("estado") || norm.Contains("tiempo queda")))
        {
            return new ReminderCommand(ReminderCommandKind.QueryStatus);
        }

        // Start Pomodoro work / break
        if (norm.Contains("pomodoro"))
        {
            var isBreak = norm.Contains("descanso") || norm.Contains("break");
            var dur = TryExtractDuration(norm, BareMinutesRegex);
            return new ReminderCommand(
                isBreak ? ReminderCommandKind.StartPomodoroBreak : ReminderCommandKind.StartPomodoroWork,
                dur);
        }

        // Explicit reminder phrases
        var isReminderPhrase =
            norm.Contains("recuerdame") ||
            norm.Contains("avisame") ||
            norm.Contains("recordatorio") ||
            norm.Contains("pon una alarma") ||
            norm.Contains("pon alarma") ||
            norm.Contains("remind me");

        if (isReminderPhrase)
        {
            var match = RelativeDurationRegex.Match(norm);
            if (!match.Success)
            {
                match = EnglishDurationRegex.Match(norm);
            }

            if (match.Success)
            {
                var duration = ParseMatchDuration(match);
                if (duration > TimeSpan.Zero && duration <= TimeSpan.FromHours(24))
                {
                    var label = ExtractReminderLabel(trimmed, match);
                    return new ReminderCommand(ReminderCommandKind.AddReminder, duration, label);
                }
            }
        }

        return new ReminderCommand(ReminderCommandKind.None);
    }

    private static TimeSpan? TryExtractDuration(string norm, Regex regex)
    {
        var m = regex.Match(norm);
        if (!m.Success)
        {
            return null;
        }

        var d = ParseMatchDuration(m);
        return d > TimeSpan.Zero && d <= TimeSpan.FromHours(12) ? d : null;
    }

    private static TimeSpan ParseMatchDuration(Match match)
    {
        if (!int.TryParse(match.Groups["num"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) || value <= 0)
        {
            return TimeSpan.Zero;
        }

        var unit = match.Groups["unit"].Value.ToLowerInvariant();
        if (unit.StartsWith("h"))
        {
            return TimeSpan.FromHours(value);
        }

        if (unit.StartsWith("s"))
        {
            return TimeSpan.FromSeconds(value);
        }

        return TimeSpan.FromMinutes(value);
    }

    private static string ExtractReminderLabel(string original, Match normMatch)
    {
        // Take everything after the duration phrase in the original string if possible.
        var afterStart = Math.Min(original.Length, normMatch.Index + normMatch.Length);
        var tail = original[afterStart..].Trim();
        tail = Regex.Replace(tail, @"^(?:para|de|que|a|to|:|-)+\s*", string.Empty, RegexOptions.IgnoreCase).Trim();
        return tail.Length > 0 ? tail : "Recordatorio del pulpo";
    }

    private static string Normalize(string text)
    {
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
            {
                sb.Append(char.ToLowerInvariant(ch));
            }
        }

        return sb.ToString().Normalize(NormalizationForm.FormC);
    }
}
