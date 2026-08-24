using System;
using System.Globalization;
using System.Text;

namespace DesktopPet.Core.Media;

/// <summary>
/// Decides whether a search result is actually the song that is playing.
///
/// This is the load-bearing part of the whole lookup, not a nicety. Both catalogues rank by
/// loose relevance and will happily answer a query for one artist with a different one's cover
/// version: searching iTunes for "Rauw Alejandro Todo de Ti" returns KIDZ BOP Kids first, and
/// nothing by the real artist anywhere in the top five. Without this gate that cover's artwork
/// is what the bubble would display — confidently, and wrong. With it, that result is rejected
/// and the chain simply moves on to the next source.
/// </summary>
public static class TrackMatch
{
    /// <summary>
    /// True when <paramref name="foundArtist"/>/<paramref name="foundTitle"/> plausibly denote the
    /// same recording as what is playing. Containment is accepted in either direction because the
    /// two sides label collaborations differently: Windows reports "Alvaro Diaz, Tainy" while the
    /// catalogue may say just "Álvaro Díaz", and vice versa — neither is wrong, so requiring exact
    /// equality would throw away correct answers.
    /// </summary>
    public static bool IsSameTrack(string wantedTitle, string wantedArtist, string foundTitle, string foundArtist)
    {
        return Matches(wantedArtist, foundArtist) && Matches(wantedTitle, foundTitle);
    }

    private static bool Matches(string wanted, string found)
    {
        var a = Normalize(wanted);
        var b = Normalize(found);

        if (a.Length == 0 || b.Length == 0)
        {
            // Nothing to compare against. Treated as a failure rather than a pass: an unverifiable
            // result is exactly the kind this gate exists to keep out.
            return false;
        }

        return a == b || a.Contains(b, StringComparison.Ordinal) || b.Contains(a, StringComparison.Ordinal);
    }

    /// <summary>
    /// Reduces a title or artist to a bare comparable form: accents folded, case dropped, all
    /// punctuation and spacing removed, and the two decorations that differ constantly between
    /// what a player reports and what a catalogue stores — bracketed suffixes like "(Remastered
    /// 2009)" or "(Mixed)", and trailing "feat. …" credits — cut away entirely.
    /// </summary>
    public static string Normalize(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var text = value.ToLowerInvariant();
        text = StripBracketed(text);
        text = StripFeatured(text);
        text = FoldAccents(text);

        var builder = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (char.IsLetterOrDigit(ch))
            {
                builder.Append(ch);
            }
        }

        return builder.ToString();
    }

    /// <summary>Removes every (...) and [...] span, including unclosed ones running to the end.</summary>
    private static string StripBracketed(string text)
    {
        var builder = new StringBuilder(text.Length);
        var depth = 0;

        foreach (var ch in text)
        {
            if (ch is '(' or '[')
            {
                depth++;
            }
            else if (ch is ')' or ']')
            {
                if (depth > 0)
                {
                    depth--;
                }
            }
            else if (depth == 0)
            {
                builder.Append(ch);
            }
        }

        return builder.ToString();
    }

    private static readonly string[] FeaturedMarkers = { " feat.", " feat ", " ft.", " ft ", " featuring " };

    private static string StripFeatured(string text)
    {
        foreach (var marker in FeaturedMarkers)
        {
            var index = text.IndexOf(marker, StringComparison.Ordinal);
            if (index >= 0)
            {
                text = text[..index];
            }
        }

        return text;
    }

    private static string FoldAccents(string text)
    {
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);

        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(ch);
            }
        }

        return builder.ToString().Normalize(NormalizationForm.FormC);
    }
}
