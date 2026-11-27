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
/// Captures the primary desktop monitor using Win32 GDI (<c>BitBlt</c> + <c>GetDIBits</c>) and
/// encodes a downscaled PNG data URL via Avalonia's built-in Skia encoder — zero extra NuGet
/// packages required.
/// </summary>
public sealed partial class Win32ScreenCaptureService : IScreenCaptureService
{
    private const int MaxWidth = 1280;
    private const int SmCxScreen = 0;
    private const int SmCyScreen = 1;
    private const uint SrcCopy = 0x00CC0020;
    private const uint CaptureBlt = 0x40000000;
    private const uint DibRgbColors = 0;

    private readonly ILogger<Win32ScreenCaptureService> _logger;

    public Win32ScreenCaptureService(ILogger<Win32ScreenCaptureService> logger)
    {
        _logger = logger;
    }

    public unsafe string? CaptureScreenDataUrl()
    {
        var width = GetSystemMetrics(SmCxScreen);
        var height = GetSystemMetrics(SmCyScreen);
        if (width <= 0 || height <= 0)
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
                return null;
            }

            memDc = CreateCompatibleDC(screenDc);
            hBitmap = CreateCompatibleBitmap(screenDc, width, height);
            if (memDc == IntPtr.Zero || hBitmap == IntPtr.Zero)
            {
                return null;
            }

            oldBitmap = SelectObject(memDc, hBitmap);
            if (!BitBlt(memDc, 0, 0, width, height, screenDc, 0, 0, SrcCopy | CaptureBlt))
            {
                return null;
            }

            var bmi = new BitmapInfoHeader
            {
                biSize = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
                biWidth = width,
                biHeight = -height, // top-down DIB
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0, // BI_RGB
            };

            var pixelBytes = new byte[width * height * 4];
            fixed (byte* dst = pixelBytes)
            {
                var lines = GetDIBits(memDc, hBitmap, 0, (uint)height, (IntPtr)dst, ref bmi, DibRgbColors);
                if (lines == 0)
                {
                    return null;
                }
            }

            using var full = new WriteableBitmap(
                new PixelSize(width, height),
                new Vector(96, 96),
                PixelFormat.Bgra8888,
                AlphaFormat.Opaque);

            using (var fb = full.Lock())
            {
                Marshal.Copy(pixelBytes, 0, fb.Address, pixelBytes.Length);
            }

            Bitmap toEncode = full;
            Bitmap? scaled = null;
            if (width > MaxWidth)
            {
                var targetHeight = (int)Math.Round(height * (MaxWidth / (double)width));
                scaled = full.CreateScaledBitmap(new PixelSize(MaxWidth, Math.Max(1, targetHeight)), BitmapInterpolationMode.MediumQuality);
                toEncode = scaled;
            }

            try
            {
                using var ms = new MemoryStream();
                toEncode.Save(ms);
                var base64 = Convert.ToBase64String(ms.ToArray());
                _logger.LogInformation("Captured screen ({Width}x{Height} -> {EncodedW}x{EncodedH}, {Kb} KB PNG)",
                    width, height, toEncode.PixelSize.Width, toEncode.PixelSize.Height, ms.Length / 1024);
                return $"data:image/png;base64,{base64}";
            }
            finally
            {
                scaled?.Dispose();
            }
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
