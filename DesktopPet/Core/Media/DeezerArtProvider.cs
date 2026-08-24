using System;
using System.Net.Http;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace DesktopPet.Core.Media;

/// <summary>
/// Deezer's public search. No key, no registration. Placed first in the chain because on the
/// catalogue actually being listened to here it answered correctly where iTunes did not —
/// and in a sequential chain the first source's hit rate, not its raw speed, is what sets the
/// average wait: a miss costs a whole extra round trip before the right answer arrives.
/// </summary>
public sealed class DeezerArtProvider : HttpArtProvider
{
    public DeezerArtProvider(HttpClient http, ILogger<DeezerArtProvider> logger)
        : base(http, logger)
    {
    }

    public override string Name => "deezer";

    protected override string BuildSearchUrl(string title, string artist)
    {
        var query = Uri.EscapeDataString($"{artist} {title}".Trim());
        return $"https://api.deezer.com/search?q={query}&limit=5";
    }

    protected override string? SelectArtworkUrl(JsonDocument response, string title, string artist)
    {
        if (!response.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var entry in data.EnumerateArray())
        {
            var foundTitle = entry.TryGetProperty("title", out var t) ? t.GetString() ?? string.Empty : string.Empty;
            var foundArtist = entry.TryGetProperty("artist", out var a) && a.TryGetProperty("name", out var an)
                ? an.GetString() ?? string.Empty
                : string.Empty;

            if (!TrackMatch.IsSameTrack(title, artist, foundTitle, foundArtist))
            {
                continue;
            }

            if (!entry.TryGetProperty("album", out var album))
            {
                continue;
            }

            // 250px. The bubble draws art at 64 logical pixels, so this is already generous for
            // high-DPI; cover_xl would be 1000px and roughly six times the bytes for no gain.
            if (album.TryGetProperty("cover_medium", out var medium) && medium.GetString() is { Length: > 0 } url)
            {
                return url;
            }

            if (album.TryGetProperty("cover_big", out var big) && big.GetString() is { Length: > 0 } fallback)
            {
                return fallback;
            }
        }

        return null;
    }
}
