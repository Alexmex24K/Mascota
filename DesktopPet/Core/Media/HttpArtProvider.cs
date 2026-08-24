using System;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Microsoft.Extensions.Logging;

namespace DesktopPet.Core.Media;

/// <summary>
/// Shared plumbing for the catalogue lookups: one search request, one image download, both on a
/// short leash, and every failure mode flattened into an <see cref="ArtResult"/> so the caller
/// never has to catch anything. Subclasses only supply the URL and how to read the answer.
/// </summary>
public abstract class HttpArtProvider : IAlbumArtProvider
{
    /// <summary>
    /// Ceiling for each individual network operation. Measured worst case on a healthy connection
    /// is 441ms for a search and 220ms for an image, so this leaves roughly double the room a
    /// good request needs — enough to ride out a bad moment without turning one into a stall.
    /// </summary>
    protected static readonly TimeSpan OperationTimeout = TimeSpan.FromMilliseconds(800);

    private readonly HttpClient _http;

    protected HttpArtProvider(HttpClient http, ILogger logger)
    {
        _http = http;
        Logger = logger;
    }

    protected ILogger Logger { get; }

    public abstract string Name { get; }

    /// <summary>Builds the search URL for this catalogue.</summary>
    protected abstract string BuildSearchUrl(string title, string artist);

    /// <summary>
    /// Picks the artwork URL out of a search response, or null when nothing in it is actually the
    /// track being looked for. Implementations run every candidate past <see cref="TrackMatch"/>.
    /// </summary>
    protected abstract string? SelectArtworkUrl(JsonDocument response, string title, string artist);

    public async Task<ArtResult> TryGetArtAsync(string title, string artist, CancellationToken token)
    {
        string? artworkUrl;

        try
        {
            var json = await GetStringAsync(BuildSearchUrl(title, artist), token);
            using var document = JsonDocument.Parse(json);
            artworkUrl = SelectArtworkUrl(document, title, artist);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // The track changed underneath us; not this provider's failure.
            throw;
        }
        catch (Exception ex)
        {
            Logger.LogDebug(ex, "{Provider}: search failed for {Title}", Name, title);
            return ArtResult.TransportFailure;
        }

        if (artworkUrl is null)
        {
            Logger.LogDebug("{Provider}: nothing matching {Artist} - {Title}", Name, artist, title);
            return ArtResult.NotFound;
        }

        try
        {
            var bytes = await GetBytesAsync(artworkUrl, token);
            using var memory = new MemoryStream(bytes);
            var bitmap = new Bitmap(memory);
            Logger.LogDebug("{Provider}: got {W}x{H} artwork for {Title}", Name, bitmap.PixelSize.Width, bitmap.PixelSize.Height, title);
            return ArtResult.Found(bitmap);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Logger.LogDebug(ex, "{Provider}: could not download artwork for {Title}", Name, title);
            return ArtResult.TransportFailure;
        }
    }

    private async Task<string> GetStringAsync(string url, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(OperationTimeout);
        return await _http.GetStringAsync(url, timeout.Token);
    }

    private async Task<byte[]> GetBytesAsync(string url, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(OperationTimeout);
        return await _http.GetByteArrayAsync(url, timeout.Token);
    }
}
