using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DesktopPet.Core.Actions;
using DesktopPet.Core.Media;
using DesktopPet.Core.Voice;
using Microsoft.Extensions.Logging;

namespace DesktopPet.Services.Voice;

/// <summary>
/// End-to-end Push-to-Talk coordinator: captures audio via <see cref="WinMmAudioRecorder"/>,
/// validates silence/duration, runs the selected STT interpreter (with automatic fallback in
/// <see cref="VoiceEngineMode.Auto"/>), normalizes wake words, and delivers clean transcripts to
/// the assistant UI/command pipeline.
/// </summary>
public sealed class VoiceOrchestratorService : IDisposable
{
    private readonly WinMmAudioRecorder _recorder;
    private readonly Win32PushToTalkHookService _hook;
    private readonly AppPrefsStore _appPrefs;
    private readonly IMediaInfoService _mediaWatcher;
    private readonly WindowsMediaControl _mediaControl;
    private readonly IReadOnlyList<ISpeechToTextProvider> _providers;
    private readonly ILogger<VoiceOrchestratorService> _logger;

    private readonly object _gate = new();
    private CancellationTokenSource? _transcribeCts;
    private bool _pausedMusicForVoice;
    private bool _disposed;

    public event Action? ListeningStarted;
    public event Action<float, double>? AudioLevelUpdated;
    public event Action? TranscribingStarted;
    public event Action<string, string>? TranscriptReady;
    public event Action<string>? VoiceFailed;
    public event Action? VoiceCancelled;

    public bool IsListening => _recorder.IsRecording;

    public VoiceOrchestratorService(
        WinMmAudioRecorder recorder,
        Win32PushToTalkHookService hook,
        AppPrefsStore appPrefs,
        IMediaInfoService mediaWatcher,
        WindowsMediaControl mediaControl,
        IEnumerable<ISpeechToTextProvider> providers,
        ILogger<VoiceOrchestratorService> logger)
    {
        _recorder = recorder;
        _hook = hook;
        _appPrefs = appPrefs;
        _mediaWatcher = mediaWatcher;
        _mediaControl = mediaControl;
        _providers = providers.ToArray();
        _logger = logger;

        _recorder.LevelUpdated += (lvl, sec) => AudioLevelUpdated?.Invoke(lvl, sec);
        _recorder.MaxDurationReached += () => _ = StopAndTranscribeAsync();

        _hook.RecordingStarted += BeginListening;
        _hook.RecordingStopped += () => _ = StopAndTranscribeAsync();
        _hook.RecordingCancelled += CancelListening;
    }

    public IReadOnlyList<string> ListMicrophones() => _recorder.ListInputDevices();

    public void StartHook()
    {
        _hook.Start(_appPrefs.Current.PushToTalkHotkey, _appPrefs.Current.PushToTalkToggleMode);
    }

    public bool UpdateHotkey(string? bindingText, bool toggleMode)
    {
        return _hook.Configure(bindingText, toggleMode);
    }

    public void SetRebindPaused(bool paused) => _hook.PausedForRebind = paused;

    public void BeginListening()
    {
        lock (_gate)
        {
            if (_disposed || _recorder.IsRecording)
            {
                return;
            }

            _transcribeCts?.Cancel();
            _transcribeCts = null;
        }

        if (_appPrefs.Current.VoicePauseMusicWhileTalking && _mediaWatcher.IsPlaying)
        {
            _pausedMusicForVoice = true;
            _ = _mediaControl.ExecuteAsync("pause");
        }
        else
        {
            _pausedMusicForVoice = false;
        }

        if (!_recorder.TryStart(_appPrefs.Current.VoiceMicrophoneName, out var error))
        {
            _hook.NotifyExternalStop();
            ResumePausedMusicIfNeeded();
            VoiceFailed?.Invoke(error ?? "No se pudo iniciar el microfono.");
            return;
        }

        ListeningStarted?.Invoke();
    }

