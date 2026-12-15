using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace DesktopPet.Core.Voice;

public enum VoiceEngineMode
{
    Auto,
    GeminiAudio,
    GroqWhisper,
    WindowsOffline,
}

public static class VoiceEngineModeHelper
{
    public static VoiceEngineMode Parse(string? id)
    {
        return (id ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "gemini" or "geminiaudio" => VoiceEngineMode.GeminiAudio,
            "groq" or "groqwhisper" or "whisper" => VoiceEngineMode.GroqWhisper,
            "windows" or "windowsoffline" or "offline" => VoiceEngineMode.WindowsOffline,
            _ => VoiceEngineMode.Auto,
        };
    }

    public static string ToConfigId(VoiceEngineMode mode) => mode switch
    {
        VoiceEngineMode.GeminiAudio => "gemini",
        VoiceEngineMode.GroqWhisper => "groq",
        VoiceEngineMode.WindowsOffline => "windows",
        _ => "auto",
    };

    public static string DisplayLabel(VoiceEngineMode mode) => mode switch
    {
        VoiceEngineMode.GeminiAudio => "Gemini Audio (usa tu clave Gemini)",
        VoiceEngineMode.GroqWhisper => "Groq Whisper v3 Turbo (clave Groq)",
        VoiceEngineMode.WindowsOffline => "Windows Offline (local del sistema)",
        _ => "Auto (Gemini Audio -> fallback Windows)",
    };
}

/// <summary>Captured microphone clip ready for speech-to-text transcription.</summary>
public sealed record VoiceRecordingResult(
    byte[] WavBytes,
    double DurationSeconds,
    double PeakRms)
{
    public const double MinDurationSeconds = 0.35;
    public const double MinPeakRms = 0.005;

    public bool IsTooShort => DurationSeconds < MinDurationSeconds || WavBytes.Length <= 44;
    public bool IsSilent => PeakRms < MinPeakRms;
}

/// <summary>Outcome of a speech-to-text provider call.</summary>
public sealed record VoiceTranscriptionResult(
    bool Success,
    string Transcript,
    string EngineUsed,
    string? ErrorMessage = null)
{
    public static VoiceTranscriptionResult Ok(string transcript, string engineUsed)
        => new(true, transcript.Trim(), engineUsed);

    public static VoiceTranscriptionResult Fail(string engineUsed, string error)
        => new(false, string.Empty, engineUsed, error);
}

/// <summary>Pluggable speech-to-text interpreter (Gemini Audio, Groq Whisper, Windows Offline).</summary>
public interface ISpeechToTextProvider
{
    string Name { get; }
    bool IsAvailable { get; }
    Task<VoiceTranscriptionResult> TranscribeAsync(byte[] wavBytes, string languageHint, CancellationToken token);
}

/// <summary>
/// Cleans raw STT output before sending it to the command parser and AI assistant: strips wrapper
/// quotes, markdown noise, and conversational wake-word prefixes ("Oye pulpo, ...").
/// </summary>
public static class VoiceCommandNormalizer
{
    private static readonly Regex WakePrefixRegex = new(
        @"^(?:(?:oye|hey|hola|ok|okay|ey)\s+)?pulpo(?:\s*[,.:;!?\-]\s*|\s+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex MultiSpaceRegex = new(@"\s+", RegexOptions.Compiled);

    public static string Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var text = raw.Trim();

        // Strip enclosing quotes or backticks some multimodal models occasionally emit.
        if (text.Length >= 2 &&
            ((text[0] == '"' && text[^1] == '"') ||
             (text[0] == '«' && text[^1] == '»') ||
             (text[0] == '\'' && text[^1] == '\'') ||
             (text[0] == '`' && text[^1] == '`')))
        {
            text = text[1..^1].Trim();
        }

        // Remove common prefix labels like "Transcripción: ...".
        if (text.StartsWith("Transcripción:", StringComparison.OrdinalIgnoreCase))
        {
            text = text["Transcripción:".Length..].Trim();
        }
        else if (text.StartsWith("Transcripcion:", StringComparison.OrdinalIgnoreCase))
        {
            text = text["Transcripcion:".Length..].Trim();
        }

        var strippedWake = WakePrefixRegex.Replace(text, string.Empty).Trim();
        if (strippedWake.Length > 0)
        {
            text = strippedWake;
        }

        return MultiSpaceRegex.Replace(text, " ").Trim();
    }
}

/// <summary>Pure RIFF WAV builder and PCM16 RMS calculator shared by the recorder and unit tests.</summary>
public static class WavAudioHelper
{
    public const int DefaultSampleRate = 16000;
    public const short DefaultBitsPerSample = 16;
    public const short DefaultChannels = 1;

    public static byte[] BuildPcm16MonoWav(ReadOnlySpan<byte> pcmBytes, int sampleRate = DefaultSampleRate)
    {
        const short channels = DefaultChannels;
        const short bitsPerSample = DefaultBitsPerSample;
        var byteRate = sampleRate * channels * (bitsPerSample / 8);
        var blockAlign = (short)(channels * (bitsPerSample / 8));
        var dataSize = pcmBytes.Length;
        var riffChunkSize = 36 + dataSize;

        using var ms = new MemoryStream(44 + dataSize);
        using var writer = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true);

        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(riffChunkSize);
        writer.Write(Encoding.ASCII.GetBytes("WAVE"));
        writer.Write(Encoding.ASCII.GetBytes("fmt "));
        writer.Write(16); // PCM fmt chunk size
        writer.Write((short)1); // AudioFormat = 1 (PCM)
        writer.Write(channels);
        writer.Write(sampleRate);
        writer.Write(byteRate);
        writer.Write(blockAlign);
        writer.Write(bitsPerSample);
        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write(dataSize);
        writer.Write(pcmBytes);
        writer.Flush();

        return ms.ToArray();
    }

    public static double ComputePcm16Rms(ReadOnlySpan<byte> pcmBytes)
    {
        var sampleCount = pcmBytes.Length / 2;
        if (sampleCount == 0)
        {
            return 0;
        }

        double sumSquares = 0;
        for (var i = 0; i < sampleCount * 2; i += 2)
        {
            short sample = (short)(pcmBytes[i] | (pcmBytes[i + 1] << 8));
            var normalized = sample / 32768.0;
            sumSquares += normalized * normalized;
        }

        return Math.Sqrt(sumSquares / sampleCount);
    }
}
