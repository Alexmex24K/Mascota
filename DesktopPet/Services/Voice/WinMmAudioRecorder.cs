using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using DesktopPet.Core.Voice;
using Microsoft.Extensions.Logging;

namespace DesktopPet.Services.Voice;

/// <summary>
/// Zero-dependency Windows microphone recorder using native <c>winmm.dll</c> (<c>waveIn*</c>) with
/// <c>CALLBACK_EVENT</c> so buffer draining runs safely on a lightweight background thread without
/// risking WinMM callback deadlocks. Captures 16 kHz / 16-bit / Mono PCM and emits live RMS audio
/// levels (~20 Hz) for the pixel-art listening bubble.
/// </summary>
public sealed class WinMmAudioRecorder : IDisposable
{
    public const int MaxDurationSeconds = 30;
    private const int SampleRate = WavAudioHelper.DefaultSampleRate;
    private const short BitsPerSample = WavAudioHelper.DefaultBitsPerSample;
    private const short Channels = WavAudioHelper.DefaultChannels;
    private const int BufferCount = 4;
    private const int BufferDurationMs = 50; // 1600 bytes per buffer -> 20 level updates/sec
    private const int BufferBytes = SampleRate * (BitsPerSample / 8) * Channels * BufferDurationMs / 1000;

    private const uint WaveMapper = 0xFFFFFFFF;
    private const uint CallbackEvent = 0x00050000;
    private const uint WhdrDone = 0x00000001;
    private const uint MmsysErrNoError = 0;

    private readonly ILogger<WinMmAudioRecorder> _logger;
    private readonly object _gate = new();

    private IntPtr _hWaveIn;
    private AutoResetEvent? _bufferEvent;
    private Thread? _readerThread;
    private MemoryStream? _pcmStream;
    private Stopwatch? _stopwatch;
    private volatile bool _recording;
    private volatile bool _stopRequested;
    private double _peakRms;
    private bool _disposed;

    private byte[][]? _buffers;
    private GCHandle[]? _bufferHandles;
    private GCHandle[]? _headerHandles;
    private WaveHdr[]? _headers;

    /// <summary>Raised ~20 times/sec while recording with normalized RMS (0..1) and elapsed seconds.</summary>
    public event Action<float, double>? LevelUpdated;

    /// <summary>Raised once if the user keeps holding past <see cref="MaxDurationSeconds"/>.</summary>
    public event Action? MaxDurationReached;

    public bool IsRecording => _recording;

    public WinMmAudioRecorder(ILogger<WinMmAudioRecorder> logger)
    {
        _logger = logger;
    }

    /// <summary>Enumerates currently connected Windows recording devices dynamically (hot-plug friendly).</summary>
    public IReadOnlyList<string> ListInputDevices()
    {
        var count = waveInGetNumDevs();
        if (count == 0)
        {
            return Array.Empty<string>();
        }

        var devices = new List<string>((int)count);
        var capsSize = (uint)Marshal.SizeOf<WaveInCapsW>();
        for (uint i = 0; i < count; i++)
        {
            if (waveInGetDevCapsW((UIntPtr)i, out var caps, capsSize) == MmsysErrNoError)
            {
                var name = (caps.szPname ?? string.Empty).Trim();
                devices.Add(name.Length > 0 ? name : $"Microfono {i + 1}");
            }
        }

        return devices;
    }

