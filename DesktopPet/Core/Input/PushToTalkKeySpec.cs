using System;
using System.Collections.Generic;

namespace DesktopPet.Core.Input;

/// <summary>
/// Key binding for Push-to-Talk. Unlike <see cref="HotkeySpec"/> (which requires a modifier because
/// <c>RegisterHotKey</c> steals normal typing), Push-to-Talk runs through <c>WH_KEYBOARD_LL</c>
/// with hold-and-release semantics, so it allows safe standalone function/modifier keys (like
/// <c>F8</c>, <c>F9</c>, <c>RightCtrl</c>, <c>Pause</c>) as well as modifier combinations
/// (<c>Ctrl+Alt+V</c>, <c>Alt+V</c>).
/// </summary>
public readonly record struct PushToTalkKeySpec(HotkeyModifiers Modifiers, uint VirtualKey)
{
    /// <summary>Default Push-to-Talk key: F8 (non-intrusive, comfortable to hold).</summary>
    public static readonly PushToTalkKeySpec Default = new(HotkeyModifiers.None, 0x77); // F8

    private static readonly HashSet<uint> AllowedStandaloneVks = new()
    {
        0x70, 0x71, 0x72, 0x73, 0x74, 0x75, 0x76, 0x77, 0x78, 0x79, 0x7A, 0x7B, // F1..F12
        0xA3, // RightCtrl
        0xA5, // RightAlt
        0x13, // Pause
        0x91, // ScrollLock
        0x2D, // Insert
        0x14, // CapsLock
    };

    private static readonly Dictionary<string, uint> NameToVk = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Space"] = 0x20,
        ["Tab"] = 0x09,
        ["F1"] = 0x70, ["F2"] = 0x71, ["F3"] = 0x72, ["F4"] = 0x73,
        ["F5"] = 0x74, ["F6"] = 0x75, ["F7"] = 0x76, ["F8"] = 0x77,
        ["F9"] = 0x78, ["F10"] = 0x79, ["F11"] = 0x7A, ["F12"] = 0x7B,
        ["RightCtrl"] = 0xA3,
        ["RCtrl"] = 0xA3,
        ["RightAlt"] = 0xA5,
        ["RAlt"] = 0xA5,
        ["Pause"] = 0x13,
        ["ScrollLock"] = 0x91,
        ["Insert"] = 0x2D,
        ["CapsLock"] = 0x14,
        ["Home"] = 0x24,
        ["End"] = 0x23,
        ["PageUp"] = 0x21,
        ["PageDown"] = 0x22,
    };

    private static readonly Dictionary<uint, string> VkToName = BuildReverseMap();

    private static Dictionary<uint, string> BuildReverseMap()
    {
        var map = new Dictionary<uint, string>();
        foreach (var (name, vk) in NameToVk)
        {
            if (!map.ContainsKey(vk))
            {
                map[vk] = name;
            }
        }

        for (uint c = 'A'; c <= 'Z'; c++) map[c] = ((char)c).ToString();
        for (uint c = '0'; c <= '9'; c++) map[c] = ((char)c).ToString();
        return map;
    }

    public bool IsValid
    {
        get
        {
            if (!VkToName.ContainsKey(VirtualKey))
            {
                return false;
            }

            var hasModifier = (Modifiers & (HotkeyModifiers.Alt | HotkeyModifiers.Control | HotkeyModifiers.Shift | HotkeyModifiers.Win)) != HotkeyModifiers.None;
            return hasModifier || AllowedStandaloneVks.Contains(VirtualKey);
        }
    }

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

    public static bool TryParse(string? text, out PushToTalkKeySpec spec)
    {
        spec = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var tokens = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0)
        {
            return false;
        }

        var mods = HotkeyModifiers.None;
        uint vk = 0;

        foreach (var token in tokens)
        {
            if (tokens.Length > 1)
            {
                if (token.Equals("Ctrl", StringComparison.OrdinalIgnoreCase) || token.Equals("Control", StringComparison.OrdinalIgnoreCase))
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

                if (token.Equals("Win", StringComparison.OrdinalIgnoreCase) || token.Equals("Meta", StringComparison.OrdinalIgnoreCase))
                {
                    mods |= HotkeyModifiers.Win;
                    continue;
                }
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

        var candidate = new PushToTalkKeySpec(mods, vk);
        if (!candidate.IsValid)
        {
            return false;
        }

        spec = candidate;
        return true;
    }

    public static bool TryFromAvaloniaKey(Avalonia.Input.KeyModifiers modifiers, Avalonia.Input.Key key, out PushToTalkKeySpec spec)
    {
        spec = default;

        // Allow standalone RightCtrl / RightAlt directly as PTT keys.
        if (key == Avalonia.Input.Key.RightCtrl)
        {
            spec = new PushToTalkKeySpec(HotkeyModifiers.None, 0xA3);
            return true;
        }

        if (key == Avalonia.Input.Key.RightAlt)
        {
            spec = new PushToTalkKeySpec(HotkeyModifiers.None, 0xA5);
            return true;
        }

        var mods = HotkeyModifiers.None;
        if (modifiers.HasFlag(Avalonia.Input.KeyModifiers.Control)) mods |= HotkeyModifiers.Control;
        if (modifiers.HasFlag(Avalonia.Input.KeyModifiers.Alt)) mods |= HotkeyModifiers.Alt;
        if (modifiers.HasFlag(Avalonia.Input.KeyModifiers.Shift)) mods |= HotkeyModifiers.Shift;
        if (modifiers.HasFlag(Avalonia.Input.KeyModifiers.Meta)) mods |= HotkeyModifiers.Win;

        uint vk = key switch
        {
            >= Avalonia.Input.Key.A and <= Avalonia.Input.Key.Z => (uint)('A' + (key - Avalonia.Input.Key.A)),
            >= Avalonia.Input.Key.D0 and <= Avalonia.Input.Key.D9 => (uint)('0' + (key - Avalonia.Input.Key.D0)),
            >= Avalonia.Input.Key.F1 and <= Avalonia.Input.Key.F12 => (uint)(0x70 + (key - Avalonia.Input.Key.F1)),
            Avalonia.Input.Key.Space => 0x20,
            Avalonia.Input.Key.Tab => 0x09,
            Avalonia.Input.Key.Pause => 0x13,
            Avalonia.Input.Key.Scroll => 0x91,
            Avalonia.Input.Key.Insert => 0x2D,
            Avalonia.Input.Key.CapsLock => 0x14,
            Avalonia.Input.Key.Home => 0x24,
            Avalonia.Input.Key.End => 0x23,
            Avalonia.Input.Key.PageUp => 0x21,
            Avalonia.Input.Key.PageDown => 0x22,
            _ => 0,
        };

        if (vk == 0)
        {
            return false;
        }

        var candidate = new PushToTalkKeySpec(mods, vk);
        if (!candidate.IsValid)
        {
            return false;
        }

        spec = candidate;
        return true;
    }
}
