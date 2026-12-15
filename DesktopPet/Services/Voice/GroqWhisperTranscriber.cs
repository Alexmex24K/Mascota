using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DesktopPet.Core.Assistant;
using DesktopPet.Core.Voice;
using Microsoft.Extensions.Logging;

namespace DesktopPet.Services.Voice;

/// <summary>
/// Optional ultra-fast Speech-to-Text interpreter powered by Groq's <c>whisper-large-v3-turbo</c>
/// endpoint (<c>https://api.groq.com/openai/v1/audio/transcriptions</c>). Activated when the user
/// saves a free Groq API key in Settings.
/// </summary>
public sealed class GroqWhisperTranscriber : ISpeechToTextProvider
{
    private const string Endpoint = "https://api.groq.com/openai/v1/audio/transcriptions";
    private const string ModelName = "whisper-large-v3-turbo";
    private const string DomainPrompt =
        "Comandos y busquedas en espanol para Windows: Spotify, YouTube, Chrome, OneDrive, Google Drive, Docker, Pomodoro, DJ Fabi, volumen, siguiente cancion.";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    private readonly ApiKeyStore _keys;
    private readonly HttpClient _http;
    private readonly ILogger<GroqWhisperTranscriber> _logger;

    public string Name => "Groq Whisper";
    public bool IsAvailable => _keys.Has("groq");

    public GroqWhisperTranscriber(
        ApiKeyStore keys,
        HttpClient http,
        ILogger<GroqWhisperTranscriber> logger)
    {
        _keys = keys;
        _http = http;
        _logger = logger;
    }

    public async Task<VoiceTranscriptionResult> TranscribeAsync(byte[] wavBytes, string languageHint, CancellationToken token)
    {
        var apiKey = _keys.For("groq");
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return VoiceTranscriptionResult.Fail(Name, "No hay API key de Groq configurada.");
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeoutCts.CancelAfter(Timeout);

        try
        {
            using var content = new MultipartFormDataContent();
            var audioContent = new ByteArrayContent(wavBytes);
            audioContent.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
            content.Add(audioContent, "file", "voice.wav");
            content.Add(new StringContent(ModelName), "model");
            content.Add(new StringContent(string.IsNullOrWhiteSpace(languageHint) ? "es" : languageHint), "language");
            content.Add(new StringContent("0"), "temperature");
            content.Add(new StringContent(DomainPrompt), "prompt");

            using var req = new HttpRequestMessage(HttpMethod.Post, Endpoint)
            {
                Content = content,
            };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

            using var resp = await _http.SendAsync(req, timeoutCts.Token);
            var body = await resp.Content.ReadAsStringAsync(timeoutCts.Token);

            if (!resp.IsSuccessStatusCode)
            {
                _logger.LogWarning("GroqWhisper failed: HTTP {Status}", (int)resp.StatusCode);
                return VoiceTranscriptionResult.Fail(Name, $"Groq Whisper rechazo la solicitud (HTTP {(int)resp.StatusCode}).");
            }

            using var doc = JsonDocument.Parse(body);
            var raw = doc.RootElement.TryGetProperty("text", out var textProp) ? textProp.GetString() : null;
            var normalized = VoiceCommandNormalizer.Normalize(raw);
            if (normalized.Length == 0)
            {
                return VoiceTranscriptionResult.Fail(Name, "No escuche palabras claras.");
            }

            _logger.LogInformation("GroqWhisper transcribed {Chars} chars", normalized.Length);
            return VoiceTranscriptionResult.Ok(normalized, "Groq Whisper v3 Turbo");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return VoiceTranscriptionResult.Fail(Name, "Groq Whisper tardo demasiado (timeout).");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "GroqWhisper request failed");
            return VoiceTranscriptionResult.Fail(Name, $"Error contactando Groq Whisper: {ex.Message}");
        }
    }
}
