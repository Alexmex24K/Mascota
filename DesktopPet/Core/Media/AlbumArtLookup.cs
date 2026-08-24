using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using DesktopPet.Core.Configuration;
using Microsoft.Extensions.Logging;

namespace DesktopPet.Core.Media;

/// <summary>
/// Asks each configured catalogue in turn for a track's cover, stopping at the first that
/// actually has it. Everything here exists to keep that from ever costing the user anything they
/// would notice: it declines to touch the network when there isn't one, remembers both hits and
/// misses so a replayed track never asks twice, and stops trying altogether for a while once the
/// network starts swallowing requests.
///
/// Nothing it does can throw at the caller — a total failure is indistinguishable from "no art",
/// which is a case the bubble already handled long before any of this existed.
/// </summary>
public sealed class AlbumArtLookup
{
    /// <summary>
    /// Consecutive unreachable-network failures before giving the network a rest. Three rather
    /// than two because a failure here is not proof of anything on its own: a request that merely
    /// overran its 800ms leash counts the same as one that could not connect, and a single slow
    /// moment should not be enough to convict.
    /// </summary>
    private const int BreakerTripThreshold = 3;

    /// <summary>
    /// How long to stop trying once tripped. Aimed at the case where a connection exists but
    /// something in front of it — a corporate proxy, a captive portal — swallows requests until
    /// they time out: without this, every single track change would pay that stall again.
    ///
    /// Kept short on purpose. The penalty for tripping wrongly is that every song for the whole
    /// cooldown goes without a cover, so this errs toward retrying: a genuinely dead network
    /// costs one extra stalled lookup a minute, which is far cheaper than a transient blip
    /// blanking out artwork for the rest of an album.
    /// </summary>
    private static readonly TimeSpan BreakerCooldown = TimeSpan.FromSeconds(60);

    /// <summary>Cache ceiling. Cleared wholesale when exceeded — this is a convenience, not a store worth aging entry by entry.</summary>
    private const int MaxCachedTracks = 64;

    private readonly IReadOnlyList<IAlbumArtProvider> _providers;
    private readonly PetSettings _settings;
    private readonly ILogger<AlbumArtLookup> _logger;

    /// <summary>Keyed by title␟artist. A stored null is a remembered miss, distinct from an absent key.</summary>
    private readonly ConcurrentDictionary<string, Bitmap?> _cache = new();

    private int _consecutiveTransportFailures;
    private DateTime _breakerOpenUntilUtc = DateTime.MinValue;

    public AlbumArtLookup(IEnumerable<IAlbumArtProvider> providers, IConfigurationService config, ILogger<AlbumArtLookup> logger)
    {
        _settings = config.Settings;
        _logger = logger;

        // Order comes from settings, not from registration order, so the chain can be reordered
        // or a source dropped without a rebuild.
        var byName = providers.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
        var ordered = new List<IAlbumArtProvider>();

        foreach (var name in _settings.MusicBubble.ArtLookup ?? Array.Empty<string>())
        {
            if (byName.TryGetValue(name, out var provider))
            {
                ordered.Add(provider);
            }
            else
            {
                _logger.LogWarning("Unknown artLookup source '{Name}' ignored", name);
            }
        }

        _providers = ordered;

        if (_providers.Count == 0)
        {
            _logger.LogInformation("Album art lookup disabled (no sources configured)");
        }
        else
        {
            _logger.LogInformation("Album art lookup order: {Order}", string.Join(" then ", _providers.Select(p => p.Name)));
        }
    }

    /// <summary>True when there is any point starting a lookup at all — used to decide whether the bubble should wait for one.</summary>
    public bool IsAvailable => _providers.Count > 0 && !IsBreakerOpen && NetworkInterface.GetIsNetworkAvailable();

    private bool IsBreakerOpen => DateTime.UtcNow < _breakerOpenUntilUtc;

    /// <summary>
    /// Returns cover art for the track, or null if none of the configured sources has it. Safe to
    /// call for anything: it short-circuits on an empty configuration, a missing network, an open
    /// circuit breaker, or a track already known to have no art anywhere.
    /// </summary>
    public async Task<Bitmap?> TryGetArtAsync(string title, string artist, CancellationToken token)
    {
        if (_providers.Count == 0 || title.Length == 0)
        {
            return null;
        }

        var key = title + "␟" + artist;
        if (_cache.TryGetValue(key, out var cached))
        {
            _logger.LogDebug("Album art cache hit for {Title} ({Result})", title, cached is null ? "known miss" : "hit");
            return cached;
        }

        if (IsBreakerOpen)
        {
            _logger.LogDebug("Skipping art lookup for {Title}: network looked unreachable recently", title);
            return null;
        }

        if (!NetworkInterface.GetIsNetworkAvailable())
        {
            _logger.LogDebug("Skipping art lookup for {Title}: no network", title);
            return null;
        }

        var everySourceAnswered = true;

        foreach (var provider in _providers)
        {
            token.ThrowIfCancellationRequested();

            var result = await provider.TryGetArtAsync(title, artist, token);

            switch (result.Outcome)
            {
                case ArtLookupOutcome.Found when result.Art is not null:
                    _consecutiveTransportFailures = 0;
                    Remember(key, result.Art);
                    return result.Art;

                case ArtLookupOutcome.NotFound:
                    // The service answered; it simply doesn't have this. The network is fine.
                    _consecutiveTransportFailures = 0;
                    break;

                case ArtLookupOutcome.TransportFailure:
                    everySourceAnswered = false;
                    NoteTransportFailure(provider.Name);
                    if (IsBreakerOpen)
                    {
                        return null;
                    }

                    break;
            }
        }

        if (everySourceAnswered)
        {
            // Every catalogue was reached and none of them had this track, so the answer will not
            // change on a replay. Safe to remember and stop asking.
            Remember(key, null);
        }
        else
        {
            // At least one source was never actually heard from. Recording that as "this track has
            // no cover" would let one bad moment condemn a song for the rest of the session — it
            // would show the stand-in on every replay even once the network is perfectly healthy.
            _logger.LogDebug("Not remembering {Title} as coverless: a source was unreachable", title);
        }

        return null;
    }

    private void NoteTransportFailure(string providerName)
    {
        _consecutiveTransportFailures++;

        if (_consecutiveTransportFailures < BreakerTripThreshold)
        {
            return;
        }

        _breakerOpenUntilUtc = DateTime.UtcNow + BreakerCooldown;
        _consecutiveTransportFailures = 0;
        _logger.LogInformation(
            "Album art lookup paused for {Minutes} min after repeated failures (last: {Provider})",
            BreakerCooldown.TotalMinutes,
            providerName);
    }

    private void Remember(string key, Bitmap? art)
    {
        if (_cache.Count >= MaxCachedTracks)
        {
            _cache.Clear();
        }

        _cache[key] = art;
    }
}
