using System;
using System.Collections.Generic;
using System.Linq;

namespace Harmoni.Core;

/// <summary>Modifier flags match Win32 RegisterHotKey (Alt=1, Ctrl=2, Shift=4, Win=8).</summary>
public sealed record HotkeyBinding(uint Modifiers, uint Vk)
{
    public const uint Alt = 1, Ctrl = 2, Shift = 4, Win = 8;

    public bool IsValid
    {
        get
        {
            if (!KeyNames.ContainsKey(Vk)) return false;
            bool fkey = Vk >= 0x70 && Vk <= 0x87;
            return (Modifiers & 0xF) != 0 || fkey;     // plain F-keys are allowed (e.g. F9); other keys need a modifier
        }
    }

    public override string ToString()
    {
        var parts = new List<string>();
        if ((Modifiers & Ctrl) != 0) parts.Add("Ctrl");
        if ((Modifiers & Alt) != 0) parts.Add("Alt");
        if ((Modifiers & Shift) != 0) parts.Add("Shift");
        if ((Modifiers & Win) != 0) parts.Add("Win");
        parts.Add(KeyNames.TryGetValue(Vk, out var n) ? n : $"0x{Vk:X2}");
        return string.Join("+", parts);
    }

    public static bool TryParse(string? text, out HotkeyBinding? binding)
    {
        binding = null;
        if (string.IsNullOrWhiteSpace(text)) return false;
        uint mods = 0; uint vk = 0;
        foreach (var raw in text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "ctrl": case "control": mods |= Ctrl; break;
                case "alt": mods |= Alt; break;
                case "shift": mods |= Shift; break;
                case "win": case "windows": mods |= Win; break;
                default:
                    var hit = KeyNames.FirstOrDefault(k => string.Equals(k.Value, raw, StringComparison.OrdinalIgnoreCase));
                    if (hit.Value == null || vk != 0) return false;
                    vk = hit.Key; break;
            }
        }
        if (vk == 0) return false;
        var b = new HotkeyBinding(mods, vk);
        if (!b.IsValid) return false;
        binding = b; return true;
    }

    public static readonly IReadOnlyDictionary<uint, string> KeyNames = BuildNames();
    private static Dictionary<uint, string> BuildNames()
    {
        var d = new Dictionary<uint, string>();
        for (uint c = 'A'; c <= 'Z'; c++) d[c] = ((char)c).ToString();
        for (uint c = '0'; c <= '9'; c++) d[c] = ((char)c).ToString();
        for (uint i = 1; i <= 24; i++) d[0x6F + i] = "F" + i;
        for (uint i = 0; i <= 9; i++) d[0x60 + i] = "Num" + i;
        d[0x20] = "Space"; d[0x0D] = "Enter"; d[0x09] = "Tab"; d[0x1B] = "Esc"; d[0x08] = "Backspace";
        d[0x2D] = "Insert"; d[0x2E] = "Delete"; d[0x24] = "Home"; d[0x23] = "End"; d[0x21] = "PageUp"; d[0x22] = "PageDown";
        d[0x25] = "Left"; d[0x26] = "Up"; d[0x27] = "Right"; d[0x28] = "Down";
        d[0x6A] = "Num*"; d[0x6B] = "Num+"; d[0x6D] = "Num-"; d[0x6E] = "Num."; d[0x6F] = "Num/";
        d[0xBA] = ";"; d[0xBB] = "="; d[0xBC] = ","; d[0xBD] = "-"; d[0xBE] = "."; d[0xBF] = "/"; d[0xC0] = "`";
        d[0xDB] = "["; d[0xDC] = "\\"; d[0xDD] = "]"; d[0xDE] = "'";
        d[0xB3] = "MediaPlayPause"; d[0xB0] = "MediaNext"; d[0xB1] = "MediaPrev"; d[0xB2] = "MediaStop";
        return d;
    }
}
