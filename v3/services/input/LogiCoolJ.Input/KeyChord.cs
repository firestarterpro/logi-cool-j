using System.Globalization;

namespace LogiCoolJ.Input;

[Flags]
public enum Modifiers { None = 0, Ctrl = 1, Shift = 2, Alt = 4, Win = 8 }

/// <summary>A trigger: modifiers plus one key (virtual-key code) or one mouse button.</summary>
public readonly record struct KeyChord(Modifiers Modifiers, ushort Vk, MouseButton Button)
{
    public bool IsMouse => Button != MouseButton.None;

    public override string ToString()
    {
        var parts = new List<string>();
        if (Modifiers.HasFlag(Modifiers.Ctrl)) parts.Add("Ctrl");
        if (Modifiers.HasFlag(Modifiers.Alt)) parts.Add("Alt");
        if (Modifiers.HasFlag(Modifiers.Shift)) parts.Add("Shift");
        if (Modifiers.HasFlag(Modifiers.Win)) parts.Add("Win");
        parts.Add(IsMouse ? "Mouse:" + Button : VirtualKeys.Name(Vk));
        return string.Join("+", parts);
    }

    /// <summary>Parses "Ctrl+Shift+F5", "LaunchApp2", "Mouse:X1", "VK:0xB7". Returns false with a reason on failure.</summary>
    public static bool TryParse(string? text, out KeyChord chord, out string? error)
    {
        chord = default; error = null;
        if (string.IsNullOrWhiteSpace(text)) { error = "empty chord"; return false; }
        var mods = Modifiers.None;
        ushort vk = 0; var button = MouseButton.None;
        var parts = text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) { error = "empty chord"; return false; }
        for (var i = 0; i < parts.Length; i++)
        {
            var p = parts[i];
            var last = i == parts.Length - 1;
            var m = ModifierName(p);
            if (m != Modifiers.None && !last) { mods |= m; continue; }
            if (!last) { error = $"'{p}' is not a modifier"; return false; }
            if (p.StartsWith("Mouse:", StringComparison.OrdinalIgnoreCase))
            {
                if (!Enum.TryParse(p[6..], true, out button) || button == MouseButton.None) { error = $"unknown mouse button '{p}'"; return false; }
                if (button is MouseButton.Left or MouseButton.Right) { error = "left and right buttons cannot be remapped (they must always work)"; return false; }
            }
            else if (!VirtualKeys.TryParse(p, out vk)) { error = $"unknown key '{p}'"; return false; }
            else if (VirtualKeys.IsModifier(vk)) { error = $"a modifier ('{p}') cannot be the main key of a chord"; return false; }
        }
        chord = new KeyChord(mods, vk, button);
        return true;
    }

    private static Modifiers ModifierName(string p) => p.ToLowerInvariant() switch
    {
        "ctrl" or "control" => Modifiers.Ctrl,
        "shift" => Modifiers.Shift,
        "alt" => Modifiers.Alt,
        "win" or "windows" or "meta" or "super" => Modifiers.Win,
        _ => Modifiers.None,
    };
}

/// <summary>Windows virtual-key names used in input.json (documented in INPUT_LAYER.md).</summary>
public static class VirtualKeys
{
    public const ushort LShift = 0xA0, RShift = 0xA1, LCtrl = 0xA2, RCtrl = 0xA3, LAlt = 0xA4, RAlt = 0xA5, LWin = 0x5B, RWin = 0x5C;
    public const ushort Shift = 0x10, Ctrl = 0x11, Alt = 0x12;
    /// <summary>Unassigned VK used to mask a lone Win/Alt release after a suppressed chord (stops the Start menu or menu bar opening).</summary>
    public const ushort Mask = 0xE8;

    private static readonly Dictionary<string, ushort> ByName = Build();
    private static readonly Dictionary<ushort, string> ByVk = ByName.GroupBy(kv => kv.Value).ToDictionary(g => g.Key, g => g.First().Key);

