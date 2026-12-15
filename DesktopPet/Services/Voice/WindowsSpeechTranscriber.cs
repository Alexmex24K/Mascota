using System;
using System.IO;
using System.Linq;
using System.Speech.Recognition;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DesktopPet.Core.Voice;
using Microsoft.Extensions.Logging;

namespace DesktopPet.Services.Voice;

/// <summary>
/// Offline fallback Speech-to-Text interpreter backed by Windows' built-in desktop SAPI engine
/// (<see cref="SpeechRecognitionEngine"/>). Reads directly from an in-memory WAV stream, prefers a
/// Spanish (<c>es-*</c>) recognizer when installed, and returns a clear Spanish message if Windows
/// has no desktop speech pack configured.
/// </summary>
public sealed class WindowsSpeechTranscriber : ISpeechToTextProvider
{
    private readonly ILogger<WindowsSpeechTranscriber> _logger;

    public string Name => "Windows Offline";
    public bool IsAvailable => OperatingSystem.IsWindows();

    public WindowsSpeechTranscriber(ILogger<WindowsSpeechTranscriber> logger)
    {
        _logger = logger;
    }

    public Task<VoiceTranscriptionResult> TranscribeAsync(byte[] wavBytes, string languageHint, CancellationToken token)
    {
        return Task.Run(() => TranscribeInternal(wavBytes, languageHint, token), token);
    }

    private VoiceTranscriptionResult TranscribeInternal(byte[] wavBytes, string languageHint, CancellationToken token)
    {
        try
        {
            var installed = SpeechRecognitionEngine.InstalledRecognizers();
            if (installed.Count == 0)
            {
                return VoiceTranscriptionResult.Fail(
                    Name,
                    "Windows no tiene un paquete de voz offline instalado. Usa Auto/Gemini Audio o instala el idioma Espanol en Configuracion de Windows -> Voz.");
            }

            var langPrefix = string.IsNullOrWhiteSpace(languageHint) ? "es" : languageHint.Trim();
            var chosen = installed.FirstOrDefault(r =>
                             r.Culture.Name.StartsWith(langPrefix, StringComparison.OrdinalIgnoreCase))
                         ?? installed[0];

            using var engine = new SpeechRecognitionEngine(chosen);
            engine.LoadGrammar(new DictationGrammar());

            using var stream = new MemoryStream(wavBytes, writable: false);
            engine.SetInputToWaveStream(stream);

            var sb = new StringBuilder();
            while (!token.IsCancellationRequested)
            {
                var result = engine.Recognize();
                if (result is null)
                {
                    break;
                }

                if (!string.IsNullOrWhiteSpace(result.Text))
                {
                    if (sb.Length > 0) sb.Append(' ');
                    sb.Append(result.Text.Trim());
                }
            }

            var normalized = VoiceCommandNormalizer.Normalize(sb.ToString());
            if (normalized.Length == 0)
            {
                return VoiceTranscriptionResult.Fail(
                    Name,
                    "Windows Offline no pudo entender el audio. Intenta con Gemini Audio o habla mas claro.");
            }

            _logger.LogInformation("Windows Offline ({Culture}) transcribed {Chars} chars", chosen.Culture.Name, normalized.Length);
            return VoiceTranscriptionResult.Ok(normalized, $"Windows Offline ({chosen.Culture.Name})");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "WindowsSpeechTranscriber failed");
            return VoiceTranscriptionResult.Fail(
                Name,
                $"Voz offline de Windows no disponible ({ex.Message}). Usa Gemini Audio o Groq Whisper.");
        }
    }
}
