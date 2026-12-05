using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using DesktopPet.Core.Actions;
using Microsoft.Extensions.Logging;

namespace DesktopPet.Services;

/// <summary>
/// Lightweight web research service:
/// - DuckDuckGo HTML search (no API key required) so the assistant can research real-time facts and links.
/// - Clean webpage reader (strips scripts/styles/HTML, caps at 5.5 KB) for summarizing guides.
/// - Fast first-video YouTube resolver for instant direct playback.
/// </summary>
public sealed class WebResearchService
{
    private static readonly Regex DdgLinkRegex = new(
        @"<a[^>]+class=""result__a""[^>]+href=""(?<href>[^""]+)""[^>]*>(?<title>[\s\S]*?)</a>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex DdgSnippetRegex = new(
        @"<a[^>]+class=""result__snippet""[^>]*>(?<snip>[\s\S]*?)</a>|<div[^>]+class=""result__snippet""[^>]*>(?<snip>[\s\S]*?)</div>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex YoutubeVideoIdRegex = new(
        @"""videoId""\s*:\s*""(?<id>[A-Za-z0-9_\-]{11})""",
        RegexOptions.Compiled);

    private static readonly Regex StripBlocksRegex = new(
        @"<(script|style|noscript|svg|header|footer|nav)\b[^>]*>[\s\S]*?</\1>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex HtmlTagRegex = new(@"<[^>]+>", RegexOptions.Compiled);
    private static readonly Regex WhitespaceRegex = new(@"\s+", RegexOptions.Compiled);

    private readonly HttpClient _http;
    private readonly ILogger<WebResearchService> _logger;

    public WebResearchService(HttpClient http, ILogger<WebResearchService> logger)
    {
        _http = http;
        _logger = logger;
    }

    public async Task<string> SearchWebAsync(string query, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return "Sin consulta de busqueda.";
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
        cts.CancelAfter(TimeSpan.FromSeconds(6));

        try
        {
            var url = $"https://html.duckduckgo.com/html/?q={Uri.EscapeDataString(query.Trim())}";
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) DesktopPet/1.1");

            using var resp = await _http.SendAsync(req, cts.Token);
            if (!resp.IsSuccessStatusCode)
            {
                return $"No pude buscar en la web (HTTP {(int)resp.StatusCode}).";
            }

            var html = await resp.Content.ReadAsStringAsync(cts.Token);
            var links = DdgLinkRegex.Matches(html);
            var snippets = DdgSnippetRegex.Matches(html);

            if (links.Count == 0)
            {
                return $"No encontre resultados web claros para '{query}'.";
            }

            var sb = new StringBuilder();
            var count = Math.Min(5, links.Count);
            for (var i = 0; i < count; i++)
            {
                var rawHref = WebUtility.HtmlDecode(links[i].Groups["href"].Value);
                var resolvedUrl = UnwrapDuckDuckGoRedirect(rawHref);
                var title = CleanHtml(links[i].Groups["title"].Value);
                var snippet = i < snippets.Count ? CleanHtml(snippets[i].Groups["snip"].Value) : string.Empty;

                sb.AppendLine($"{i + 1}. {title}");
                if (resolvedUrl.Length > 0) sb.AppendLine($"   URL: {resolvedUrl}");
                if (snippet.Length > 0) sb.AppendLine($"   Resumen: {snippet}");
            }

            return sb.ToString().Trim();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Web search failed for {Query}", query);
            return $"Error buscando en la web: {ex.Message}";
        }
    }

    public async Task<string> FetchWebpageTextAsync(string url, CancellationToken token)
    {
        if (!ActionSafetyPolicy.IsSafeHttpUrl(url))
        {
            return "URL no permitida.";
        }

        var normalized = url.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? url.Trim() : "https://" + url.Trim();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
        cts.CancelAfter(TimeSpan.FromSeconds(6));

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, normalized);
            req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) DesktopPet/1.1");
            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            if (!resp.IsSuccessStatusCode)
            {
                return $"No pude leer la pagina (HTTP {(int)resp.StatusCode}).";
            }

            var html = await resp.Content.ReadAsStringAsync(cts.Token);
            var clean = CleanHtml(StripBlocksRegex.Replace(html, " "));
            return clean.Length <= 5500 ? clean : clean[..5500] + "…";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "FetchWebpage failed for {Url}", normalized);
            return $"No pude leer la pagina: {ex.Message}";
        }
    }

    public async Task<string> ResolveFirstYoutubeVideoUrlAsync(string query, CancellationToken token)
    {
        var fallback = $"https://www.youtube.com/results?search_query={Uri.EscapeDataString(query.Trim())}";
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
        cts.CancelAfter(TimeSpan.FromSeconds(3.5));

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, fallback);
            req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) DesktopPet/1.1");
            using var resp = await _http.SendAsync(req, cts.Token);
            if (!resp.IsSuccessStatusCode)
            {
                return fallback;
            }

            var html = await resp.Content.ReadAsStringAsync(cts.Token);
            var match = YoutubeVideoIdRegex.Match(html);
            return match.Success
                ? $"https://www.youtube.com/watch?v={match.Groups["id"].Value}"
                : fallback;
        }
        catch
        {
            return fallback;
        }
    }

    private static string UnwrapDuckDuckGoRedirect(string href)
    {
        if (href.StartsWith("//", StringComparison.Ordinal))
        {
            href = "https:" + href;
        }

        if (Uri.TryCreate(href, UriKind.Absolute, out var uri) && uri.Query.Contains("uddg=", StringComparison.OrdinalIgnoreCase))
        {
            var idx = uri.Query.IndexOf("uddg=", StringComparison.OrdinalIgnoreCase) + 5;
            var amp = uri.Query.IndexOf('&', idx);
            var encoded = amp > idx ? uri.Query[idx..amp] : uri.Query[idx..];
            var decoded = Uri.UnescapeDataString(encoded);
            if (ActionSafetyPolicy.IsSafeHttpUrl(decoded))
            {
                return decoded;
            }
        }

        return ActionSafetyPolicy.IsSafeHttpUrl(href) ? href : string.Empty;
    }

    private static string CleanHtml(string raw)
    {
        var stripped = HtmlTagRegex.Replace(raw, " ");
        var decoded = WebUtility.HtmlDecode(stripped);
        return WhitespaceRegex.Replace(decoded, " ").Trim();
    }
}
