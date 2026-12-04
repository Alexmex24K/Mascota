using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using DesktopPet.Core.Configuration;
using DesktopPet.Core.Rendering;
using Microsoft.Extensions.Logging;

namespace DesktopPet.Core.Animation;

/// <summary>
/// Loads the shared sprite atlas bitmap and slices every animation clip
/// described in <see cref="AnimationSheetConfig"/> into frame rectangles.
/// Slicing is entirely data-driven — adding a new animation only requires
/// editing animations.json, never touching engine code.
/// </summary>
public sealed class SpriteAtlasLoader
{
    private readonly ILogger<SpriteAtlasLoader> _logger;

    public SpriteAtlasLoader(ILogger<SpriteAtlasLoader> logger)
    {
        _logger = logger;
    }

    public SpriteAtlas Load(AnimationSheetConfig config)
    {
        var atlasPath = Path.Combine(AppContext.BaseDirectory, config.Atlas.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(atlasPath))
        {
            throw new FileNotFoundException($"Sprite atlas not found at '{atlasPath}'. Check animations.json 'atlas' path.", atlasPath);
        }

        Bitmap bitmap = new(atlasPath);

        var clips = new Dictionary<string, AnimationClip>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, clipConfig) in config.Animations)
        {
            var frameWidth = clipConfig.FrameWidth ?? config.FrameWidth;
            var frameHeight = clipConfig.FrameHeight ?? config.FrameHeight;
            var y = clipConfig.OffsetY ?? clipConfig.Row * frameHeight;

            var frames = new List<Rect>(clipConfig.FrameCount);
            for (var i = 0; i < clipConfig.FrameCount; i++)
            {
                var column = clipConfig.StartColumn + i;
                var x = column * frameWidth;
                frames.Add(new Rect(x, y, frameWidth, frameHeight));
            }

            clips[name] = new AnimationClip
            {
                Name = name,
                FrameRects = frames,
                Fps = clipConfig.Fps,
                Loop = clipConfig.Loop,
                Priority = clipConfig.Priority,
                RenderScale = clipConfig.RenderScale,
                BottomPadding = clipConfig.BottomPadding,
            };
        }

        _logger.LogInformation("Loaded sprite atlas '{Path}' with {ClipCount} animation clips", atlasPath, clips.Count);

        var pixelSize = bitmap.PixelSize;
        var stride = pixelSize.Width * 4;
        var pixels = CopyPixelsBgra(bitmap, pixelSize, stride);

        // Optional companion music-mode sheet (same 7x7 layout with headphones on every visible frame).
        Bitmap? musicBitmap = null;
        byte[]? musicPixels = null;
        var musicPath = Path.Combine(Path.GetDirectoryName(atlasPath) ?? string.Empty, "octopus_music_atlas.png");
        if (File.Exists(musicPath))
        {
            musicBitmap = new Bitmap(musicPath);
            if (musicBitmap.PixelSize == pixelSize)
            {
                musicPixels = CopyPixelsBgra(musicBitmap, pixelSize, stride);
                _logger.LogInformation("Loaded music sprite atlas '{Path}'", musicPath);
            }
            else
            {
                _logger.LogWarning("Music sprite atlas size {MusicSize} does not match base {BaseSize}; ignoring", musicBitmap.PixelSize, pixelSize);
                musicBitmap.Dispose();
                musicBitmap = null;
            }
        }

        return new SpriteAtlas(bitmap, clips, config.FrameWidth, config.FrameHeight, pixels, stride, musicBitmap, musicPixels);
    }

    private static byte[] CopyPixelsBgra(Bitmap bitmap, PixelSize pixelSize, int stride)
    {
        var pixels = new byte[stride * pixelSize.Height];
        var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            bitmap.CopyPixels(new PixelRect(0, 0, pixelSize.Width, pixelSize.Height), handle.AddrOfPinnedObject(), pixels.Length, stride);
        }
        finally
        {
            handle.Free();
        }

        return pixels;
    }
}