    public bool TryStart(string? preferredDeviceName, out string? error)
    {
        error = null;
        lock (_gate)
        {
            if (_disposed)
            {
                error = "El grabador de audio ya no esta disponible.";
                return false;
            }

            if (_recording)
            {
                return true;
            }

            var devCount = waveInGetNumDevs();
            if (devCount == 0)
            {
                error = "No hay microfono conectado en Windows. Conecta un microfono o auriculares y vuelve a intentar.";
                return false;
            }

            var deviceId = ResolveDeviceId(preferredDeviceName, devCount);
            var format = new WaveFormatEx
            {
                wFormatTag = 1, // WAVE_FORMAT_PCM
                nChannels = Channels,
                nSamplesPerSec = SampleRate,
                wBitsPerSample = BitsPerSample,
                nBlockAlign = (short)(Channels * (BitsPerSample / 8)),
                nAvgBytesPerSec = SampleRate * Channels * (BitsPerSample / 8),
                cbSize = 0,
            };

            _bufferEvent = new AutoResetEvent(false);
            var eventHandle = _bufferEvent.SafeWaitHandle.DangerousGetHandle();
            var openResult = waveInOpen(out _hWaveIn, deviceId, ref format, eventHandle, IntPtr.Zero, CallbackEvent);
            if (openResult != MmsysErrNoError && deviceId != WaveMapper)
            {
                // Preferred device disconnected? Fall back to Windows default mapper cleanly.
                openResult = waveInOpen(out _hWaveIn, WaveMapper, ref format, eventHandle, IntPtr.Zero, CallbackEvent);
            }

            if (openResult != MmsysErrNoError || _hWaveIn == IntPtr.Zero)
            {
                CleanupLocked();
                error = $"No pude abrir el microfono (codigo WinMM {openResult}). Revisa permisos de microfono en Windows.";
                _logger.LogWarning("waveInOpen failed with code {Code}", openResult);
                return false;
            }

            try
            {
                _buffers = new byte[BufferCount][];
                _bufferHandles = new GCHandle[BufferCount];
                _headers = new WaveHdr[BufferCount];
                _headerHandles = new GCHandle[BufferCount];
                var hdrSize = (uint)Marshal.SizeOf<WaveHdr>();

                for (var i = 0; i < BufferCount; i++)
                {
                    _buffers[i] = new byte[BufferBytes];
                    _bufferHandles[i] = GCHandle.Alloc(_buffers[i], GCHandleType.Pinned);
                    _headers[i] = new WaveHdr
                    {
                        lpData = _bufferHandles[i].AddrOfPinnedObject(),
                        dwBufferLength = (uint)BufferBytes,
                    };
                    _headerHandles[i] = GCHandle.Alloc(_headers[i], GCHandleType.Pinned);
                    var hdrPtr = _headerHandles[i].AddrOfPinnedObject();

                    var prep = waveInPrepareHeader(_hWaveIn, hdrPtr, hdrSize);
                    if (prep != MmsysErrNoError)
                    {
                        throw new InvalidOperationException($"waveInPrepareHeader failed ({prep})");
                    }

                    var add = waveInAddBuffer(_hWaveIn, hdrPtr, hdrSize);
                    if (add != MmsysErrNoError)
                    {
                        throw new InvalidOperationException($"waveInAddBuffer failed ({add})");
                    }
                }

                var startRes = waveInStart(_hWaveIn);
                if (startRes != MmsysErrNoError)
                {
                    throw new InvalidOperationException($"waveInStart failed ({startRes})");
                }

                _pcmStream = new MemoryStream(SampleRate * 2 * 5);
                _peakRms = 0;
                _stopRequested = false;
                _recording = true;
                _stopwatch = Stopwatch.StartNew();

                _readerThread = new Thread(ReaderLoop)
                {
                    Name = "DesktopPet.VoiceRecorder",
                    IsBackground = true,
                };
                _readerThread.Start();

                _logger.LogInformation("Voice recording started (device={DeviceId})", deviceId);
                return true;
            }
            catch (Exception ex)
            {
                CleanupLocked();
                error = $"Error iniciando el microfono: {ex.Message}";
                _logger.LogWarning(ex, "Voice recording start failed");
                return false;
            }
        }
    }

