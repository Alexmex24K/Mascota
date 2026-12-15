using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Speech.AudioFormat;
using System.Speech.Synthesis;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DesktopPet.Core.Actions;
using DesktopPet.Core.Assistant;
using DesktopPet.Core.Input;
using DesktopPet.Core.Media;
using DesktopPet.Core.Voice;
using DesktopPet.Services;
using DesktopPet.Services.Voice;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopPet.Tests;

public sealed class VoicePipelineTests
{
    [Theory]
    [InlineData("F8", "F8")]
    [InlineData("f9", "F9")]
    [InlineData("RightCtrl", "RightCtrl")]
    [InlineData("Ctrl+Alt+V", "Ctrl+Alt+V")]
    [InlineData("alt+space", "Alt+Space")]
    public void PushToTalkKeySpec_ParsesStandaloneAndCombos(string input, string expected)
    {
        Assert.True(PushToTalkKeySpec.TryParse(input, out var spec));
        Assert.Equal(expected, spec.Format());
    }

    [Theory]
    [InlineData("")]
    [InlineData("A")]
    [InlineData("Space")]
    [InlineData("UnknownKey")]
    public void PushToTalkKeySpec_RejectsUnsafeBareTypingKeys(string input)
    {
        Assert.False(PushToTalkKeySpec.TryParse(input, out _));
    }

    [Theory]
    [InlineData("Oye pulpo, reproduce en Spotify a DJ Fabi", "reproduce en Spotify a DJ Fabi")]
    [InlineData("Pulpo: busca qué es Docker", "busca qué es Docker")]
    [InlineData("\"Pasa de canción en mi Spotify\"", "Pasa de canción en mi Spotify")]
    [InlineData("Transcripción: sube el volumen al 60", "sube el volumen al 60")]
    public void VoiceCommandNormalizer_CleansWakeWordsAndQuotes(string raw, string expected)
    {
        Assert.Equal(expected, VoiceCommandNormalizer.Normalize(raw));
    }

    [Fact]
    public void WavAudioHelper_BuildsValidRiffPcm16MonoHeaderAndComputesRms()
    {
        var silentPcm = new byte[3200]; // 0.1s silence at 16kHz 16-bit mono
        Assert.Equal(0, WavAudioHelper.ComputePcm16Rms(silentPcm));

        var tonePcm = GenerateSinePcm16(seconds: 1.0, freqHz: 440, amplitude: 0.4);
        var rms = WavAudioHelper.ComputePcm16Rms(tonePcm);
        Assert.InRange(rms, 0.25, 0.32); // 0.4 / sqrt(2) ~= 0.283

        var wav = WavAudioHelper.BuildPcm16MonoWav(tonePcm, 16000);
        Assert.Equal(44 + tonePcm.Length, wav.Length);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal("WAVE", Encoding.ASCII.GetString(wav, 8, 4));
        Assert.Equal("fmt ", Encoding.ASCII.GetString(wav, 12, 4));
        Assert.Equal("data", Encoding.ASCII.GetString(wav, 36, 4));
        Assert.Equal(16000, BitConverter.ToInt32(wav, 24));
    }

    [Fact]
    public async Task VoiceOrchestrator_RejectsShortOrSilentClipsBeforeCallingProviders()
    {
        var called = false;
        var provider = new FakeSttProvider("Gemini Audio", true, (_, _, _) =>
        {
            called = true;
            return Task.FromResult(VoiceTranscriptionResult.Ok("hola", "Gemini Audio"));
        });

        using var orchestrator = CreateOrchestrator(provider);

        var shortClip = new VoiceRecordingResult(WavAudioHelper.BuildPcm16MonoWav(GenerateSinePcm16(0.1, 440, 0.4)), 0.1, 0.28);
        var resShort = await orchestrator.TranscribeAsync(shortClip, VoiceEngineMode.Auto, CancellationToken.None);
        Assert.False(resShort.Success);
        Assert.False(called);

        var silentClip = new VoiceRecordingResult(WavAudioHelper.BuildPcm16MonoWav(new byte[32000]), 1.0, 0.0001);
        var resSilent = await orchestrator.TranscribeAsync(silentClip, VoiceEngineMode.Auto, CancellationToken.None);
        Assert.False(resSilent.Success);
        Assert.False(called);
    }