/// <summary>
/// Immutable, loaded view of the sprite sheet: the bitmap plus every
/// resolved animation clip, ready for playback by <see cref="AnimationController"/>.
/// Also keeps a decoded copy of the pixel data so the UI layer can do
/// per-pixel alpha hit-testing and live palette skin remapping for both the standard
/// and headphones-on music atlas without losing source fidelity.
/// </summary>
public sealed class SpriteAtlas
{
    private readonly byte[] _pixels;
    private readonly int _stride;
    private readonly Bitmap _originalBitmap;
    private Bitmap? _remappedBitmap;

    private readonly Bitmap? _originalMusicBitmap;
    private readonly byte[]? _musicPixels;
    private Bitmap? _remappedMusicBitmap;

    public Bitmap Bitmap => _remappedBitmap ?? _originalBitmap;
    public bool HasMusicAtlas => _originalMusicBitmap is not null;
    public IReadOnlyDictionary<string, AnimationClip> Clips { get; }
    public int FrameWidth { get; }
    public int FrameHeight { get; }

    public SpriteAtlas(
        Bitmap bitmap,
        IReadOnlyDictionary<string, AnimationClip> clips,
        int frameWidth,
        int frameHeight,
        byte[] pixels,
        int stride,
        Bitmap? musicBitmap = null,
        byte[]? musicPixels = null)
    {
        _originalBitmap = bitmap;
        Clips = clips;
        FrameWidth = frameWidth;
        FrameHeight = frameHeight;
        _pixels = pixels;
        _stride = stride;
        _originalMusicBitmap = musicBitmap;
        _musicPixels = musicPixels;
    }

    /// <summary>Returns the headphones-on atlas when music is active (if loaded), or the standard atlas.</summary>
    public Bitmap GetBitmap(bool musicActive) =>
        musicActive && _originalMusicBitmap is not null
            ? (_remappedMusicBitmap ?? _originalMusicBitmap)
            : Bitmap;

    /// <summary>
    /// Remaps the 5 native octopus colors in-place into crisp WriteableBitmaps for both the standard
    /// and music sprite sheets while keeping the original pixels lossless for future skin switches.
    /// </summary>
    public void ApplyPalette(PetThemePalette palette)
    {
        var previousBase = _remappedBitmap;
        var previousMusic = _remappedMusicBitmap;

        if (string.Equals(palette.Id, PetThemePalette.Classic.Id, StringComparison.OrdinalIgnoreCase))
        {
            _remappedBitmap = null;
            _remappedMusicBitmap = null;
            previousBase?.Dispose();
            previousMusic?.Dispose();
            return;
        }

        _remappedBitmap = BuildRemappedBitmap(_pixels, _originalBitmap.PixelSize, palette);
        _remappedMusicBitmap = _musicPixels is not null && _originalMusicBitmap is not null
            ? BuildRemappedBitmap(_musicPixels, _originalMusicBitmap.PixelSize, palette)
            : null;

        previousBase?.Dispose();
        previousMusic?.Dispose();
    }

    private static WriteableBitmap BuildRemappedBitmap(byte[] sourceBgra, PixelSize size, PetThemePalette palette)
    {
        var remapped = PetThemePalette.RemapBgraPixels(sourceBgra, palette);
        var wb = new WriteableBitmap(size, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Unpremul);
        using (var fb = wb.Lock())
        {
            Marshal.Copy(remapped, 0, fb.Address, remapped.Length);
        }

        return wb;
    }

    public AnimationClip GetClip(string name)
    {
        if (Clips.TryGetValue(name, out var clip))
        {
            return clip;
        }

        throw new KeyNotFoundException($"Animation clip '{name}' was not found in animations.json");
    }

    /// <summary>Alpha (0-255) of the pixel at the given atlas coordinates, or 0 when out of bounds.</summary>
    public byte GetAlphaAt(int x, int y)
    {
        var height = _pixels.Length / _stride;
        if (x < 0 || y < 0 || y >= height || x * 4 + 3 >= _stride)
        {
            return 0;
        }

        return _pixels[y * _stride + x * 4 + 3];
    }
}
