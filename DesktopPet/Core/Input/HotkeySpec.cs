using System;
using System.Collections.Generic;

namespace DesktopPet.Core.Input;

[Flags]
public enum HotkeyModifiers : uint
{
    None = 0,
    Alt = 0x0001,
    Control = 0x0002,
    Shift = 0x0004,
    Win = 0x0008,
    NoRepeat = 0x4000,
}

/// <summary>
/// Pure value type representing a configurable Win32 global hotkey (e.g. <c>Alt+Space</c>,
/// <c>Ctrl+Shift+P</c>). Requires at least one modifier key so ordinary typing is never hijacked.
/// </summary>
public readonly record struct HotkeySpec(HotkeyModifiers Modifiers, uint VirtualKey)
{
    public static readonly HotkeySpec Default = new(HotkeyModifiers.Alt, 0x20); // Alt+Space

    private static readonly Dictionary<string, uint> NameToVk = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Space"] = 0x20,
        ["Enter"] = 0x0D,
        ["Tab"] = 0x09,
        ["F1"] = 0x70, ["F2"] = 0x71, ["F3"] = 0x72, ["F4"] = 0x73,
        ["F5"] = 0x74, ["F6"] = 0x75, ["F7"] = 0x76, ["F8"] = 0x77,
        ["F9"] = 0x78, ["F10"] = 0x79, ["F11"] = 0x7A, ["F12"] = 0x7B,
        ["Up"] = 0x26, ["Down"] = 0x28, ["Left"] = 0x25, ["Right"] = 0x27,
        ["Home"] = 0x24, ["End"] = 0x23, ["PageUp"] = 0x21, ["PageDown"] = 0x22,
        ["Insert"] = 0x2D, ["Delete"] = 0x2E,
    };

    private static readonly Dictionary<uint, string> VkToName = BuildReverseMap();

    private static Dictionary<uint, string> BuildReverseMap()
    {
        var map = new Dictionary<uint, string>();
        foreach (var (name, vk) in NameToVk)
        {
            map[vk] = name;
        }

        for (uint c = 'A'; c <= 'Z'; c++)
        {
            map[c] = ((char)c).ToString();
        }

        for (uint c = '0'; c <= '9'; c++)
        {
            map[c] = ((char)c).ToString();
        }

        return map;
    }

    public bool IsValid =>
        (Modifiers & (HotkeyModifiers.Alt | HotkeyModifiers.Control | HotkeyModifiers.Shift | HotkeyModifiers.Win)) != HotkeyModifiers.None
        && VkToName.ContainsKey(VirtualKey);

    public string Format()
    {
        if (!IsValid)
        {
            return string.Empty;
        }

        var parts = new List<string>(4);
        if ((Modifiers & HotkeyModifiers.Control) != 0) parts.Add("Ctrl");
        if ((Modifiers & HotkeyModifiers.Alt) != 0) parts.Add("Alt");
        if ((Modifiers & HotkeyModifiers.Shift) != 0) parts.Add("Shift");
        if ((Modifiers & HotkeyModifiers.Win) != 0) parts.Add("Win");
        parts.Add(VkToName[VirtualKey]);
        return string.Join("+", parts);
    }

    public static bool TryParse(string? text, out HotkeySpec spec)
    {
        spec = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var tokens = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length < 2)
        {
            return false;
        }

        var mods = HotkeyModifiers.None;
        uint vk = 0;

        foreach (var token in tokens)
        {
            if (token.Equals("Ctrl", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("Control", StringComparison.OrdinalIgnoreCase))
            {
                mods |= HotkeyModifiers.Control;
                continue;
            }

            if (token.Equals("Alt", StringComparison.OrdinalIgnoreCase))
            {
                mods |= HotkeyModifiers.Alt;
                continue;
            }

            if (token.Equals("Shift", StringComparison.OrdinalIgnoreCase))
            {
                mods |= HotkeyModifiers.Shift;
                continue;
            }

            if (token.Equals("Win", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("Meta", StringComparison.OrdinalIgnoreCase))
            {
                mods |= HotkeyModifiers.Win;
                continue;
            }

            if (vk != 0)
            {
                return false;
            }

            if (token.Length == 1)
            {
                var ch = char.ToUpperInvariant(token[0]);
                if (ch is (>= 'A' and <= 'Z') or (>= '0' and <= '9'))
                {
                    vk = ch;
                    continue;
                }
            }

            if (NameToVk.TryGetValue(token, out var mapped))
            {
                vk = mapped;
                continue;
            }

            return false;
        }

        var candidate = new HotkeySpec(mods, vk);
        if (!candidate.IsValid)
        {
            return false;
        }

        spec = candidate;
        return true;
    }

    public static bool TryFromAvaloniaKey(Avalonia.Input.KeyModifiers modifiers, Avalonia.Input.Key key, out HotkeySpec spec)
    {
        spec = default;
        var mods = HotkeyModifiers.None;
        if (modifiers.HasFlag(Avalonia.Input.KeyModifiers.Control)) mods |= HotkeyModifiers.Control;
        if (modifiers.HasFlag(Avalonia.Input.KeyModifiers.Alt)) mods |= HotkeyModifiers.Alt;
        if (modifiers.HasFlag(Avalonia.Input.KeyModifiers.Shift)) mods |= HotkeyModifiers.Shift;
        if (modifiers.HasFlag(Avalonia.Input.KeyModifiers.Meta)) mods |= HotkeyModifiers.Win;

        if (mods == HotkeyModifiers.None)
        {
            return false;
        }

        uint vk = key switch
        {
            >= Avalonia.Input.Key.A and <= Avalonia.Input.Key.Z => (uint)('A' + (key - Avalonia.Input.Key.A)),
            >= Avalonia.Input.Key.D0 and <= Avalonia.Input.Key.D9 => (uint)('0' + (key - Avalonia.Input.Key.D0)),
            >= Avalonia.Input.Key.F1 and <= Avalonia.Input.Key.F12 => (uint)(0x70 + (key - Avalonia.Input.Key.F1)),
            Avalonia.Input.Key.Space => 0x20,
            Avalonia.Input.Key.Enter => 0x0D,
            Avalonia.Input.Key.Tab => 0x09,
            Avalonia.Input.Key.Up => 0x26,
            Avalonia.Input.Key.Down => 0x28,
            Avalonia.Input.Key.Left => 0x25,
            Avalonia.Input.Key.Right => 0x27,
            Avalonia.Input.Key.Home => 0x24,
            Avalonia.Input.Key.End => 0x23,
            Avalonia.Input.Key.PageUp => 0x21,
            Avalonia.Input.Key.PageDown => 0x22,
            Avalonia.Input.Key.Insert => 0x2D,
            Avalonia.Input.Key.Delete => 0x2E,
            _ => 0,
        };

        if (vk == 0)
        {
            return false;
        }

        spec = new HotkeySpec(mods, vk);
        return spec.IsValid;
    }
}
