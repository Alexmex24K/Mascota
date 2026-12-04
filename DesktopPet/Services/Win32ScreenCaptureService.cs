using System;
using System.IO;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using DesktopPet.Core.Assistant;
using Microsoft.Extensions.Logging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace DesktopPet.Services;

/// <summary>
/// Captures the active desktop monitor (the monitor containing the foreground window, falling back
/// to the primary display) using a 1:1 Win32 GDI <c>BitBlt</c>, downscales in pure C# to
/// <c>&lt;= 1024px</c> wide, and encodes a compact JPEG (quality 78) via Windows Imaging Component
/// (WIC) — ~8-12x smaller and faster to upload than lossless PNG.
/// </summary>
public sealed partial class Win32ScreenCaptureService : IScreenCaptureService
{
    private const int MaxWidth = 1280;
    private const int MaxJpegWidth = 1024;
    private const float JpegQuality = 0.78f;
    private const int SmCxScreen = 0;
    private const int SmCyScreen = 1;
    private const uint SrcCopy = 0x00CC0020;
    private const uint DibRgbColors = 0;
    private const uint MonitorDefaultToNearest = 2;

    private readonly ILogger<Win32ScreenCaptureService> _logger;

    public Win32ScreenCaptureService(ILogger<Win32ScreenCaptureService> logger)
    {
        _logger = logger;
    }