    private static Dictionary<string, ushort> Build()
    {
        var d = new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase);
        for (var i = 1; i <= 24; i++) d["F" + i] = (ushort)(0x70 + i - 1);
        for (var c = 'A'; c <= 'Z'; c++) d[c.ToString()] = c;
        for (var n = 0; n <= 9; n++) { d[n.ToString(CultureInfo.InvariantCulture)] = (ushort)('0' + n); d["D" + n] = (ushort)('0' + n); d["NumPad" + n] = (ushort)(0x60 + n); }
        void Add(ushort vk, params string[] names) { foreach (var n in names) d[n] = vk; }
        Add(0x08, "Backspace", "Back"); Add(0x09, "Tab"); Add(0x0D, "Enter", "Return"); Add(0x13, "Pause", "Break");
        Add(0x14, "CapsLock", "Capital"); Add(0x1B, "Escape", "Esc"); Add(0x20, "Space"); Add(0x21, "PageUp", "Prior"); Add(0x22, "PageDown", "Next");
        Add(0x23, "End"); Add(0x24, "Home"); Add(0x25, "Left"); Add(0x26, "Up"); Add(0x27, "Right"); Add(0x28, "Down");
        Add(0x2C, "PrintScreen", "Snapshot"); Add(0x2D, "Insert"); Add(0x2E, "Delete", "Del"); Add(0x5D, "Apps", "Menu", "ContextMenu");
        Add(0x5F, "Sleep"); Add(0x90, "NumLock"); Add(0x91, "ScrollLock"); Add(0x6A, "Multiply"); Add(0x6B, "Add"); Add(0x6D, "Subtract");
        Add(0x6E, "Decimal"); Add(0x6F, "Divide");
        Add(0xA6, "BrowserBack"); Add(0xA7, "BrowserForward"); Add(0xA8, "BrowserRefresh"); Add(0xA9, "BrowserStop"); Add(0xAA, "BrowserSearch");
        Add(0xAB, "BrowserFavorites"); Add(0xAC, "BrowserHome"); Add(0xAD, "VolumeMute"); Add(0xAE, "VolumeDown"); Add(0xAF, "VolumeUp");
        Add(0xB0, "MediaNext", "MediaNextTrack"); Add(0xB1, "MediaPrevious", "MediaPreviousTrack"); Add(0xB2, "MediaStop"); Add(0xB3, "MediaPlayPause");
        Add(0xB4, "LaunchMail"); Add(0xB5, "LaunchMediaSelect"); Add(0xB6, "LaunchApp1", "MyComputer"); Add(0xB7, "LaunchApp2", "Calculator");
        Add(0xBA, "Semicolon"); Add(0xBB, "Equals", "Plus"); Add(0xBC, "Comma"); Add(0xBD, "Minus"); Add(0xBE, "Period");
        Add(0xBF, "Slash"); Add(0xC0, "Backquote", "Grave"); Add(0xDB, "LeftBracket"); Add(0xDC, "Backslash"); Add(0xDD, "RightBracket"); Add(0xDE, "Quote");
        Add(LShift, "LShift"); Add(RShift, "RShift"); Add(LCtrl, "LCtrl"); Add(RCtrl, "RCtrl"); Add(LAlt, "LAlt"); Add(RAlt, "RAlt");
        Add(LWin, "LWin"); Add(RWin, "RWin"); Add(Shift, "ShiftKey"); Add(Ctrl, "ControlKey"); Add(Alt, "AltKey");
        return d;
    }

    public static bool TryParse(string name, out ushort vk)
    {
        if (name.StartsWith("VK:", StringComparison.OrdinalIgnoreCase))
        {
            var s = name[3..];
            if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s[2..];
            if (ushort.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out vk) && vk is > 0 and < 0xFF) return true;
            vk = 0; return false;
        }
        return ByName.TryGetValue(name, out vk);
    }

    /// <summary>Key names the trigger parser understands (offered in the Keys &amp; Buttons editor for keys the browser cannot see), without raw VK: forms.</summary>
    public static IReadOnlyList<string> Names { get; } = ByName.Keys.Where(n => !n.StartsWith("D", StringComparison.Ordinal) || n.Length != 2 || !char.IsDigit(n[1]))
        .Where(n => !IsModifier(ByName[n])).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();

    public static string Name(ushort vk) => ByVk.TryGetValue(vk, out var n) ? n : $"VK:0x{vk:X2}";

    public static bool IsModifier(ushort vk) => ModifierOf(vk) != Modifiers.None;

    public static Modifiers ModifierOf(ushort vk) => vk switch
    {
        LShift or RShift or Shift => Modifiers.Shift,
        LCtrl or RCtrl or Ctrl => Modifiers.Ctrl,
        LAlt or RAlt or Alt => Modifiers.Alt,
        LWin or RWin => Modifiers.Win,
        _ => Modifiers.None,
    };

    /// <summary>Concrete key to press for a modifier when injecting a chord.</summary>
    public static ushort KeyFor(Modifiers m) => m switch
    {
        Modifiers.Ctrl => LCtrl, Modifiers.Shift => LShift, Modifiers.Alt => LAlt, Modifiers.Win => LWin, _ => 0,
    };
}
