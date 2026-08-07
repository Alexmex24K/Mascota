using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using DesktopPet.Core.Configuration;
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

        return new SpriteAtlas(bitmap, clips, config.FrameWidth, config.FrameHeight, pixels, stride);
    }
}

/// <summary>
/// Immutable, loaded view of the sprite sheet: the bitmap plus every
/// resolved animation clip, ready for playback by <see cref="AnimationController"/>.
/// Also keeps a decoded copy of the pixel data so the UI layer can do
/// per-pixel alpha hit-testing without touching Avalonia's rendering APIs.
/// </summary>
public sealed class SpriteAtlas
{
    private readonly byte[] _pixels;
    private readonly int _stride;

    public Bitmap Bitmap { get; }
    public IReadOnlyDictionary<string, AnimationClip> Clips { get; }
    public int FrameWidth { get; }
    public int FrameHeight { get; }

    public SpriteAtlas(Bitmap bitmap, IReadOnlyDictionary<string, AnimationClip> clips, int frameWidth, int frameHeight, byte[] pixels, int stride)
    {
        Bitmap = bitmap;
        Clips = clips;
        FrameWidth = frameWidth;
        FrameHeight = frameHeight;
        _pixels = pixels;
        _stride = stride;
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
