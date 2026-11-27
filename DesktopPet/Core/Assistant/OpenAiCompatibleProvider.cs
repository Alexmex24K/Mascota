using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DesktopPet.Core.Configuration;
using Microsoft.Extensions.Logging;

namespace DesktopPet.Core.Assistant;

/// <summary>
/// The whole provider chain, however many entries it has. Every provider worth using publishes an
/// OpenAI-shaped <c>/chat/completions</c> endpoint, so the only thing that differs between them is
/// a URL, a model name and which key to send: one class, configured once per entry in
/// <c>assistant.providers</c>, instead of a subclass each. Today that list holds a single entry,
/// Groq — adding another is a JSON edit, not a code change.
/// </summary>
public sealed class OpenAiCompatibleProvider : IAssistantProvider
{
    private readonly AssistantProviderSettings _settings;
    private readonly ApiKeyStore _keys;
    private readonly HttpClient _http;
    private readonly TimeSpan _timeout;
    private readonly ILogger _logger;

    public OpenAiCompatibleProvider(
        AssistantProviderSettings settings,
        ApiKeyStore keys,
        HttpClient http,
        TimeSpan timeout,
        ILogger logger)
    {
        _settings = settings;
        _keys = keys;
        _http = http;
        _timeout = timeout;
        _logger = logger;
    }

    public string Name => _settings.Name;

    // Asked of the store every time rather than captured at construction, so a key entered from
    // the setup window takes effect on the next question instead of the next launch.
    public bool IsConfigured => _keys.Has(_settings.Name);

    public Task<AskResult> AskAsync(IReadOnlyList<ChatTurn> context, string prompt, CancellationToken token)
        => AskAsync(context, prompt, null, token);

    public async Task<AskResult> AskAsync(IReadOnlyList<ChatTurn> context, string prompt, string? imageDataUrl, CancellationToken token)
    {
        var apiKey = _keys.For(_settings.Name);
        return apiKey is null
            ? AskResult.NotConfigured
            : await SendAsync(apiKey, context, prompt, imageDataUrl, token);
    }

    /// <summary>
    /// Tries a key that has not been saved yet, by actually spending a request on it. The only
    /// way to know a key works is to use it: the shape of a key proves nothing, and a typo, a
    /// revoked key and a key for the wrong provider all look identical until the service answers.
    /// The probe goes through the ordinary request path, so it spends the configured
    /// <c>maxTokens</c> (700) rather than asking for a single token. That is deliberate: with a
    /// reasoning model the budget is consumed by reasoning first, and capping it at one token
    /// returns an empty completion — which this code cannot tell apart from a bad key, so a
    /// perfectly good key would be rejected at setup.
    /// </summary>
    public Task<AskResult> TryKeyAsync(string candidateKey, CancellationToken token)
    {
        return SendAsync(candidateKey.Trim(), Array.Empty<ChatTurn>(), "Responde solo OK.", null, token);
    }

