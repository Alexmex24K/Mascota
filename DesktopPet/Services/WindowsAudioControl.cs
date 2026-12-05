using System;
using System.Runtime.InteropServices;

namespace DesktopPet.Services;

/// <summary>
/// Controls Windows master audio volume (0..100%) and mute via native Core Audio COM
/// (<c>IMMDeviceEnumerator</c> -> <c>IAudioEndpointVolume</c>), avoiding fragile simulated keys.
/// </summary>
public sealed class WindowsAudioControl
{
    private const int ERender = 0;
    private const int EMultimedia = 1;
    private const uint ClsCtxAll = 23;

    public (bool Ok, int Percent, bool Muted) ReadStatus()
    {
        var pct = 0;
        var muted = false;
        var (ok, _) = WithEndpoint(ep =>
        {
            ep.GetMasterVolumeLevelScalar(out var scalar);
            ep.GetMute(out muted);
            pct = Math.Clamp((int)Math.Round(scalar * 100f), 0, 100);
            return string.Empty;
        });
        return (ok, pct, muted);
    }

    public (bool Ok, string Message) SetVolumePercent(int percent)
    {
        var clamped = Math.Clamp(percent, 0, 100);
        return WithEndpoint(ep =>
        {
            var ctx = Guid.Empty;
            ep.SetMasterVolumeLevelScalar(clamped / 100f, ref ctx);
            if (clamped > 0)
            {
                ep.SetMute(false, ref ctx);
            }

            return $"Volumen ajustado al {clamped}%.";
        });
    }

    public (bool Ok, string Message) AdjustVolume(int deltaPercent)
    {
        return WithEndpoint(ep =>
        {
            ep.GetMasterVolumeLevelScalar(out var current);
            var target = Math.Clamp((int)Math.Round(current * 100f) + deltaPercent, 0, 100);
            var ctx = Guid.Empty;
            ep.SetMasterVolumeLevelScalar(target / 100f, ref ctx);
            if (deltaPercent > 0 && target > 0)
            {
                ep.SetMute(false, ref ctx);
            }

            return $"Volumen al {target}%.";
        });
    }

    public (bool Ok, string Message) SetMute(bool muted)
    {
        return WithEndpoint(ep =>
        {
            var ctx = Guid.Empty;
            ep.SetMute(muted, ref ctx);
            return muted ? "Sonido silenciado." : "Silencio desactivado.";
        });
    }

    private static (bool Ok, string Message) WithEndpoint(Func<IAudioEndpointVolume, string> action)
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        IAudioEndpointVolume? endpoint = null;

        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            enumerator.GetDefaultAudioEndpoint(ERender, EMultimedia, out device);
            var iid = typeof(IAudioEndpointVolume).GUID;
            device.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out var obj);
            endpoint = (IAudioEndpointVolume)obj;
            return (true, action(endpoint));
        }
        catch (Exception ex)
        {
            return (false, $"No pude controlar el audio de Windows: {ex.Message}");
        }
        finally
        {
            if (endpoint is not null) Marshal.ReleaseComObject(endpoint);
            if (device is not null) Marshal.ReleaseComObject(device);
            if (enumerator is not null) Marshal.ReleaseComObject(enumerator);
        }
    }

    [ComImport]
    [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorCom { }

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        int EnumAudioEndpoints(int dataFlow, uint dwStateMask, out IntPtr ppDevices);
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        int Activate(ref Guid iid, uint dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
    }

    [ComImport]
    [Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        int RegisterControlChangeNotify(IntPtr pNotify);
        int UnregisterControlChangeNotify(IntPtr pNotify);
        int GetChannelCount(out uint pnChannelCount);
        int SetMasterVolumeLevel(float fLevelDB, ref Guid pguidEventContext);
        int SetMasterVolumeLevelScalar(float fLevel, ref Guid pguidEventContext);
        int GetMasterVolumeLevel(out float pfLevelDB);
        int GetMasterVolumeLevelScalar(out float pfLevel);
        int SetChannelVolumeLevel(uint nChannel, float fLevelDB, ref Guid pguidEventContext);
        int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, ref Guid pguidEventContext);
        int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);
        int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);
        int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid pguidEventContext);
        int GetMute(out bool pbMute);
    }
}