    public async Task StopAndTranscribeAsync()
    {
        if (!_recorder.IsRecording)
        {
            return;
        }

        _hook.NotifyExternalStop();
        var clip = _recorder.Stop();

        if (clip.IsTooShort)
        {
            ResumePausedMusicIfNeeded();
            VoiceFailed?.Invoke("Audio muy corto. Manten pulsada la tecla mientras hablas.");
            return;
        }

        if (clip.IsSilent)
        {
            ResumePausedMusicIfNeeded();
            VoiceFailed?.Invoke("No escuche voz en el microfono. Revisa el volumen o microfono seleccionado.");
            return;
        }

        CancellationTokenSource cts;
        lock (_gate)
        {
            _transcribeCts?.Cancel();
            cts = new CancellationTokenSource();
            _transcribeCts = cts;
        }

        TranscribingStarted?.Invoke();

        try
        {
            var mode = VoiceEngineModeHelper.Parse(_appPrefs.Current.VoiceEngine);
            var result = await TranscribeAsync(clip, mode, cts.Token);

            if (cts.IsCancellationRequested)
            {
                return;
            }

            if (!result.Success || string.IsNullOrWhiteSpace(result.Transcript))
            {
                ResumePausedMusicIfNeeded();
                VoiceFailed?.Invoke(result.ErrorMessage ?? "No pude entender el audio.");
                return;
            }

            // If we paused music to listen cleanly, only resume automatically when the user didn't
            // just ask to control music/Spotify/YouTube.
            var localAction = DesktopCommandParser.ParseLocal(result.Transcript);
            var isMediaCommand = localAction is not null && localAction.Kind is
                DesktopActionKind.SpotifyPlay or
                DesktopActionKind.YoutubePlay or
                DesktopActionKind.MediaControl;

            if (!isMediaCommand)
            {
                ResumePausedMusicIfNeeded();
            }
            else
            {
                _pausedMusicForVoice = false;
            }

            TranscriptReady?.Invoke(result.Transcript, result.EngineUsed);
        }
        catch (OperationCanceledException)
        {
            ResumePausedMusicIfNeeded();
            VoiceCancelled?.Invoke();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Voice transcription failed unexpectedly");
            ResumePausedMusicIfNeeded();
            VoiceFailed?.Invoke($"Error al interpretar voz: {ex.Message}");
        }
    }

    public void CancelListening()
    {
        _hook.NotifyExternalStop();
        if (_recorder.IsRecording)
        {
            _recorder.Cancel();
        }

        lock (_gate)
        {
            _transcribeCts?.Cancel();
            _transcribeCts = null;
        }

        ResumePausedMusicIfNeeded();
        VoiceCancelled?.Invoke();
    }

    /// <summary>
    /// Pure provider-routing + fallback entry point (directly unit-testable with mock providers).
    /// </summary>
    public async Task<VoiceTranscriptionResult> TranscribeAsync(
        VoiceRecordingResult clip,
        VoiceEngineMode mode,
        CancellationToken token)
    {
        if (clip.IsTooShort)
        {
            return VoiceTranscriptionResult.Fail("voice", "Audio muy corto.");
        }

        if (clip.IsSilent)
        {
            return VoiceTranscriptionResult.Fail("voice", "No se detecto voz en el audio.");
        }

        var ordered = ResolveProviderOrder(mode, _providers);
        if (ordered.Count == 0)
        {
            return VoiceTranscriptionResult.Fail(
                "voice",
                "No hay ningun interprete de voz configurado. Configura tu clave de Gemini o Groq en Ajustes.");
        }

        string? lastError = null;
        foreach (var provider in ordered)
        {
            token.ThrowIfCancellationRequested();
            var res = await provider.TranscribeAsync(clip.WavBytes, "es", token);
            if (res.Success && !string.IsNullOrWhiteSpace(res.Transcript))
            {
                var clean = VoiceCommandNormalizer.Normalize(res.Transcript);
                if (clean.Length > 0)
                {
                    return VoiceTranscriptionResult.Ok(clean, res.EngineUsed);
                }
            }

            lastError = res.ErrorMessage;
        }

        return VoiceTranscriptionResult.Fail(ordered[0].Name, lastError ?? "No pude transcribir el audio.");
    }

    internal static IReadOnlyList<ISpeechToTextProvider> ResolveProviderOrder(
        VoiceEngineMode mode,
        IReadOnlyList<ISpeechToTextProvider> all)
    {
        ISpeechToTextProvider? Find(string token) =>
            all.FirstOrDefault(p => p.Name.Contains(token, StringComparison.OrdinalIgnoreCase));

        var gemini = Find("Gemini");
        var groq = Find("Groq");
        var windows = Find("Windows");

        var candidates = mode switch
        {
            VoiceEngineMode.GeminiAudio => new[] { gemini },
            VoiceEngineMode.GroqWhisper => new[] { groq },
            VoiceEngineMode.WindowsOffline => new[] { windows },
            // Auto: prefer Gemini Audio -> Groq Whisper (if user added key) -> Windows Offline fallback.
            _ => new[] { gemini, groq, windows },
        };

        return candidates.Where(p => p is not null && p.IsAvailable).Cast<ISpeechToTextProvider>().ToList();
    }

    private void ResumePausedMusicIfNeeded()
    {
        if (_pausedMusicForVoice)
        {
            _pausedMusicForVoice = false;
            _ = _mediaControl.ExecuteAsync("play");
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CancelListening();
        _hook.Dispose();
        _recorder.Dispose();
    }
}
