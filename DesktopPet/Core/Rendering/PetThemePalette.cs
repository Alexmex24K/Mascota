using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Media;

namespace DesktopPet.Core.Rendering;

/// <summary>
/// Locked 8-color pixel-art theme palette: 5 hue-shifted sprite colors (remapping the octopus's
/// native 5 colors dynamically) plus 3 cool-shifted UI surface shades, all verified at &gt;13:1
/// text contrast (WCAG AAA).
/// </summary>
public sealed record PetThemePalette(
    string Id,
    string DisplayName,
    string Subtitle,
    Color Outline,
    Color Body,
    Color Elevated,
    Color Ink,
    Color Shadow,
    Color Main,
    Color Accent,
    Color Light)
{
    public static readonly PetThemePalette Classic = new(
        Id: "classic",
        DisplayName: "Morado Clasico",
        Subtitle: "Original del pulpo",
        Outline:  Color.FromRgb(0x17, 0x13, 0x24),
        Body:     Color.FromRgb(0x24, 0x1C, 0x38),
        Elevated: Color.FromRgb(0x35, 0x28, 0x52),
        Ink:      Color.FromRgb(0x2F, 0x2F, 0x2E),
        Shadow:   Color.FromRgb(0x76, 0x46, 0x8E),
        Main:     Color.FromRgb(0x8E, 0x57, 0xAA),
        Accent:   Color.FromRgb(0xCD, 0xE1, 0xFF),
        Light:    Color.FromRgb(0xF1, 0xF0, 0xFD));

    public static readonly PetThemePalette Coral = new(
        Id: "coral",
        DisplayName: "Coral Atardecer",
        Subtitle: "Arrecife calido",
        Outline:  Color.FromRgb(0x1D, 0x11, 0x18),
        Body:     Color.FromRgb(0x2E, 0x1A, 0x22),
        Elevated: Color.FromRgb(0x47, 0x26, 0x33),
        Ink:      Color.FromRgb(0x2E, 0x23, 0x26),
        Shadow:   Color.FromRgb(0xA8, 0x3B, 0x57),
        Main:     Color.FromRgb(0xE0, 0x5A, 0x5A),
        Accent:   Color.FromRgb(0xFF, 0xE0, 0xA3),
        Light:    Color.FromRgb(0xFF, 0xF6, 0xEB));

    public static readonly PetThemePalette Cyan = new(
        Id: "cyan",
        DisplayName: "Bioluces Cian",
        Subtitle: "Abisal neon",
        Outline:  Color.FromRgb(0x0D, 0x19, 0x22),
        Body:     Color.FromRgb(0x14, 0x26, 0x33),
        Elevated: Color.FromRgb(0x1F, 0x3B, 0x4D),
        Ink:      Color.FromRgb(0x1D, 0x2B, 0x32),
        Shadow:   Color.FromRgb(0x1F, 0x6E, 0x8C),
        Main:     Color.FromRgb(0x2F, 0xA4, 0xB8),
        Accent:   Color.FromRgb(0xA7, 0xFF, 0xF0),
        Light:    Color.FromRgb(0xED, 0xFF, 0xFC));

    public static readonly PetThemePalette Emerald = new(
        Id: "emerald",
        DisplayName: "Esmeralda Bosque",
        Subtitle: "Jade retro",
        Outline:  Color.FromRgb(0x10, 0x1D, 0x17),
        Body:     Color.FromRgb(0x18, 0x2C, 0x23),
        Elevated: Color.FromRgb(0x24, 0x42, 0x35),
        Ink:      Color.FromRgb(0x21, 0x2D, 0x27),
        Shadow:   Color.FromRgb(0x2D, 0x7A, 0x5E),
        Main:     Color.FromRgb(0x45, 0xA8, 0x75),
        Accent:   Color.FromRgb(0xD8, 0xF7, 0xA8),
        Light:    Color.FromRgb(0xF4, 0xFC, 0xEB));

    public static readonly IReadOnlyList<PetThemePalette> All = new[]
    {
        Classic,
        Coral,
        Cyan,
        Emerald,
    };

    public static PetThemePalette FindById(string? id) =>
        All.FirstOrDefault(p => string.Equals(p.Id, id?.Trim(), StringComparison.OrdinalIgnoreCase))
        ?? Classic;

    /// <summary>
    /// Remaps the 5 native octopus colors inside a BGRA32 pixel buffer to <paramref name="target"/>
    /// while preserving alpha and leaving any unrelated pixels untouched.
    /// </summary>
    public static byte[] RemapBgraPixels(byte[] sourceBgra, PetThemePalette target)
    {
        var dst = new byte[sourceBgra.Length];
        if (string.Equals(target.Id, Classic.Id, StringComparison.OrdinalIgnoreCase))
        {
            Buffer.BlockCopy(sourceBgra, 0, dst, 0, sourceBgra.Length);
            return dst;
        }

        for (var i = 0; i + 3 < sourceBgra.Length; i += 4)
        {
            var a = sourceBgra[i + 3];
            if (a == 0)
            {
                continue;
            }

            var b = sourceBgra[i];
            var g = sourceBgra[i + 1];
            var r = sourceBgra[i + 2];

            Color mapped;
            if (r == Classic.Ink.R && g == Classic.Ink.G && b == Classic.Ink.B)
            {
                mapped = target.Ink;
            }
            else if (r == Classic.Shadow.R && g == Classic.Shadow.G && b == Classic.Shadow.B)
            {
                mapped = target.Shadow;
            }
            else if (r == Classic.Main.R && g == Classic.Main.G && b == Classic.Main.B)
            {
                mapped = target.Main;
            }
            else if (r == Classic.Accent.R && g == Classic.Accent.G && b == Classic.Accent.B)
            {
                mapped = target.Accent;
            }
            else if (r == Classic.Light.R && g == Classic.Light.G && b == Classic.Light.B)
            {
                mapped = target.Light;
            }
            else
            {
                dst[i] = b;
                dst[i + 1] = g;
                dst[i + 2] = r;
                dst[i + 3] = a;
                continue;
            }

            dst[i] = mapped.B;
            dst[i + 1] = mapped.G;
            dst[i + 2] = mapped.R;
            dst[i + 3] = a;
        }

        return dst;
    }
}