    [Fact]
    public async Task VoiceOrchestrator_AutoModeFallsBackAcrossProvidersAndRoutesToCommandParser()
    {
        var geminiFail = new FakeSttProvider("Gemini Audio", true, (_, _, _) =>
            Task.FromResult(VoiceTranscriptionResult.Fail("Gemini Audio", "timeout")));
        var groqOk = new FakeSttProvider("Groq Whisper", true, (_, _, _) =>
            Task.FromResult(VoiceTranscriptionResult.Ok("Oye pulpo, pon en Spotify a José José", "Groq Whisper")));
        var windows = new FakeSttProvider("Windows Offline", true, (_, _, _) =>
            Task.FromResult(VoiceTranscriptionResult.Fail("Windows Offline", "not needed")));

        using var orchestrator = CreateOrchestrator(geminiFail, groqOk, windows);
        var wav = WavAudioHelper.BuildPcm16MonoWav(GenerateSinePcm16(1.0, 440, 0.3));
        var clip = new VoiceRecordingResult(wav, 1.0, 0.21);

        var res = await orchestrator.TranscribeAsync(clip, VoiceEngineMode.Auto, CancellationToken.None);

        Assert.True(res.Success);
        Assert.Equal("pon en Spotify a José José", res.Transcript);
        Assert.Equal("Groq Whisper", res.EngineUsed);

        var action = DesktopCommandParser.ParseLocal(res.Transcript);
        Assert.NotNull(action);
        Assert.Equal(DesktopActionKind.SpotifyPlay, action!.Kind);
        Assert.Contains("jose jose", action.GetParam("query", action.Argument), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void GeminiAudioTranscriber_BuildsValidInlineDataPayloadAndExtractsCandidates()
    {
        var payload = GeminiAudioTranscriber.BuildPayload("UklGRg==");
        Assert.Contains("\"mime_type\":\"audio/wav\"", payload);
        Assert.Contains("\"data\":\"UklGRg==\"", payload);

        var json = """{"candidates":[{"content":{"parts":[{"text":"Reproduce en Spotify a DJ Fabi"}]}}]}""";
        Assert.Equal("Reproduce en Spotify a DJ Fabi", GeminiAudioTranscriber.ExtractText(json));
    }

    [Fact]
    public async Task LiveGeminiAudio_TranscribesSynthesizedSpanishCommandIntoSpotifyAction()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // Load real Gemini key from repo root Config/ai-keys.json if present (never prints key).
        var key = Environment.GetEnvironmentVariable("GEMINI_API_KEY");
        if (string.IsNullOrWhiteSpace(key))
        {
            var repoKeyPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Config", "ai-keys.json"));
            if (File.Exists(repoKeyPath))
            {
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(repoKeyPath));
                if (doc.RootElement.TryGetProperty("gemini", out var g))
                {
                    key = g.GetString();
                }
            }
        }

        if (string.IsNullOrWhiteSpace(key))
        {
            return; // Skip cleanly on CI / machines without a local Gemini key.
        }

        byte[] wavBytes;
        using (var synth = new SpeechSynthesizer())
        using (var ms = new MemoryStream())
        {
            var spanishVoice = synth.GetInstalledVoices()
                .FirstOrDefault(v => v.Enabled && v.VoiceInfo.Culture.Name.StartsWith("es", StringComparison.OrdinalIgnoreCase));
            if (spanishVoice is not null)
            {
                synth.SelectVoice(spanishVoice.VoiceInfo.Name);
            }

            synth.Rate = -1;
            synth.SetOutputToAudioStream(
                ms,
                new SpeechAudioFormatInfo(16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
            synth.Speak("Reproduce en Spotify a Jose Jose");
            var pcm = ms.ToArray();
            wavBytes = WavAudioHelper.BuildPcm16MonoWav(pcm, 16000);
        }

        Assert.True(wavBytes.Length > 8000);

        Environment.SetEnvironmentVariable("GEMINI_API_KEY", key);
        try
        {
            var keys = new ApiKeyStore(NullLogger<ApiKeyStore>.Instance);
            using var http = new HttpClient();
            var transcriber = new GeminiAudioTranscriber(keys, http, NullLogger<GeminiAudioTranscriber>.Instance);

            var result = await transcriber.TranscribeAsync(wavBytes, "es", CancellationToken.None);

            Assert.True(result.Success, $"Live Gemini Audio failed: {result.ErrorMessage}");
            Assert.Contains("spotify", result.Transcript, StringComparison.OrdinalIgnoreCase);

            var action = DesktopCommandParser.ParseLocal(result.Transcript);
            Assert.NotNull(action);
            Assert.Equal(DesktopActionKind.SpotifyPlay, action!.Kind);
        }
        finally
        {
            Environment.SetEnvironmentVariable("GEMINI_API_KEY", null);
        }
    }

    private static VoiceOrchestratorService CreateOrchestrator(params ISpeechToTextProvider[] providers)
    {
        var tempPrefs = Path.Combine(Path.GetTempPath(), $"desktoppet-voice-test-{Guid.NewGuid():N}.json");
        var prefs = new AppPrefsStore(NullLogger<AppPrefsStore>.Instance, tempPrefs);
        var recorder = new WinMmAudioRecorder(NullLogger<WinMmAudioRecorder>.Instance);
        var hook = new Win32PushToTalkHookService(NullLogger<Win32PushToTalkHookService>.Instance);
        var mediaControl = new WindowsMediaControl();
        return new VoiceOrchestratorService(
            recorder,
            hook,
            prefs,
            new DummyMediaInfoService(),
            mediaControl,
            providers,
            NullLogger<VoiceOrchestratorService>.Instance);
    }

    private static byte[] GenerateSinePcm16(double seconds, double freqHz, double amplitude)
    {
        var samples = (int)(16000 * seconds);
        var bytes = new byte[samples * 2];
        for (var i = 0; i < samples; i++)
        {
            var sample = (short)(Math.Sin(2 * Math.PI * freqHz * i / 16000.0) * amplitude * 32767);
            bytes[i * 2] = (byte)(sample & 0xFF);
            bytes[i * 2 + 1] = (byte)((sample >> 8) & 0xFF);
        }

        return bytes;
    }

    private sealed class FakeSttProvider : ISpeechToTextProvider
    {
        private readonly Func<byte[], string, CancellationToken, Task<VoiceTranscriptionResult>> _fn;
        public string Name { get; }
        public bool IsAvailable { get; }

        public FakeSttProvider(string name, bool available, Func<byte[], string, CancellationToken, Task<VoiceTranscriptionResult>> fn)
        {
            Name = name;
            IsAvailable = available;
            _fn = fn;
        }

        public Task<VoiceTranscriptionResult> TranscribeAsync(byte[] wavBytes, string languageHint, CancellationToken token)
            => _fn(wavBytes, languageHint, token);
    }

    private sealed class DummyMediaInfoService : IMediaInfoService
    {
        public bool IsPlaying => false;
        public event Action<MediaTrackInfo>? TrackChanged { add { } remove { } }
        public event Action<MediaTrackInfo>? ArtArrived { add { } remove { } }
        public event Action<bool>? PlaybackStateChanged { add { } remove { } }
        public Task StartAsync() => Task.CompletedTask;
    }
}
