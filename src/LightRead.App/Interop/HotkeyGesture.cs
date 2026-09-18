using LightRead.App.Interop;

namespace LightRead.App.Interop;

/// <summary>一条快捷键的键位。Modifiers 为 0 就是裸键——翻页翻章默认就是裸方向键。</summary>
internal readonly record struct HotkeyGesture(uint Modifiers, uint VirtualKey)
{
    private static readonly Dictionary<string, uint> NamedKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Left"] = 0x25,
        ["Up"] = 0x26,
        ["Right"] = 0x27,
        ["Down"] = 0x28,
        ["Home"] = 0x24,
        ["End"] = 0x23,
        ["PageUp"] = 0x21,
        ["PageDown"] = 0x22,
        ["Space"] = 0x20,
        ["Enter"] = 0x0D,
        ["Escape"] = 0x1B,
        ["Tab"] = 0x09,
        ["Backquote"] = 0xC0,
        ["Oem3"] = 0xC0,
    };

    /// <summary>解析 "Alt+H"、"Control+Shift+F5" 这样的写法。</summary>
    public static bool TryParse(string? text, out HotkeyGesture gesture)
    {
        gesture = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        uint modifiers = 0;
        var virtualKey = 0u;
        var parts = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        foreach (var part in parts)
        {
            switch (part.ToUpperInvariant())
            {
                case "ALT":
                    modifiers |= NativeMethods.ModAlt;
                    continue;
                case "CTRL":
                case "CONTROL":
                    modifiers |= NativeMethods.ModControl;
                    continue;
                case "SHIFT":
                    modifiers |= NativeMethods.ModShift;
                    continue;
                case "WIN":
                case "WINDOWS":
                    modifiers |= NativeMethods.ModWin;
                    continue;
            }

            if (TryParseKey(part, out var key))
            {
                virtualKey = key;
                continue;
            }

            return false;
        }

        if (virtualKey == 0)
        {
            return false;
        }

        gesture = new HotkeyGesture(modifiers, virtualKey);
        return true;
    }

    public override string ToString()
    {
        var parts = new List<string>();
        if ((Modifiers & NativeMethods.ModControl) != 0)
        {
            parts.Add("Ctrl");
        }

        if ((Modifiers & NativeMethods.ModAlt) != 0)
        {
            parts.Add("Alt");
        }

        if ((Modifiers & NativeMethods.ModShift) != 0)
        {
            parts.Add("Shift");
        }

        if ((Modifiers & NativeMethods.ModWin) != 0)
        {
            parts.Add("Win");
        }

        parts.Add(VirtualKey is >= 0x30 and <= 0x5A ? ((char)VirtualKey).ToString() : $"0x{VirtualKey:X2}");
        return string.Join('+', parts);
    }

    private static bool TryParseKey(string part, out uint key)
    {
        key = 0;

        if (part.Length == 1 && char.IsAsciiLetterOrDigit(part[0]))
        {
            key = char.ToUpperInvariant(part[0]);
            return true;
        }

        if (part.Length is 2 or 3 && (part[0] is 'F' or 'f') && int.TryParse(part[1..], out var functionKey) &&
            functionKey is >= 1 and <= 24)
        {
            key = (uint)(0x70 + functionKey - 1);
            return true;
        }

        return NamedKeys.TryGetValue(part, out key);
    }
}
