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
            : await SendAsync(apiKey, context, prompt, imageDataUrl, stream: false, fastMode: false, onPartialAnswer: null, token);
    }

    public async Task<AskResult> AskStreamAsync(
        IReadOnlyList<ChatTurn> context,
        string prompt,
        string? imageDataUrl,
        Action<string> onPartialAnswer,
        CancellationToken token,
        bool fastMode = false)
    {
        var apiKey = _keys.For(_settings.Name);
        return apiKey is null
            ? AskResult.NotConfigured
            : await SendAsync(apiKey, context, prompt, imageDataUrl, stream: true, fastMode: fastMode, onPartialAnswer: onPartialAnswer, token);
    }

    /// <summary>
    /// Performs a lightweight silent HEAD request at app startup to warm up DNS + TLS/HTTP2
    /// connection pooling before the user asks their first question.
    /// </summary>
    public async Task WarmUpConnectionAsync(CancellationToken token)
    {
        if (!IsConfigured || string.IsNullOrWhiteSpace(_settings.BaseUrl))
        {
            return;
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
        cts.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Head, _settings.BaseUrl.TrimEnd('/'));
            using var _ = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        }
        catch
        {
            // Pure optimization; swallow any error silently.
        }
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
        return SendAsync(candidateKey.Trim(), Array.Empty<ChatTurn>(), "Responde solo OK.", null, stream: false, fastMode: false, onPartialAnswer: null, token, allowFallback: false);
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

    private const string GeminiFastFallbackModel = "gemini-3.5-flash-lite";
    private const string GeminiSecondaryFallbackModel = "gemini-3.8-flash";
    private static readonly TimeSpan PrimaryModelWithFallbackTimeout = TimeSpan.FromSeconds(22);

    private async Task<AskResult> SendAsync(
        string apiKey,
        IReadOnlyList<ChatTurn> context,
        string prompt,
        string? imageDataUrl,
        bool stream,
        bool fastMode,
        Action<string>? onPartialAnswer,
        CancellationToken token,
        string? effortOverride = null,
        string? modelOverride = null,
        bool allowFallback = true)
    {
        HttpResponseMessage response;
        string payload;
        var effectiveModel = ResolveEffectiveModel(Name, _settings.Model, fastMode, modelOverride);
        var effectiveEffort = ResolveEffectiveEffort(effectiveModel, _settings.ReasoningEffort, fastMode, effortOverride);

        try
        {
            payload = BuildPayload(context, prompt, imageDataUrl, stream, effectiveEffort, effectiveModel);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "{Provider}: could not build the request", Name);
            return AskResult.Rejected("malformed request");
        }

        var nextFallback = allowFallback ? ResolveFallbackModel(Name, effectiveModel, modelOverride) : null;
        var attemptTimeout = nextFallback is not null && _timeout > PrimaryModelWithFallbackTimeout
            ? PrimaryModelWithFallbackTimeout
            : _timeout;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(attemptTimeout);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{_settings.BaseUrl.TrimEnd('/')}/chat/completions")
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json"),
            };

            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            if (stream)
            {
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
            }

            var completion = stream
                ? HttpCompletionOption.ResponseHeadersRead
                : HttpCompletionOption.ResponseContentRead;
            response = await _http.SendAsync(request, completion, timeout.Token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("{Provider}: {Model} timed out after {Seconds:0}s", Name, effectiveModel, attemptTimeout.TotalSeconds);
            if (nextFallback is not null)
            {
                _logger.LogInformation("{Provider}: falling back from {From} to {To} after timeout", Name, effectiveModel, nextFallback);
                return await SendAsync(apiKey, context, prompt, imageDataUrl, stream, fastMode: true, onPartialAnswer, token, effortOverride: null, modelOverride: nextFallback);
            }

            return AskResult.Unreachable($"timeout ({attemptTimeout.TotalSeconds:0}s)");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "{Provider}: unreachable ({Model})", Name, effectiveModel);
            return AskResult.Unreachable(ex.Message);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                string errorBody;
                try
                {
                    errorBody = await response.Content.ReadAsStringAsync(timeout.Token);
                }
                catch
                {
                    errorBody = string.Empty;
                }

                var detail = $"HTTP {(int)response.StatusCode} {Summarise(errorBody)}";
                _logger.LogWarning("{Provider}: {Model} refused — {Detail}", Name, effectiveModel, detail);

                // Automatic fallback: if fast mode requested "minimal" and this model rejects
                // MINIMAL thinking level with HTTP 400, retry cleanly with "low" once.
                if (fastMode &&
                    response.StatusCode == HttpStatusCode.BadRequest &&
                    string.Equals(effectiveEffort, "minimal", StringComparison.OrdinalIgnoreCase) &&
                    effortOverride is null &&
                    (errorBody.Contains("MINIMAL", StringComparison.OrdinalIgnoreCase) ||
                     errorBody.Contains("Thinking level", StringComparison.OrdinalIgnoreCase) ||
                     errorBody.Contains("reasoning_effort", StringComparison.OrdinalIgnoreCase)))
                {
                    _logger.LogInformation("{Provider}: model {Model} rejected 'minimal' effort; retrying with 'low'", Name, effectiveModel);
                    return await SendAsync(apiKey, context, prompt, imageDataUrl, stream, fastMode: false, onPartialAnswer, token, effortOverride: "low", modelOverride: effectiveModel);
                }

                // Automatic Gemini fallback on transient server overload (5xx / 429) or retired model (404).
                if (nextFallback is not null &&
                    (response.StatusCode >= HttpStatusCode.InternalServerError ||
                     response.StatusCode == HttpStatusCode.TooManyRequests ||
                     response.StatusCode == HttpStatusCode.NotFound))
                {
                    _logger.LogInformation("{Provider}: falling back from {From} to {To} after HTTP {Status}", Name, effectiveModel, nextFallback, (int)response.StatusCode);
                    return await SendAsync(apiKey, context, prompt, imageDataUrl, stream, fastMode: true, onPartialAnswer, token, effortOverride: null, modelOverride: nextFallback);
                }

                if (response.StatusCode >= HttpStatusCode.InternalServerError)
                {
                    return AskResult.Unreachable(detail);
                }

                var isAuthProblem = response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden;
                return isAuthProblem
                    ? AskResult.Rejected(detail)
                    : AskResult.BadRequest(detail);
            }

            var contentType = response.Content.Headers.ContentType?.MediaType ?? string.Empty;
            if (stream && contentType.Contains("text/event-stream", StringComparison.OrdinalIgnoreCase))
            {
                return await ReadSseStreamAsync(response, onPartialAnswer, token, timeout.Token);
            }

            string body;
            try
            {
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

            string? answer;
            try
            {
                answer = ExtractAnswer(body);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "{Provider}: could not parse the response body", Name);
                return AskResult.Rejected("respuesta no válida");
            }

            if (string.IsNullOrWhiteSpace(answer))
            {
                _logger.LogDebug("{Provider}: answered with nothing usable", Name);
                return AskResult.Rejected("empty answer");
            }

            var cleaned = CleanUp(answer);
            onPartialAnswer?.Invoke(cleaned);
            return AskResult.Answered(cleaned);
        }
    }

    private async Task<AskResult> ReadSseStreamAsync(
        HttpResponseMessage response,
        Action<string>? onPartialAnswer,
        CancellationToken callerToken,
        CancellationToken timeoutToken)
    {
        var raw = new StringBuilder();
        var lastVisibleLength = 0;

        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(timeoutToken);
            using var reader = new System.IO.StreamReader(stream, Encoding.UTF8);

            while (true)
            {
                var line = await reader.ReadLineAsync(timeoutToken);
                if (line is null)
                {
                    break;
                }

                var delta = ExtractStreamDelta(line);
                if (delta is null)
                {
                    if (line.Trim().Equals("data: [DONE]", StringComparison.OrdinalIgnoreCase))
                    {
                        break;
                    }

                    continue;
                }

                raw.Append(delta);
                if (onPartialAnswer is not null)
                {
                    var visible = StripLiveThinkBlock(raw.ToString());
                    if (visible.Length > lastVisibleLength)
                    {
                        lastVisibleLength = visible.Length;
                        onPartialAnswer(visible);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (callerToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            // If we already streamed meaningful text before hitting the timeout, keep it.
            var partial = CleanUp(raw.ToString());
            if (!string.IsNullOrWhiteSpace(partial))
            {
                return AskResult.Answered(partial);
            }

            _logger.LogWarning("{Provider}: stream timed out after {Seconds}s", Name, _timeout.TotalSeconds);
            return AskResult.Unreachable($"timeout ({_timeout.TotalSeconds:0}s)");
        }
        catch (Exception ex)
        {
            var partial = CleanUp(raw.ToString());
            if (!string.IsNullOrWhiteSpace(partial))
            {
                return AskResult.Answered(partial);
            }

            _logger.LogDebug(ex, "{Provider}: stream interrupted", Name);
            return AskResult.Unreachable("stream interrupted");
        }

        var finalAnswer = CleanUp(raw.ToString());
        if (string.IsNullOrWhiteSpace(finalAnswer))
        {
            _logger.LogDebug("{Provider}: stream completed with empty answer", Name);
            return AskResult.Rejected("empty answer");
        }

        return AskResult.Answered(finalAnswer);
    }

    /// <summary>Extracts the incremental text token from a single OpenAI-compatible SSE line, or null if not a content chunk.</summary>
    public static string? ExtractStreamDelta(string line)
    {
        var trimmed = line.Trim();
        if (!trimmed.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var jsonPayload = trimmed["data:".Length..].Trim();
        if (jsonPayload.Length == 0 || jsonPayload.Equals("[DONE]", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(jsonPayload);
            if (!doc.RootElement.TryGetProperty("choices", out var choices) ||
                choices.ValueKind != JsonValueKind.Array ||
                choices.GetArrayLength() == 0)
            {
                return null;
            }

            var first = choices[0];
            if (first.TryGetProperty("delta", out var delta) &&
                delta.TryGetProperty("content", out var content) &&
                content.ValueKind == JsonValueKind.String)
            {
                var text = content.GetString();
                return string.IsNullOrEmpty(text) ? null : text;
            }

            // Fallback if a proxy sends full message inside SSE
            if (first.TryGetProperty("message", out var msg) &&
                msg.TryGetProperty("content", out var msgContent) &&
                msgContent.ValueKind == JsonValueKind.String)
            {
                var text = msgContent.GetString();
                return string.IsNullOrEmpty(text) ? null : text;
            }
        }
        catch
        {
            return null;
        }

        return null;
    }

    /// <summary>Hides an incomplete leading &lt;think&gt;...&lt;/think&gt; block while streaming so internal reasoning never flashes in the bubble.</summary>
    public static string StripLiveThinkBlock(string raw)
    {
        var trimmedStart = raw.TrimStart();
        if (!trimmedStart.StartsWith("<think>", StringComparison.OrdinalIgnoreCase))
        {
            return trimmedStart;
        }

        var end = trimmedStart.IndexOf("</think>", StringComparison.OrdinalIgnoreCase);
        return end < 0
            ? string.Empty
            : trimmedStart[(end + "</think>".Length)..].TrimStart();
    }

    /// <summary>
    /// Chooses the effective model for a request. On Gemini, when <paramref name="fastMode"/> is
    /// enabled and the user's configured model is a heavyweight <c>gemini-4*</c> model (which can
    /// intermittently take 20-45s under load), fast mode routes directly to the responsive
    /// <c>gemini-3.5-flash-lite</c> model. Turning Fast Mode off uses the configured model directly.
    /// </summary>
    public static string ResolveEffectiveModel(string providerName, string configuredModel, bool fastMode, string? modelOverride = null)
    {
        if (!string.IsNullOrWhiteSpace(modelOverride))
        {
            return modelOverride;
        }

        if (fastMode &&
            string.Equals(providerName, "gemini", StringComparison.OrdinalIgnoreCase) &&
            configuredModel.StartsWith("gemini-4", StringComparison.OrdinalIgnoreCase))
        {
            return GeminiFastFallbackModel;
        }

        return configuredModel;
    }

    /// <summary>Returns the next lighter Gemini fallback model if the current attempt times out or hits 429/5xx.</summary>
    public static string? ResolveFallbackModel(string providerName, string currentModel, string? modelOverride)
    {
        if (!string.Equals(providerName, "gemini", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (string.Equals(currentModel, GeminiSecondaryFallbackModel, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (string.Equals(currentModel, GeminiFastFallbackModel, StringComparison.OrdinalIgnoreCase))
        {
            // Only cascade from flash-lite to 3.8-flash if we haven't already tried a fallback override.
            return modelOverride is null ? GeminiSecondaryFallbackModel : null;
        }

        return GeminiFastFallbackModel;
    }

    /// <summary>
    /// Chooses the effective <c>reasoning_effort</c> for a request. Only <c>flash-lite</c> models
    /// reliably support <c>minimal</c>; <c>gemini-3.8-flash</c> and <c>gemini-4-*</c> require at
    /// least <c>low</c>.
    /// </summary>
    public static string ResolveEffectiveEffort(string model, string configuredEffort, bool fastMode, string? effortOverride = null)
    {
        if (effortOverride is not null)
        {
            return effortOverride;
        }

        if (!fastMode)
        {
            return configuredEffort;
        }

        if (string.IsNullOrWhiteSpace(configuredEffort))
        {
            return string.Empty;
        }

        var lowerModel = (model ?? string.Empty).Trim().ToLowerInvariant();
        var supportsMinimal = lowerModel.Contains("flash-lite");
        return supportsMinimal ? "minimal" : "low";
    }

    private string BuildPayload(IReadOnlyList<ChatTurn> context, string prompt, string? imageDataUrl = null, bool stream = false, string effectiveEffort = "", string? effectiveModel = null)
    {
        var buffer = new System.IO.MemoryStream();
        var effectiveMaxTokens = _settings.MaxTokens;
        if (!string.IsNullOrWhiteSpace(effectiveEffort) && effectiveMaxTokens < 2048)
        {
            effectiveMaxTokens = 2048;
        }

        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("model", string.IsNullOrWhiteSpace(effectiveModel) ? _settings.Model : effectiveModel);
            json.WriteNumber("max_tokens", effectiveMaxTokens);
            json.WriteNumber("temperature", _settings.Temperature);

            if (stream)
            {
                json.WriteBoolean("stream", true);
            }

            if (!string.IsNullOrWhiteSpace(effectiveEffort))
            {
                json.WriteString("reasoning_effort", effectiveEffort);
            }

            json.WriteStartArray("messages");

            // Merge base SystemPrompt with any dynamic system turns (e.g. desktop tools catalog)
            // into a single leading system message so both Gemini and strict OpenRouter models accept it.
            var systemParts = new List<string>();
            if (!string.IsNullOrWhiteSpace(_settings.SystemPrompt))
            {
                systemParts.Add(_settings.SystemPrompt.Trim());
            }

            foreach (var turn in context)
            {
                if (string.Equals(turn.Role, "system", StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(turn.Content))
                {
                    systemParts.Add(turn.Content.Trim());
                }
            }

            if (systemParts.Count > 0)
            {
                WriteMessage(json, "system", string.Join("\n\n", systemParts));
            }

            foreach (var turn in context)
            {
                if (!string.Equals(turn.Role, "system", StringComparison.OrdinalIgnoreCase))
                {
                    WriteMessage(json, turn.Role, turn.Content);
                }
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