    public VoiceRecordingResult Stop()
    {
        Thread? threadToJoin;
        IntPtr hWave;
        AutoResetEvent? evt;

        lock (_gate)
        {
            if (!_recording)
            {
                return new VoiceRecordingResult(Array.Empty<byte>(), 0, 0);
            }

            _stopRequested = true;
            hWave = _hWaveIn;
            evt = _bufferEvent;
            threadToJoin = _readerThread;
        }

        try
        {
            if (hWave != IntPtr.Zero)
            {
                waveInStop(hWave);
                waveInReset(hWave);
            }

            evt?.Set();
            threadToJoin?.Join(TimeSpan.FromSeconds(1.5));
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Error while stopping waveIn");
        }

        lock (_gate)
        {
            var pcm = _pcmStream?.ToArray() ?? Array.Empty<byte>();
            var duration = pcm.Length / (double)(SampleRate * Channels * (BitsPerSample / 8));
            var peak = _peakRms;
            CleanupLocked();

            var wav = pcm.Length > 0 ? WavAudioHelper.BuildPcm16MonoWav(pcm, SampleRate) : Array.Empty<byte>();
            _logger.LogInformation("Voice recording stopped ({Duration:0.2}s, {Bytes} bytes, peakRMS={Rms:0.000})", duration, wav.Length, peak);
            return new VoiceRecordingResult(wav, duration, peak);
        }
    }

    public void Cancel()
    {
        _ = Stop();
    }

    private void ReaderLoop()
    {
        var hdrSize = (uint)Marshal.SizeOf<WaveHdr>();
        var maxFired = false;

        while (true)
        {
            _bufferEvent?.WaitOne(80);

            var stopping = _stopRequested;
            var anyProcessed = false;

            if (_headers is not null && _headerHandles is not null && _buffers is not null && _hWaveIn != IntPtr.Zero)
            {
                for (var i = 0; i < BufferCount; i++)
                {
                    var hdrPtr = _headerHandles[i].AddrOfPinnedObject();
                    var hdr = Marshal.PtrToStructure<WaveHdr>(hdrPtr);
                    if ((hdr.dwFlags & WhdrDone) == 0)
                    {
                        continue;
                    }

                    anyProcessed = true;
                    var recorded = (int)Math.Min(hdr.dwBytesRecorded, (uint)_buffers[i].Length);
                    if (recorded > 0)
                    {
                        lock (_gate)
                        {
                            _pcmStream?.Write(_buffers[i], 0, recorded);
                        }

                        var rms = WavAudioHelper.ComputePcm16Rms(_buffers[i].AsSpan(0, recorded));
                        if (rms > _peakRms)
                        {
                            _peakRms = rms;
                        }

                        var elapsed = _stopwatch?.Elapsed.TotalSeconds ?? 0;
                        try
                        {
                            // Boost typical speech RMS (~0.02..0.25) onto a lively 0..1 UI meter range.
                            var displayLevel = (float)Math.Clamp(rms * 4.5, 0, 1);
                            LevelUpdated?.Invoke(displayLevel, elapsed);
                        }
                        catch
                        {
                            // UI listener error must never break audio capture.
                        }
                    }

                    if (!stopping)
                    {
                        // Clear WHDR_DONE and requeue buffer.
                        hdr.dwFlags &= ~WhdrDone;
                        hdr.dwBytesRecorded = 0;
                        Marshal.StructureToPtr(hdr, hdrPtr, false);
                        waveInAddBuffer(_hWaveIn, hdrPtr, hdrSize);
                    }
                }
            }

            if (stopping && !anyProcessed)
            {
                break;
            }

            if (!stopping && !maxFired && (_stopwatch?.Elapsed.TotalSeconds ?? 0) >= MaxDurationSeconds)
            {
                maxFired = true;
                try
                {
                    MaxDurationReached?.Invoke();
                }
                catch
                {
                    // Ignore subscriber errors.
                }
            }
        }
    }

