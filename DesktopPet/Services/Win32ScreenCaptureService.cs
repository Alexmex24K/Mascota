using System;
using System.IO;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using DesktopPet.Core.Assistant;
using Microsoft.Extensions.Logging;

namespace DesktopPet.Services;

/// <summary>
/// Captures the primary desktop monitor using a 1:1 Win32 GDI <c>BitBlt</c> (which always works
/// under Windows DWM, unlike <c>StretchBlt</c> directly from the desktop DC), reads the BGRA32
/// buffer via <c>GetDIBits</c>, downscales in pure C# to <c>&lt;= 1280px</c> wide, and encodes a
/// PNG data URL via Avalonia's <see cref="WriteableBitmap.Save(Stream)"/>.
/// </summary>
public sealed partial class Win32ScreenCaptureService : IScreenCaptureService
{
    private const int MaxWidth = 1280;
    private const int SmCxScreen = 0;
    private const int SmCyScreen = 1;
    private const uint SrcCopy = 0x00CC0020;
    private const uint DibRgbColors = 0;

    private readonly ILogger<Win32ScreenCaptureService> _logger;

    public Win32ScreenCaptureService(ILogger<Win32ScreenCaptureService> logger)
    {
        _logger = logger;
    }

    public unsafe string? CaptureScreenDataUrl()
    {
        var srcWidth = GetSystemMetrics(SmCxScreen);
        var srcHeight = GetSystemMetrics(SmCyScreen);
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
            if (!BitBlt(memDc, 0, 0, srcWidth, srcHeight, screenDc, 0, 0, SrcCopy))
            {
                _logger.LogWarning("Screen capture failed: BitBlt 1:1 returned false ({W}x{H})", srcWidth, srcHeight);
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

            var dataUrl = EncodeBgraToPngDataUrl(srcPixels, srcWidth, srcHeight, out var dstWidth, out var dstHeight, out var pngBytes);
            _logger.LogInformation(
                "Captured screen ({SrcW}x{SrcH} -> {DstW}x{DstH}, {Kb} KB PNG)",
                srcWidth, srcHeight, dstWidth, dstHeight, pngBytes / 1024);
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
