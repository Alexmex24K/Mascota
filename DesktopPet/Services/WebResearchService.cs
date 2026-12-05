using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using DesktopPet.Core.Actions;
using Microsoft.Extensions.Logging;

namespace DesktopPet.Services;

/// <summary>
/// Reliable, zero-CAPTCHA web research service built on official public JSON APIs:
/// - Wikipedia REST/Action Search API (Spanish + English fallback) for definitions, guides & links.
/// - DuckDuckGo Instant Answer JSON API for structured summaries and official URLs.
/// - Clean webpage reader (strips scripts/styles/HTML, caps at 5.5 KB) for summarizing guides.
/// - Fast first-video YouTube resolver for direct playback.
/// </summary>
public sealed class WebResearchService
{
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

        var q = query.Trim();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
        cts.CancelAfter(TimeSpan.FromSeconds(6));

        var results = new List<string>();

        // Query DuckDuckGo Instant Answer JSON API + Spanish Wikipedia API in parallel.
        var ddgTask = QueryDuckDuckGoApiAsync(q, cts.Token);
        var wikiEsTask = QueryWikipediaAsync("es", q, cts.Token);
        await Task.WhenAll(ddgTask, wikiEsTask);

        results.AddRange(await ddgTask);
        results.AddRange(await wikiEsTask);

        if (results.Count == 0)
        {
            results.AddRange(await QueryWikipediaAsync("en", q, cts.Token));
        }

        if (results.Count == 0)
        {
            var googleUrl = $"https://www.google.com/search?q={Uri.EscapeDataString(q)}";
            return $"No encontre resumen directo para '{q}'. Puedes buscarlo en {googleUrl}";
        }

        var sb = new StringBuilder();
        for (var i = 0; i < Math.Min(6, results.Count); i++)
        {
            sb.AppendLine($"{i + 1}. {results[i]}");
        }

        return sb.ToString().Trim();
    }

    private async Task<List<string>> QueryDuckDuckGoApiAsync(string query, CancellationToken token)
    {
        var list = new List<string>();
        try
        {
            var url = $"https://api.duckduckgo.com/?q={Uri.EscapeDataString(query)}&format=json&no_html=1&skip_disambig=1";
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("User-Agent", "DesktopPet/1.1 (+desktop assistant)");
            using var resp = await _http.SendAsync(req, token);
            if (!resp.IsSuccessStatusCode) return list;

            var body = await resp.Content.ReadAsStringAsync(token);
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;

            var abs = root.TryGetProperty("AbstractText", out var absProp) ? absProp.GetString() : null;
            var absUrl = root.TryGetProperty("AbstractURL", out var urlProp) ? urlProp.GetString() : null;
            var heading = root.TryGetProperty("Heading", out var headProp) ? headProp.GetString() : query;
            if (!string.IsNullOrWhiteSpace(abs))
            {
                list.Add($"{heading}: {abs} ({absUrl})");
            }

            if (root.TryGetProperty("RelatedTopics", out var topics) && topics.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in topics.EnumerateArray())
                {
                    if (list.Count >= 3) break;
                    if (item.TryGetProperty("Text", out var tProp) && item.TryGetProperty("FirstURL", out var uProp))
                    {
                        var text = tProp.GetString();
                        var link = uProp.GetString();
                        if (!string.IsNullOrWhiteSpace(text))
                        {
                            list.Add($"{text} ({link})");
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "DDG API search failed for {Query}", query);
        }

        return list;
    }

    private async Task<List<string>> QueryWikipediaAsync(string lang, string query, CancellationToken token)
    {
        var list = new List<string>();
        try
        {
            var url = $"https://{lang}.wikipedia.org/w/api.php?action=query&list=search&srsearch={Uri.EscapeDataString(query)}&utf8=&format=json&srlimit=4";
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("User-Agent", "DesktopPet/1.1 (+https://github.com/Alexmex24K/Mascota)");
            using var resp = await _http.SendAsync(req, token);
            if (!resp.IsSuccessStatusCode) return list;

            var body = await resp.Content.ReadAsStringAsync(token);
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("query", out var qEl) ||
                !qEl.TryGetProperty("search", out var arr) ||
                arr.ValueKind != JsonValueKind.Array)
            {
                return list;
            }

            foreach (var item in arr.EnumerateArray())
            {
                var title = item.TryGetProperty("title", out var tProp) ? tProp.GetString() : null;
                var snip = item.TryGetProperty("snippet", out var sProp) ? CleanHtml(sProp.GetString() ?? string.Empty) : string.Empty;
                if (string.IsNullOrWhiteSpace(title)) continue;
                var pageUrl = $"https://{lang}.wikipedia.org/wiki/{Uri.EscapeDataString(title.Replace(' ', '_'))}";
                list.Add($"{title} — {snip} (URL: {pageUrl})");
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Wikipedia {Lang} search failed for {Query}", lang, query);
        }

        return list;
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

    private static string CleanHtml(string raw)
    {
        var stripped = HtmlTagRegex.Replace(raw, " ");
        var decoded = WebUtility.HtmlDecode(stripped);
        return WhitespaceRegex.Replace(decoded, " ").Trim();
    }
}