    private void CleanupLocked()
    {
        _recording = false;
        _stopRequested = false;
        _stopwatch?.Stop();
        _stopwatch = null;

        if (_hWaveIn != IntPtr.Zero)
        {
            try
            {
                var hdrSize = (uint)Marshal.SizeOf<WaveHdr>();
                if (_headerHandles is not null)
                {
                    foreach (var hh in _headerHandles)
                    {
                        if (hh.IsAllocated)
                        {
                            waveInUnprepareHeader(_hWaveIn, hh.AddrOfPinnedObject(), hdrSize);
                        }
                    }
                }
            }
            catch
            {
                // Best-effort unprepare.
            }

            try { waveInClose(_hWaveIn); } catch { }
            _hWaveIn = IntPtr.Zero;
        }

        if (_headerHandles is not null)
        {
            foreach (var h in _headerHandles)
            {
                if (h.IsAllocated) h.Free();
            }

            _headerHandles = null;
        }

        if (_bufferHandles is not null)
        {
            foreach (var h in _bufferHandles)
            {
                if (h.IsAllocated) h.Free();
            }

            _bufferHandles = null;
        }

        _headers = null;
        _buffers = null;
        _pcmStream?.Dispose();
        _pcmStream = null;
        _bufferEvent?.Dispose();
        _bufferEvent = null;
        _readerThread = null;
    }

    private uint ResolveDeviceId(string? preferredName, uint deviceCount)
    {
        if (string.IsNullOrWhiteSpace(preferredName))
        {
            return WaveMapper;
        }

        var wanted = preferredName.Trim();
        var capsSize = (uint)Marshal.SizeOf<WaveInCapsW>();
        for (uint i = 0; i < deviceCount; i++)
        {
            if (waveInGetDevCapsW((UIntPtr)i, out var caps, capsSize) == MmsysErrNoError)
            {
                var name = (caps.szPname ?? string.Empty).Trim();
                if (string.Equals(name, wanted, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }
        }

        return WaveMapper;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Cancel();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveFormatEx
    {
        public short wFormatTag;
        public short nChannels;
        public int nSamplesPerSec;
        public int nAvgBytesPerSec;
        public short nBlockAlign;
        public short wBitsPerSample;
        public short cbSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHdr
    {
        public IntPtr lpData;
        public uint dwBufferLength;
        public uint dwBytesRecorded;
        public IntPtr dwUser;
        public uint dwFlags;
        public uint dwLoops;
        public IntPtr lpNext;
        public IntPtr reserved;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WaveInCapsW
    {
        public ushort wMid;
        public ushort wPid;
        public uint vDriverVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szPname;
        public uint dwFormats;
        public ushort wChannels;
        public ushort wReserved1;
    }

    [DllImport("winmm.dll")]
    private static extern uint waveInGetNumDevs();

    [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
    private static extern uint waveInGetDevCapsW(UIntPtr uDeviceID, out WaveInCapsW pwic, uint cbwic);

    [DllImport("winmm.dll")]
    private static extern uint waveInOpen(out IntPtr phwi, uint uDeviceID, ref WaveFormatEx pwfx, IntPtr dwCallback, IntPtr dwInstance, uint fdwOpen);

    [DllImport("winmm.dll")]
    private static extern uint waveInPrepareHeader(IntPtr hwi, IntPtr pwh, uint cbwh);

    [DllImport("winmm.dll")]
    private static extern uint waveInUnprepareHeader(IntPtr hwi, IntPtr pwh, uint cbwh);

    [DllImport("winmm.dll")]
    private static extern uint waveInAddBuffer(IntPtr hwi, IntPtr pwh, uint cbwh);

    [DllImport("winmm.dll")]
    private static extern uint waveInStart(IntPtr hwi);

    [DllImport("winmm.dll")]
    private static extern uint waveInStop(IntPtr hwi);

    [DllImport("winmm.dll")]
    private static extern uint waveInReset(IntPtr hwi);

    [DllImport("winmm.dll")]
    private static extern uint waveInClose(IntPtr hwi);
}
