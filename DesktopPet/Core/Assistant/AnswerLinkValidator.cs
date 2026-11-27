using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace DesktopPet.Core.Assistant;

/// <summary>
/// Checks whether a URL cited from memory by an LLM actually resolves before offering it as a
/// clickable link in the answer bubble.
/// </summary>
public interface IAnswerLinkValidator
{
    Task<bool> IsReachableAsync(string url, CancellationToken token);
}

/// <summary>
/// Lightweight HEAD-first reachability probe (with a headers-only GET fallback for servers that
/// reject HEAD with 405/501). Uses a short timeout so a slow site never noticeably delays the
/// answer bubble, and treats 404/410/5xx/network errors as dead links while allowing 403
/// (bot-protected pages that open fine in a real browser).
/// </summary>
public sealed class AnswerLinkValidator : IAnswerLinkValidator
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(2.5);

    private readonly HttpClient _http;
    private readonly TimeSpan _timeout;
    private readonly ILogger<AnswerLinkValidator> _logger;

    public AnswerLinkValidator(HttpClient http, ILogger<AnswerLinkValidator> logger, TimeSpan? timeout = null)
    {
        _http = http;
        _logger = logger;
        _timeout = timeout ?? DefaultTimeout;
    }

    public async Task<bool> IsReachableAsync(string url, CancellationToken token)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return false;
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token);
        linked.CancelAfter(_timeout);

        try
        {
            var status = await ProbeAsync(HttpMethod.Head, uri, linked.Token);
            if (status is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented)
            {
                status = await ProbeAsync(HttpMethod.Get, uri, linked.Token);
            }

            var ok = IsAcceptable(status);
            if (!ok)
            {
                _logger.LogInformation("Cited URL {Url} returned HTTP {Status}; discarding link", url, (int)status);
            }

            return ok;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogInformation(ex, "Cited URL {Url} could not be reached; discarding link", url);
            return false;
        }
    }

    private async Task<HttpStatusCode> ProbeAsync(HttpMethod method, Uri uri, CancellationToken token)
    {
        using var request = new HttpRequestMessage(method, uri);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        return response.StatusCode;
    }

    private static bool IsAcceptable(HttpStatusCode status)
    {
        var code = (int)status;
        if (code is >= 200 and < 400)
        {
            return true;
        }

        // Many real websites (Cloudflare, Medium, docs behind WAF) answer 403/401 to automated
        // probes while loading normally in the user's browser; 404/410 and 5xx are dead links.
        return status is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized;
    }
}
