using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace DesktopPet.Core.Assistant;

/// <summary>Somewhere to send the reader for the rest of the story, with the wording to offer it in.</summary>
public sealed record AnswerLink(string Url, string Label);

/// <summary>
/// Pulls a source out of a model's reply and, failing that, builds a search the app can stand
/// behind.
///
/// The distinction matters. A language model with no way to browse cites URLs from memory, and a
/// plausible-looking address it never actually read is a routine outcome rather than a rare one —
/// so a link is only offered here once it parses as http(s), and a search built from the user's own
/// question is used whenever the model supplied nothing usable. A search page cannot be wrong about
/// where it leads.
/// </summary>
public static partial class AnswerLinks
{
    /// <summary>Longest URL worth treating as real; past this it is far more likely to be mangled text.</summary>
    private const int MaxUrlLength = 400;

    /// <summary>Beyond this the question is too long to quote back inside a one-line label.</summary>
    private const int MaxQuotedQuestion = 42;

    [GeneratedRegex(@"\[([^\]\n]{1,120})\]\((https?://[^\s)]{1,400})\)", RegexOptions.IgnoreCase)]
    private static partial Regex MarkdownLink();

    [GeneratedRegex(@"https?://[^\s<>""'\)\]]{1,400}", RegexOptions.IgnoreCase)]
    private static partial Regex BareUrl();

    /// <summary>
    /// Separates the prose from the source the model cited. Markdown links collapse to their
    /// label, and a URL left sitting alone on its own line is lifted out entirely — a raw address
    /// wraps across three lines of a narrow bubble and reads as noise. A URL written into the
    /// middle of a sentence is left where it is, since removing it would leave a hole in the text.
    /// </summary>
    public static (string Body, AnswerLink? Link) Extract(string answer)
    {
        var found = new List<string>();

        var body = MarkdownLink().Replace(answer, match =>
        {
            found.Add(match.Groups[2].Value);
            return match.Groups[1].Value;
        });

        foreach (Match match in BareUrl().Matches(body))
        {
            found.Add(match.Value);
        }

        body = StripStandaloneUrlLines(body).Trim();

        // The last one cited is the one the model was pointing at; earlier ones tend to be asides.
        for (var i = found.Count - 1; i >= 0; i--)
        {
            var url = Clean(found[i]);
            if (IsSafe(url))
            {
                return (body, new AnswerLink(url, $"Abrir {Host(url)} en el navegador"));
            }
        }

        return (body, null);
    }

    /// <summary>A search for the question itself, for when the answer had to be cut and cited nothing.</summary>
    public static AnswerLink SearchFor(string question, string urlTemplate)
    {
        var trimmed = question.Trim();
        var url = string.Format(urlTemplate, Uri.EscapeDataString(trimmed));

        var label = trimmed.Length is > 0 and <= MaxQuotedQuestion
            ? $"Buscar \"{trimmed}\" en el navegador"
            : "Buscar el tema completo en el navegador";

        return new AnswerLink(url, label);
    }

    private static string StripStandaloneUrlLines(string body)
    {
        var lines = body.Replace("\r\n", "\n").Split('\n');
        var kept = new List<string>(lines.Length);

        foreach (var line in lines)
        {
            var bare = line.Trim().TrimStart('-', '*', '>', ' ');

            // Also catches the "Fuente: https://..." shape models like to end on.
            var afterLabel = bare.Contains(':') ? bare[(bare.IndexOf(':') + 1)..].Trim() : bare;
            var candidate = afterLabel.Length > 0 && BareUrl().IsMatch(afterLabel) ? afterLabel : bare;

            var match = BareUrl().Match(candidate);
            var isNothingButAUrl = match.Success && match.Length == candidate.Length;

            if (!isNothingButAUrl)
            {
                kept.Add(line);
            }
        }

        return string.Join("\n", kept);
    }

    /// <summary>Drops the sentence punctuation that ends up glued to the end of a cited address.</summary>
    private static string Clean(string url) => url.TrimEnd('.', ',', ';', ':', '!', '?', ')', ']', '"', '\'');

    /// <summary>
    /// Only ordinary web addresses are ever handed to the shell. The answer text is not something
    /// the app authored, and launching whatever scheme it happens to name — a file path, a custom
    /// protocol registered by some other program — is a far bigger favour than opening a page.
    /// </summary>
    private static bool IsSafe(string url)
    {
        return url.Length <= MaxUrlLength
            && Uri.TryCreate(url, UriKind.Absolute, out var parsed)
            && (parsed.Scheme == Uri.UriSchemeHttp || parsed.Scheme == Uri.UriSchemeHttps)
            && parsed.Host.Length > 0;
    }

    private static string Host(string url)
    {
        var host = new Uri(url).Host;
        return host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host[4..] : host;
    }
}