    public unsafe string? CaptureScreenDataUrl()
    {
        var (srcLeft, srcTop, srcWidth, srcHeight) = ResolveActiveMonitorRect();
        if (srcWidth <= 0 || srcHeight <= 0)
        {
            return null;
        }

        IntPtr screenDc = IntPtr.Zero;
        IntPtr memDc = IntPtr.Zero;
        IntPtr hBitmap = IntPtr.Zero;
        IntPtr oldBitmap = IntPtr.Zero;

        try
        {
            screenDc = GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero)
            {
                _logger.LogWarning("Screen capture failed: GetDC returned null");
                return null;
            }

            memDc = CreateCompatibleDC(screenDc);
            hBitmap = CreateCompatibleBitmap(screenDc, srcWidth, srcHeight);
            if (memDc == IntPtr.Zero || hBitmap == IntPtr.Zero)
            {
                _logger.LogWarning("Screen capture failed: CreateCompatibleDC/Bitmap returned null");
                return null;
            }

            oldBitmap = SelectObject(memDc, hBitmap);
            if (!BitBlt(memDc, 0, 0, srcWidth, srcHeight, screenDc, srcLeft, srcTop, SrcCopy))
            {
                _logger.LogWarning("Screen capture failed: BitBlt 1:1 returned false ({L},{T} {W}x{H})", srcLeft, srcTop, srcWidth, srcHeight);
                return null;
            }

            // MSDN: GetDIBits requires the bitmap NOT to be selected into any DC during the call.
            SelectObject(memDc, oldBitmap);
            oldBitmap = IntPtr.Zero;

            var bmi = new BitmapInfoHeader
            {
                biSize = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
                biWidth = srcWidth,
                biHeight = -srcHeight, // top-down DIB
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0, // BI_RGB
            };

            var srcPixels = new byte[srcWidth * srcHeight * 4];
            fixed (byte* dst = srcPixels)
            {
                var lines = GetDIBits(memDc, hBitmap, 0, (uint)srcHeight, (IntPtr)dst, ref bmi, DibRgbColors);
                if (lines == 0)
                {
                    _logger.LogWarning("Screen capture failed: GetDIBits returned 0 lines");
                    return null;
                }
            }

            var dataUrl = EncodeBgraToJpegDataUrl(srcPixels, srcWidth, srcHeight, out var dstWidth, out var dstHeight, out var imgBytes);
            _logger.LogInformation(
                "Captured active monitor ({L},{T} {SrcW}x{SrcH} -> {DstW}x{DstH}, {Kb} KB JPEG)",
                srcLeft, srcTop, srcWidth, srcHeight, dstWidth, dstHeight, imgBytes / 1024);
            return dataUrl;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Screen capture failed");
            return null;
        }
        finally
        {
            if (oldBitmap != IntPtr.Zero && memDc != IntPtr.Zero) SelectObject(memDc, oldBitmap);
            if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
            if (memDc != IntPtr.Zero) DeleteDC(memDc);
            if (screenDc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private (int Left, int Top, int Width, int Height) ResolveActiveMonitorRect()
    {
        try
        {
            var fg = GetForegroundWindow();
            if (fg != IntPtr.Zero)
            {
                var hMon = MonitorFromWindow(fg, MonitorDefaultToNearest);
                if (hMon != IntPtr.Zero)
                {
                    var info = new MonitorInfo { cbSize = (uint)Marshal.SizeOf<MonitorInfo>() };
                    if (GetMonitorInfoW(hMon, ref info))
                    {
                        var w = info.rcMonitor.Right - info.rcMonitor.Left;
                        var h = info.rcMonitor.Bottom - info.rcMonitor.Top;
                        if (w > 0 && h > 0)
                        {
                            return (info.rcMonitor.Left, info.rcMonitor.Top, w, h);
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not resolve active foreground monitor; falling back to primary");
        }

        return (0, 0, GetSystemMetrics(SmCxScreen), GetSystemMetrics(SmCyScreen));
    }

    /// <summary>
    /// Downscales BGRA32 pixels to <c>&lt;= 1024px</c> wide and encodes a fast, compact JPEG data
    /// URL via Windows WIC (~8-12x smaller than lossless PNG). Falls back to PNG if WIC is unavailable.
    /// </summary>
    public static string EncodeBgraToJpegDataUrl(
        byte[] srcPixels,
        int srcWidth,
        int srcHeight,
        out int dstWidth,
        out int dstHeight,
        out int jpegByteLength)
    {
        dstWidth = srcWidth > MaxJpegWidth ? MaxJpegWidth : srcWidth;
        dstHeight = srcWidth > MaxJpegWidth
            ? Math.Max(1, (int)Math.Round(srcHeight * (MaxJpegWidth / (double)srcWidth)))
            : srcHeight;

        var dstPixels = DownscaleAndOpaque(srcPixels, srcWidth, srcHeight, dstWidth, dstHeight);

        try
        {
            using var ras = new InMemoryRandomAccessStream();
            var props = new BitmapPropertySet
            {
                { "ImageQuality", new BitmapTypedValue(JpegQuality, Windows.Foundation.PropertyType.Single) },
            };

            var encoder = BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, ras, props).AsTask().GetAwaiter().GetResult();
            encoder.SetPixelData(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Ignore,
                (uint)dstWidth,
                (uint)dstHeight,
                96.0,
                96.0,
                dstPixels);
            encoder.FlushAsync().AsTask().GetAwaiter().GetResult();

            ras.Seek(0);
            var len = (int)ras.Size;
            var arr = new byte[len];
            using var reader = new DataReader(ras.GetInputStreamAt(0));
            reader.LoadAsync((uint)len).AsTask().GetAwaiter().GetResult();
            reader.ReadBytes(arr);

            jpegByteLength = arr.Length;
            return $"data:image/jpeg;base64,{Convert.ToBase64String(arr)}";
        }
        catch
        {
            return EncodeBgraToPngDataUrl(srcPixels, srcWidth, srcHeight, out dstWidth, out dstHeight, out jpegByteLength);
        }
    }

    public static string EncodeBgraToPngDataUrl(
        byte[] srcPixels,
        int srcWidth,
        int srcHeight,
        out int dstWidth,
        out int dstHeight,
        out int pngByteLength)
    {
        dstWidth = srcWidth > MaxWidth ? MaxWidth : srcWidth;
        dstHeight = srcWidth > MaxWidth
            ? Math.Max(1, (int)Math.Round(srcHeight * (MaxWidth / (double)srcWidth)))
            : srcHeight;

        var dstPixels = DownscaleAndOpaque(srcPixels, srcWidth, srcHeight, dstWidth, dstHeight);

        using var bitmap = new WriteableBitmap(
            new PixelSize(dstWidth, dstHeight),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Opaque);

        using (var fb = bitmap.Lock())
        {
            Marshal.Copy(dstPixels, 0, fb.Address, dstPixels.Length);
        }

        using var ms = new MemoryStream();
        bitmap.Save(ms);
        var arr = ms.ToArray();
        pngByteLength = arr.Length;
        return $"data:image/png;base64,{Convert.ToBase64String(arr)}";
    }

    private static byte[] DownscaleAndOpaque(byte[] src, int srcW, int srcH, int dstW, int dstH)
    {
        if (srcW == dstW && srcH == dstH)
        {
            for (var i = 3; i < src.Length; i += 4)
            {
                src[i] = 255;
            }

            return src;
        }

        var dst = new byte[dstW * dstH * 4];
        for (var y = 0; y < dstH; y++)
        {
            var sy = (int)((long)y * srcH / dstH);
            var srcRow = sy * srcW * 4;
            var dstRow = y * dstW * 4;
            for (var x = 0; x < dstW; x++)
            {
                var sx = (int)((long)x * srcW / dstW);
                var s = srcRow + sx * 4;
                var d = dstRow + x * 4;
                dst[d] = src[s];
                dst[d + 1] = src[s + 1];
                dst[d + 2] = src[s + 2];
                dst[d + 3] = 255;
            }
        }

        return dst;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RectNative
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public uint cbSize;
        public RectNative rcMonitor;
        public RectNative rcWork;
        public uint dwFlags;
    }

    [LibraryImport("user32.dll")]
    private static partial IntPtr GetForegroundWindow();

    [LibraryImport("user32.dll")]
    private static partial IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfoW(IntPtr hMonitor, ref MonitorInfo lpmi);

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int nIndex);

    [LibraryImport("user32.dll")]
    private static partial IntPtr GetDC(IntPtr hWnd);

    [LibraryImport("user32.dll")]
    private static partial int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [LibraryImport("gdi32.dll")]
    private static partial IntPtr CreateCompatibleDC(IntPtr hdc);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteDC(IntPtr hdc);

    [LibraryImport("gdi32.dll")]
    private static partial IntPtr CreateCompatibleBitmap(IntPtr hdc, int cx, int cy);

    [LibraryImport("gdi32.dll")]
    private static partial IntPtr SelectObject(IntPtr hdc, IntPtr h);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteObject(IntPtr ho);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool BitBlt(IntPtr hdc, int x, int y, int cx, int cy, IntPtr hdcSrc, int x1, int y1, uint rop);

    [LibraryImport("gdi32.dll")]
    private static partial int GetDIBits(IntPtr hdc, IntPtr hbm, uint start, uint cLines, IntPtr lpvBits, ref BitmapInfoHeader lpbmi, uint usage);
}
