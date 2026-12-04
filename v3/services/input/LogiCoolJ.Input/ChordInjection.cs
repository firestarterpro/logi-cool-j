namespace LogiCoolJ.Input;

/// <summary>Turns "Ctrl+C" or a comma-separated sequence "Ctrl+C, Win+V" into balanced key presses (every down has its up).</summary>
public static class ChordInjection
{
    public const int MaxChords = 8;

    public const int MaxTextLength = 2000;

    /// <summary>Types text as Unicode code units (layout independent). Newlines become Enter.</summary>
    public static bool TryBuildText(string? text, out List<SyntheticInput> inputs, out string? error)
    {
        inputs = new List<SyntheticInput>();
        error = null;
        if (string.IsNullOrEmpty(text)) { error = "no text given"; return false; }
        if (text.Length > MaxTextLength) { error = $"at most {MaxTextLength} characters per action"; return false; }
        foreach (var c in text.Replace("\r\n", "\n"))
        {
            if (c == '\n') { inputs.Add(SyntheticInput.Key(0x0D, true)); inputs.Add(SyntheticInput.Key(0x0D, false)); continue; }
            inputs.Add(SyntheticInput.Unicode(c, true));
            inputs.Add(SyntheticInput.Unicode(c, false));
        }
        return true;
    }

    public static bool TryBuild(string? text, out List<SyntheticInput> inputs, out string? error)
    {
        inputs = new List<SyntheticInput>();
        error = null;
        if (string.IsNullOrWhiteSpace(text)) { error = "no keys given"; return false; }
        var chords = text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (chords.Length == 0) { error = "no keys given"; return false; }
        if (chords.Length > MaxChords) { error = $"at most {MaxChords} chords per action"; return false; }
        foreach (var c in chords)
        {
            if (!KeyChord.TryParse(c, out var chord, out error)) return false;
            if (chord.IsMouse) { error = "mouse buttons cannot be sent as keys"; return false; }
            var mods = new List<ushort>();
            foreach (var m in new[] { Modifiers.Ctrl, Modifiers.Alt, Modifiers.Shift, Modifiers.Win })
                if (chord.Modifiers.HasFlag(m)) mods.Add(VirtualKeys.KeyFor(m));
            foreach (var m in mods) inputs.Add(SyntheticInput.Key(m, true));
            inputs.Add(SyntheticInput.Key(chord.Vk, true));
            inputs.Add(SyntheticInput.Key(chord.Vk, false));
            for (var i = mods.Count - 1; i >= 0; i--) inputs.Add(SyntheticInput.Key(mods[i], false));
        }
        return true;
    }
}
