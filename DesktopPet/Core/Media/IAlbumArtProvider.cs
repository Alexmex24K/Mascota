using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;

namespace DesktopPet.Core.Media;

/// <summary>How an art lookup ended. The distinction matters: a track genuinely absent from a catalogue must not be allowed to trip the circuit breaker that exists to detect a dead network.</summary>
public enum ArtLookupOutcome
{
    /// <summary>Found artwork that passed the match check.</summary>
    Found,

    /// <summary>The service answered, but had nothing for this track — or nothing that was actually this track.</summary>
    NotFound,

    /// <summary>The service could not be reached at all: timeout, DNS failure, refused connection, 5xx.</summary>
    TransportFailure,
}

public readonly record struct ArtResult(ArtLookupOutcome Outcome, Bitmap? Art)
{
    public static readonly ArtResult NotFound = new(ArtLookupOutcome.NotFound, null);
    public static readonly ArtResult TransportFailure = new(ArtLookupOutcome.TransportFailure, null);

    public static ArtResult Found(Bitmap art) => new(ArtLookupOutcome.Found, art);
}

/// <summary>
/// One catalogue that can be asked what a song's cover looks like. Implementations are expected
/// to come up empty often and are never allowed to throw — <see cref="AlbumArtLookup"/> walks
/// them in order and only needs to know whether to try the next one.
/// </summary>
public interface IAlbumArtProvider
{
    /// <summary>Short name as written in <c>musicBubble.artLookup</c> and in the logs.</summary>
    string Name { get; }

    Task<ArtResult> TryGetArtAsync(string title, string artist, CancellationToken token);
}
