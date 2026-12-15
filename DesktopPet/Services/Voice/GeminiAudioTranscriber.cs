using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DesktopPet.Core.Assistant;
using DesktopPet.Core.Voice;
using Microsoft.Extensions.Logging;

namespace DesktopPet.Services.Voice;

/// <summary>
/// Primary Speech-to-Text interpreter using Google Gemini's native multimodal audio endpoint
/// (<c>v1beta/models/{model}:generateContent</c> with <c>inline_data: audio/wav</c>). Reuses the
/// user's existing Gemini API key with zero extra downloads and strong Spanish + English brand
/// name accuracy (Spotify, YouTube, Chrome, Docker, OneDrive, artist names).
/// </summary>
public sealed class GeminiAudioTranscriber : ISpeechToTextProvider
{
    private const string NativeApiBase = "https://generativelanguage.googleapis.com/v1beta/models";
    private const string SilenceSentinel = "[SILENCIO]";
    private static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(15);

    private static readonly string[] DefaultAudioModels =
    {
        "gemini-3.5-flash-lite",
        "gemini-3.8-flash",
        "gemini-2.5-flash",
    };

    private const string TranscriptionInstruction =
        "Transcribe con exactitud lo que dice el usuario en este audio. " +
        "El usuario habla en espanol y puede mencionar apps, canciones, artistas, archivos o terminos en ingles " +
        "(por ejemplo: Spotify, YouTube, Chrome, OneDrive, Google Drive, Docker, Pomodoro, DJ Fabi, volumen, siguiente cancion). " +
        "Devuelve UNICAMENTE el texto transcrito exacto, sin comillas, sin prefijos ni explicaciones. " +
        "Si solo hay ruido o silencio sin voz inteligible, responde exactamente: [SILENCIO]";

    private readonly ApiKeyStore _keys;
    private readonly HttpClient _http;
    private readonly ILogger<GeminiAudioTranscriber> _logger;

    public string Name => "Gemini Audio";
    public bool IsAvailable => _keys.Has("gemini");

    public GeminiAudioTranscriber(
        ApiKeyStore keys,
        HttpClient http,
        ILogger<GeminiAudioTranscriber> logger)
    {
        _keys = keys;
        _http = http;
        _logger = logger;
    }

    public async Task<VoiceTranscriptionResult> TranscribeAsync(byte[] wavBytes, string languageHint, CancellationToken token)
    {
        var apiKey = _keys.For("gemini");
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return VoiceTranscriptionResult.Fail(Name, "No hay API key de Gemini configurada.");
        }

        if (wavBytes.Length <= 44)
        {
            return VoiceTranscriptionResult.Fail(Name, "Audio vacio.");
        }

        var base64Audio = Convert.ToBase64String(wavBytes);
        var payload = BuildPayload(base64Audio);
        string? lastError = null;

        foreach (var model in DefaultAudioModels)
        {
            token.ThrowIfCancellationRequested();
            using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            attemptCts.CancelAfter(AttemptTimeout);

            try
            {
                var url = $"{NativeApiBase}/{model}:generateContent";
                using var req = new HttpRequestMessage(HttpMethod.Post, url)
                {
                    Content = new StringContent(payload, Encoding.UTF8, "application/json"),
                };
                req.Headers.Add("x-goog-api-key", apiKey);

                using var resp = await _http.SendAsync(req, attemptCts.Token);
                var body = await resp.Content.ReadAsStringAsync(attemptCts.Token);

                if (!resp.IsSuccessStatusCode)
                {
                    lastError = $"HTTP {(int)resp.StatusCode} ({model})";
                    _logger.LogWarning("GeminiAudio ({Model}) failed: HTTP {Status} {Snippet}", model, (int)resp.StatusCode, Snippet(body));

                    // Stop immediately on invalid API key; retry next model on 400/404/429/5xx.
                    if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                    {
                        return VoiceTranscriptionResult.Fail(Name, "Clave de Gemini rechazada para audio.");
                    }

                    continue;
                }

                var raw = ExtractText(body);
                if (string.IsNullOrWhiteSpace(raw) || raw.Contains(SilenceSentinel, StringComparison.OrdinalIgnoreCase))
                {
                    return VoiceTranscriptionResult.Fail(Name, "No escuche palabras claras. Intenta hablar un poco mas cerca del microfono.");
                }

                var normalized = VoiceCommandNormalizer.Normalize(raw);
                if (normalized.Length == 0)
                {
                    return VoiceTranscriptionResult.Fail(Name, "No escuche palabras claras.");
                }

                _logger.LogInformation("GeminiAudio ({Model}) transcribed {Chars} chars", model, normalized.Length);
                return VoiceTranscriptionResult.Ok(normalized, $"Gemini Audio ({model})");
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                lastError = $"timeout ({model})";
                _logger.LogWarning("GeminiAudio ({Model}) timed out after {Sec}s", model, AttemptTimeout.TotalSeconds);
            }
            catch (Exception ex)
            {
                lastError = ex.Message;
                _logger.LogWarning(ex, "GeminiAudio ({Model}) request failed", model);
            }
        }

        return VoiceTranscriptionResult.Fail(Name, $"Gemini Audio no pudo transcribir ({lastError ?? "sin respuesta"}).");
    }

    public static string BuildPayload(string base64Wav)
    {
        var payload = new Dictionary<string, object>
        {
            ["contents"] = new object[]
            {
                new Dictionary<string, object>
                {
                    ["parts"] = new object[]
                    {
                        new Dictionary<string, object> { ["text"] = TranscriptionInstruction },
                        new Dictionary<string, object>
                        {
                            ["inline_data"] = new Dictionary<string, object>
                            {
                                ["mime_type"] = "audio/wav",
                                ["data"] = base64Wav,
                            },
                        },
                    },
                },
            },
            ["generationConfig"] = new Dictionary<string, object>
            {
                ["temperature"] = 0.0,
                ["maxOutputTokens"] = 256,
            },
        };

        return JsonSerializer.Serialize(payload);
    }

    public static string? ExtractText(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("candidates", out var candidates) ||
                candidates.ValueKind != JsonValueKind.Array ||
                candidates.GetArrayLength() == 0)
            {
                return null;
            }

            var first = candidates[0];
            if (!first.TryGetProperty("content", out var content) ||
                !content.TryGetProperty("parts", out var parts) ||
                parts.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var sb = new StringBuilder();
            foreach (var part in parts.EnumerateArray())
            {
                if (part.TryGetProperty("text", out var textProp) && textProp.ValueKind == JsonValueKind.String)
                {
                    var piece = textProp.GetString();
                    if (!string.IsNullOrWhiteSpace(piece))
                    {
                        if (sb.Length > 0) sb.Append(' ');
                        sb.Append(piece.Trim());
                    }
                }
            }

            return sb.Length > 0 ? sb.ToString() : null;
        }
        catch
        {
            return null;
        }
    }

    private static string Snippet(string text)
        => string.IsNullOrEmpty(text) ? string.Empty : text.Length <= 160 ? text : text[..160];
}