    /// <summary>
    /// Queries the provider's <c>/models</c> endpoint using <paramref name="apiKey"/> and returns
    /// only the chat-capable model IDs enabled for that token (stripping Gemini's <c>models/</c>
    /// prefix and filtering out non-chat models such as embeddings, image/video, or TTS).
    /// </summary>
    public async Task<IReadOnlyList<string>> ListModelsAsync(string apiKey, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return Array.Empty<string>();
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{_settings.BaseUrl.TrimEnd('/')}/models");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());

            using var response = await _http.SendAsync(request, timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogDebug("{Provider}: /models returned HTTP {Status}", Name, (int)response.StatusCode);
                return Array.Empty<string>();
            }

            var body = await response.Content.ReadAsStringAsync(timeout.Token);
            return ParseChatModels(body, Name);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "{Provider}: could not list models", Name);
            return Array.Empty<string>();
        }
    }

    /// <summary>
    /// Priority order for the top 3 lightweight Gemini models when filtering the token's enabled
    /// catalogue, newest and fastest first.
    /// </summary>
    private static readonly string[] GeminiLightweightPriority =
    {
        "gemini-3.5-flash-lite",
        "gemini-3.8-flash",
        "gemini-3.6-flash",
        "gemini-3.1-flash-lite",
        "gemini-2.5-flash-lite",
        "gemini-2.5-flash",
        "gemini-2.0-flash-lite",
        "gemini-2.0-flash",
    };

    private static readonly string[] Gemini4Priority =
    {
        "gemini-4-hydrogen",
        "gemini-4-neon",
        "gemini-4-carbon",
    };

    internal static IReadOnlyList<string> ParseChatModels(string body, string providerName = "")
    {
        using var doc = JsonDocument.Parse(body);
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<string>();
        }

        var models = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in data.EnumerateArray())
        {
            if (!item.TryGetProperty("id", out var idProp) || idProp.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var id = (idProp.GetString() ?? string.Empty).Trim();
            if (id.StartsWith("models/", StringComparison.OrdinalIgnoreCase))
            {
                id = id["models/".Length..];
            }

            if (id.Length == 0 || !IsChatModelId(id) || !seen.Add(id))
            {
                continue;
            }

            models.Add(id);
        }

        if (string.Equals(providerName, "gemini", StringComparison.OrdinalIgnoreCase))
        {
            return FilterGeminiCurated(models);
        }

        models.Sort(StringComparer.OrdinalIgnoreCase);
        return models;
    }

    /// <summary>
    /// Keeps only the new Gemini 4 family plus the top 3 lightweight models that are actually
    /// enabled for the caller's token, avoiding dozens of legacy/preview entries in the dropdown.
    /// </summary>
    private static IReadOnlyList<string> FilterGeminiCurated(List<string> enabledModels)
    {
        var result = new List<string>();
        var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. All enabled Gemini 4 models (canonical order first, then any other gemini-4* variants)
        foreach (var preferred in Gemini4Priority)
        {
            var match = enabledModels.Find(m => string.Equals(m, preferred, StringComparison.OrdinalIgnoreCase));
            if (match is not null && added.Add(match))
            {
                result.Add(match);
            }
        }

        foreach (var model in enabledModels)
        {
            if (model.StartsWith("gemini-4", StringComparison.OrdinalIgnoreCase) && added.Add(model))
            {
                result.Add(model);
            }
        }

        // 2. Top 3 enabled lightweight models
        var lightCount = 0;
        foreach (var preferred in GeminiLightweightPriority)
        {
            if (lightCount >= 3)
            {
                break;
            }

            var match = enabledModels.Find(m =>
                string.Equals(m, preferred, StringComparison.OrdinalIgnoreCase) ||
                m.StartsWith(preferred + "-", StringComparison.OrdinalIgnoreCase));
            if (match is not null && added.Add(match))
            {
                result.Add(match);
                lightCount++;
            }
        }

        // Fallback: if the token has other flash/lite models not in the known list, fill up to 3
        if (lightCount < 3)
        {
            foreach (var model in enabledModels)
            {
                if (lightCount >= 3)
                {
                    break;
                }

                if ((model.Contains("flash-lite", StringComparison.OrdinalIgnoreCase) ||
                     model.Contains("flash", StringComparison.OrdinalIgnoreCase)) &&
                    added.Add(model))
                {
                    result.Add(model);
                    lightCount++;
                }
            }
        }

        return result;
    }

    private static bool IsChatModelId(string id)
    {
        var lower = id.ToLowerInvariant();
        return !lower.Contains("embedding")
            && !lower.Contains("imagen")
            && !lower.Contains("veo")
            && !lower.Contains("whisper")
            && !lower.Contains("tts")
            && !lower.Contains("moderation")
            && !lower.Contains("aqa")
            && !lower.Contains("text-bison")
            && !lower.Contains("lyria")
            && !lower.Contains("music");
    }

    private async Task<AskResult> SendAsync(string apiKey, IReadOnlyList<ChatTurn> context, string prompt, string? imageDataUrl, CancellationToken token)
    {
        HttpResponseMessage response;
        string payload;

        try
        {
            payload = BuildPayload(context, prompt, imageDataUrl);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "{Provider}: could not build the request", Name);
            return AskResult.Rejected("malformed request");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(_timeout);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{_settings.BaseUrl.TrimEnd('/')}/chat/completions")
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json"),
            };

            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            response = await _http.SendAsync(request, timeout.Token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("{Provider}: request timed out after {Seconds}s", Name, _timeout.TotalSeconds);
            return AskResult.Unreachable($"timeout ({_timeout.TotalSeconds:0}s)");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "{Provider}: unreachable", Name);
            return AskResult.Unreachable(ex.Message);
        }

        using (response)
        {
            string body;
            try
            {
                // The linked token, not CancellationToken.None: a server that sends its headers
                // and then holds the body open forever used to hang here past every timeout, and
                // the pet sat on "Pensando..." for the rest of the session with nothing in the
                // log. The headers arriving are not a promise that the body ever will.
                body = await response.Content.ReadAsStringAsync(timeout.Token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "{Provider}: gave up reading the response body", Name);
                return AskResult.Unreachable("timeout");
            }

            if (!response.IsSuccessStatusCode)
            {
                // 5xx means the service itself stumbled and the next provider is worth a try for
                // the same reason a timeout is; 4xx is a considered "no" — bad key, spent quota,
                // retired model — and re-sending it anywhere else changes nothing about this one.
                var detail = $"HTTP {(int)response.StatusCode} {Summarise(body)}";
                _logger.LogWarning("{Provider}: refused — {Detail}", Name, detail);

                if (response.StatusCode >= HttpStatusCode.InternalServerError)
                {
                    return AskResult.Unreachable(detail);
                }

                // Only 401/403 actually say anything about the key. Everything else in the 4xx
                // range is about the request — a retired model answers 404, and reporting that as
                // "your key was rejected" sends the user off to generate a replacement for a key
                // that was working perfectly, which is exactly what happened with
                // llama-3.3-70b-versatile once Groq withdrew it.
                var isAuthProblem = response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden;
                return isAuthProblem
                    ? AskResult.Rejected(detail)
                    : AskResult.BadRequest(detail);
            }

            string? answer;
            try
            {
                answer = ExtractAnswer(body);
            }
            catch (Exception ex)
            {
                // A 200 is not a promise of JSON. A captive portal, a proxy error page or a
                // misconfigured base URL all answer 200 with HTML, and JsonDocument.Parse threw
                // straight through AssistantService and left the bubble stuck. Treat it as this
                // provider saying something unusable, which is what it is.
                _logger.LogDebug(ex, "{Provider}: could not parse the response body", Name);
                return AskResult.Rejected("respuesta no válida");
            }

            if (string.IsNullOrWhiteSpace(answer))
            {
                _logger.LogDebug("{Provider}: answered with nothing usable", Name);
                return AskResult.Rejected("empty answer");
            }

            return AskResult.Answered(CleanUp(answer));
        }
    }

    private string BuildPayload(IReadOnlyList<ChatTurn> context, string prompt, string? imageDataUrl = null)
    {
        var buffer = new System.IO.MemoryStream();
        var effectiveMaxTokens = _settings.MaxTokens;
        if (!string.IsNullOrWhiteSpace(_settings.ReasoningEffort) && effectiveMaxTokens < 2048)
        {
            effectiveMaxTokens = 2048;
        }

        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("model", _settings.Model);
            json.WriteNumber("max_tokens", effectiveMaxTokens);
            json.WriteNumber("temperature", _settings.Temperature);

            if (!string.IsNullOrWhiteSpace(_settings.ReasoningEffort))
            {
                json.WriteString("reasoning_effort", _settings.ReasoningEffort);
            }

            json.WriteStartArray("messages");

            if (!string.IsNullOrWhiteSpace(_settings.SystemPrompt))
            {
                WriteMessage(json, "system", _settings.SystemPrompt);
            }

            foreach (var turn in context)
            {
                WriteMessage(json, turn.Role, turn.Content);
            }

            if (string.IsNullOrWhiteSpace(imageDataUrl))
            {
                WriteMessage(json, ChatTurn.User, prompt);
            }
            else
            {
                WriteMultimodalUserMessage(json, prompt, imageDataUrl);
            }

            json.WriteEndArray();
            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static void WriteMessage(Utf8JsonWriter json, string role, string content)
    {
        json.WriteStartObject();
        json.WriteString("role", role);
        json.WriteString("content", content);
        json.WriteEndObject();
    }

    private static void WriteMultimodalUserMessage(Utf8JsonWriter json, string prompt, string imageDataUrl)
    {
        json.WriteStartObject();
        json.WriteString("role", ChatTurn.User);
        json.WriteStartArray("content");

        json.WriteStartObject();
        json.WriteString("type", "text");
        json.WriteString("text", prompt);
        json.WriteEndObject();

        json.WriteStartObject();
        json.WriteString("type", "image_url");
        json.WriteStartObject("image_url");
        json.WriteString("url", imageDataUrl);
        json.WriteEndObject();
        json.WriteEndObject();

        json.WriteEndArray();
        json.WriteEndObject();
    }

    private static string? ExtractAnswer(string body)
    {
        using var document = JsonDocument.Parse(body);

        if (!document.RootElement.TryGetProperty("choices", out var choices) ||
            choices.ValueKind != JsonValueKind.Array ||
            choices.GetArrayLength() == 0)
        {
            return null;
        }

        var first = choices[0];
        return first.TryGetProperty("message", out var message) && message.TryGetProperty("content", out var content)
            ? content.GetString()
            : null;
    }

    /// <summary>
    /// Strips a leading chain-of-thought block. Well-behaved models put their reasoning in a
    /// separate field that is simply never read here, but some emit it inline wrapped in think
    /// tags, and that belongs nowhere near a speech bubble.
    /// </summary>
    private static string CleanUp(string answer)
    {
        const string open = "<think>";
        const string close = "</think>";

        var end = answer.IndexOf(close, StringComparison.OrdinalIgnoreCase);
        if (answer.TrimStart().StartsWith(open, StringComparison.OrdinalIgnoreCase) && end >= 0)
        {
            answer = answer[(end + close.Length)..];
        }

        return answer.Trim();
    }

    /// <summary>Trims an error body down to something a log line can carry without becoming a wall of JSON.</summary>
    private static string Summarise(string body)
    {
        var flattened = body.Replace('\n', ' ').Replace('\r', ' ').Trim();
        return flattened.Length <= 200 ? flattened : flattened[..200] + "…";
    }
}
