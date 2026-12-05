namespace LogiCoolJ.Hardware.Protocol;

/// <summary>
/// Friendly names for REPROG_CONTROLS_V4 control ids (CIDs), shared by the host and the InputProbe tool. Names come from the
/// public Solaar special_keys table (lib/logitech_receiver/special_keys.py); the list is a curated subset, not a measurement.
/// An id that is not listed is shown as "Control 0x00XX".
/// </summary>
public static class ControlNames
{
    private static readonly Dictionary<ushort, string> Known = new()
    {
        [0x0003] = "Mute", [0x0005] = "Next track", [0x0006] = "Previous track", [0x0007] = "Stop", [0x0008] = "Application switcher",
        [0x000A] = "Calculator", [0x000B] = "Calendar", [0x000E] = "Mail", [0x0028] = "Media player", [0x002F] = "Webcam",
        [0x0034] = "Fn key", [0x003C] = "Refresh", [0x003E] = "Search", [0x0040] = "Sleep", [0x004C] = "Print screen",
        [0x004D] = "Pause / Break", [0x004E] = "Scroll lock", [0x004F] = "Contextual menu",
        [0x0050] = "Left button", [0x0051] = "Right button", [0x0052] = "Middle button", [0x0053] = "Back", [0x0056] = "Forward",
        [0x0059] = "Button 6", [0x005A] = "Scroll left", [0x005C] = "Scroll right", [0x005E] = "Button 9", [0x005F] = "Button 10",
        [0x006E] = "Show desktop", [0x006F] = "Screen lock",
        [0x0070] = "Fn+F1", [0x0071] = "Fn+F2", [0x0072] = "Fn+F3", [0x0073] = "Fn+F4", [0x0074] = "Fn+F5", [0x0075] = "Fn+F6",
        [0x0076] = "Fn+F7", [0x0077] = "Fn+F8", [0x0078] = "Fn+F9", [0x0079] = "Fn+F10", [0x007A] = "Fn+F11", [0x007B] = "Fn+F12",
        [0x00A2] = "On-screen keyboard", [0x00A4] = "Sleep (combo)", [0x00A6] = "Settings", [0x00AE] = "Show desktop (HID++)",
        [0x00BA] = "App switch", [0x00BB] = "Home", [0x00BC] = "Menu", [0x00BD] = "Back (multi-platform)", [0x00BE] = "Insert",
        [0x00BF] = "Screen capture", [0x00C0] = "Fn+Down", [0x00C1] = "Fn+Up", [0x00C2] = "Lock",
        [0x00C3] = "Gesture button", [0x00C4] = "Smart shift", [0x00C5] = "Microphone", [0x00C6] = "Wi-Fi",
        [0x00C7] = "Brightness down", [0x00C8] = "Brightness up", [0x00C9] = "Display out", [0x00CA] = "View open apps",
        [0x00CB] = "View all apps", [0x00CC] = "Switch app", [0x00CD] = "Fn inversion", [0x00CE] = "Back (multi-platform)",
        [0x00CF] = "Forward (multi-platform)", [0x00D0] = "Gesture button (multi-platform)",
        [0x00D1] = "Easy-Switch 1", [0x00D2] = "Easy-Switch 2", [0x00D3] = "Easy-Switch 3", [0x00D4] = "Search (multi-platform)",
        [0x00D7] = "Virtual gesture button", [0x00DD] = "Language switch", [0x00DE] = "F-Lock", [0x00DF] = "Switch highlight",
        [0x00E0] = "Task view", [0x00E1] = "Action center", [0x00E2] = "Backlight down", [0x00E3] = "Backlight up",
        [0x00E4] = "Previous track", [0x00E5] = "Play / Pause", [0x00E6] = "Next track", [0x00E7] = "Mute",
        [0x00E8] = "Volume down", [0x00E9] = "Volume up", [0x00EA] = "Context menu", [0x00ED] = "DPI change", [0x00EE] = "New tab",
        [0x00EF] = "F2", [0x00F0] = "F3", [0x00F1] = "F4", [0x00F2] = "F5", [0x00F3] = "F6", [0x00F4] = "F7", [0x00F5] = "F8", [0x00F6] = "F1",
        [0x00FD] = "DPI switch", [0x00FE] = "Show desktop", [0x00FF] = "App switch / dashboard", [0x0100] = "App switch 2",
        [0x0101] = "Fn inversion hot key", [0x0103] = "Dictation", [0x0108] = "Emoji", [0x0109] = "App switch / launchpad",
        [0x010A] = "Screen capture", [0x011C] = "Mute microphone", [0x011D] = "Do not disturb", [0x011F] = "Refresh", [0x0120] = "Close tab",
    };

    /// <summary>The known name, or an empty string.</summary>
    public static string KnownOrEmpty(ushort cid) => Known.TryGetValue(cid, out var n) ? n : "";

    /// <summary>The known name, or "Control 0x00XX".</summary>
    public static string Name(ushort cid) => Known.TryGetValue(cid, out var n) ? n : $"Control 0x{cid:X4}";
}
