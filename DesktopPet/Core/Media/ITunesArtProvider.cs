using System;
using System.Net.Http;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace DesktopPet.Core.Media;

/// <summary>
/// Apple's iTunes Search. No key either. Sits behind Deezer as the reserve: its ranking matches
/// largely on title and will surface a cover version by an entirely different act ahead of the
/// original, so on its own it is the riskier source. Behind <see cref="TrackMatch"/> that stops
/// mattering — a wrong answer is discarded rather than displayed — which leaves it free to add
/// coverage wherever Deezer comes up empty without being able to make any result worse.
/// </summary>
public sealed class ITunesArtProvider : HttpArtProvider
{
    public ITunesArtProvider(HttpClient http, ILogger<ITunesArtProvider> logger)
        : base(http, logger)
    {
    }

    public override string Name => "itunes";

    protected override string BuildSearchUrl(string title, string artist)
    {
        var query = Uri.EscapeDataString($"{artist} {title}".Trim());
        return $"https://itunes.apple.com/search?term={query}&entity=song&limit=5";
    }

    protected override string? SelectArtworkUrl(JsonDocument response, string title, string artist)
    {
        if (!response.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var entry in results.EnumerateArray())
        {
            var foundTitle = entry.TryGetProperty("trackName", out var t) ? t.GetString() ?? string.Empty : string.Empty;
            var foundArtist = entry.TryGetProperty("artistName", out var a) ? a.GetString() ?? string.Empty : string.Empty;

            if (!TrackMatch.IsSameTrack(title, artist, foundTitle, foundArtist))
            {
                continue;
            }

            if (!entry.TryGetProperty("artworkUrl100", out var art) || art.GetString() is not { Length: > 0 } url)
            {
                continue;
            }

            // The URL encodes the size it serves, so asking for a bigger render is a string swap.
            // 200px matches what the bubble needs; the default 100 looks soft on a high-DPI screen.
            return url.Replace("100x100bb", "200x200bb", StringComparison.Ordinal);
        }

        return null;
    }
}
