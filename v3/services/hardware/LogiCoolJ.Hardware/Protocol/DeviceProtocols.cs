using LogiCoolJ.Contracts.Hardware;

namespace LogiCoolJ.Hardware.Protocol;

/// <summary>HID++ 2.0 feature ids and function numbers used by the adapters (Phase 4 probes).</summary>
public static class Hidpp
{
    public const ushort FeatureReprog = 0x1B04;        // CID reporting / divert
    public const ushort FeatureLowResWheel = 0x2130;   // wheel reporting: fn0 get, fn1 set, bit0 = diverted to HID++
    public const ushort FeatureBrightness = 0x8040;    // Keypad backlight
    public const ushort FeatureBattery = 0x1004;       // Unified battery
    public const ushort FeatureDialpadEncoder = 0x4610;

    public const int ReprogGetCidReporting = 2, ReprogSetCidReporting = 3;
    public const int BrightnessGet = 1, BrightnessSet = 2; // Set verified by probes; Get is the standard function number, NOT probed
    public const int BatteryGetStatus = 1;
    public const int EncoderSetReporting = 3;

    /// <summary>Divert flags the probes OR into the reporting byte (0x03).</summary>
    public const byte DivertFlags = 0x03;
    public const byte DivertBit = 0x01, DivertValidBit = 0x02, PersistBit = 0x04, PersistValidBit = 0x08;

    /// <summary>Flags to write back on restore: divert cleared, dvalid set so the device applies the change (REPROG v4 valid-bit layout);
    /// pvalid is set as well when the original carried the persist bit.</summary>
    public static byte RestoreFlags(byte originalFlags)
    {
        var f = (byte)((originalFlags & ~DivertBit) | DivertValidBit);
        if ((originalFlags & PersistBit) != 0) f |= PersistValidBit;
        return f;
    }

    public static byte[] SetCidReporting(ushort cid, CidReporting r) =>
        new[] { (byte)(cid >> 8), (byte)cid, r.Flags, (byte)(r.Remap >> 8), (byte)r.Remap, r.Flags2 };

    public static byte[] GetCidParams(ushort cid) => new[] { (byte)(cid >> 8), (byte)cid };

    /// <summary>Reply of function 2: cid(2), flags, remap(2), flags2.</summary>
    public static CidReporting ParseCidReporting(ReadOnlySpan<byte> reply) =>
        new(reply[2], (ushort)((reply[3] << 8) | reply[4]), reply[5]);

    /// <summary>Brightness request body: byte4 = 0x00, byte5 = level (probe: 11 FF idx 2B 00 level).</summary>
    public static byte[] BrightnessParams(int level) => new byte[] { 0x00, (byte)Math.Clamp(level, 10, 100) };

    /// <summary>Held CIDs from a diverted-buttons notification: big-endian pairs from byte 4 until the first zero.</summary>
    public static HashSet<ushort> ParseHeldCids(ReadOnlySpan<byte> report)
    {
        var held = new HashSet<ushort>();
        for (var off = 4; off + 1 < report.Length; off += 2)
        {
            var cid = (ushort)((report[off] << 8) | report[off + 1]);
            if (cid == 0) break;
            held.Add(cid);
        }
        return held;
    }
}

public readonly record struct CidReporting(byte Flags, ushort Remap, byte Flags2)
{
    public CidReporting Diverted() => this with { Flags = (byte)(Flags | Hidpp.DivertFlags) };
    /// <summary>The snapshot as it is stored: a divert bit already present in the read flags (left over from a failed claim) is not "original".</summary>
    public CidReporting AsOriginal() => this with { Flags = (byte)(Flags & ~Hidpp.DivertBit) };
    public CidReporting ForRestore() => this with { Flags = Hidpp.RestoreFlags(Flags) };
}

/// <summary>Keypad constants and input decoding.</summary>
public static class KeypadProtocol
{
    public const ushort VendorId = 0x046D, ProductId = 0xC354, VendorUsagePage = 0xFF43;
    public const ushort Col01Usage = 0x1A02, Col02Usage = 0x1A08, Col03Usage = 0x1A10;
    public const int Col03OutputBytes = 4095;
    public const ushort PageKeyPreviousCid = 0x01A1, PageKeyNextCid = 0x01A2;
    public static readonly IReadOnlyList<ushort> PageKeyCids = new[] { PageKeyPreviousCid, PageKeyNextCid };

    public static string[] LogitechProcessNames { get; } =
    {
        "logioptionsplus", "logioptionsplus_agent", "logioptionsplus_appbroker",
        "LogiPluginService", "LogiPluginServiceExt", "LogiPluginServiceTool",
    };

    /// <summary>The Logi Plugin Service processes that drive the Creative Console (Keypad LCD / Dialpad) under Options+.</summary>
    public static string[] LogitechPluginServiceNames { get; } = { "LogiPluginService", "LogiPluginServiceExt", "LogiPluginServiceTool" };

    public static ControlId PageKey(ushort cid) => new(ControlKind.PageKey, cid == PageKeyNextCid ? 1 : 0);

    /// <summary>Col02 key state report: 13 FF 02 00, byte 5 == 1, at least 32 bytes; held LCD keys are bytes 6.. with values 1-9.</summary>
    public static HashSet<int>? ParseLcdKeys(ReadOnlySpan<byte> report)
    {
        if (report.Length < 32 || report[0] != 0x13 || report[1] != 0xFF || report[2] != 0x02 || report[3] != 0x00 || report[5] != 1)
            return null;
        var keys = new HashSet<int>();
        for (var i = 6; i < report.Length; i++)
            if (report[i] is >= 1 and <= 9) keys.Add(report[i] - 1);
        return keys;
    }

    /// <summary>Col01 diverted page keys: 11 FF {reprogIndex} 00 then CID pairs. Returns the held page-key CIDs.</summary>
    public static HashSet<ushort>? ParsePageKeys(ReadOnlySpan<byte> report, byte reprogIndex)
    {
        if (report.Length < 6 || report[0] != 0x11 || report[1] != 0xFF || report[2] != reprogIndex || report[3] != 0x00) return null;
        var held = Hidpp.ParseHeldCids(report);
        held.IntersectWith(PageKeyCids);
        return held;
    }
}

/// <summary>Dialpad constants and input decoding.</summary>
public static class DialpadProtocol
{
    public const ushort VendorId = 0x046D, ProductId = 0xBC00, VendorUsagePage = 0xFF43, HidppUsage = 0x0202;
    /// <summary>Corner buttons TL, TR, BL, BR map to Button 0-3.</summary>
    public static readonly IReadOnlyList<ushort> ButtonCids = new ushort[] { 0x0053, 0x0056, 0x0059, 0x005A };
    public const byte EncoderRoller = 0, EncoderDial = 1;

    public static ControlId Button(ushort cid)
    {
        for (var i = 0; i < ButtonCids.Count; i++) if (ButtonCids[i] == cid) return new ControlId(ControlKind.Button, i);
        throw new ArgumentOutOfRangeException(nameof(cid));
    }

    /// <summary>Encoder notification: 11 FF {encIndex} 00 {encoder} {signed delta}. The roller reports inverted sign; normalized here.</summary>
    public static (ControlId Control, int Delta)? ParseEncoder(ReadOnlySpan<byte> report, byte encoderIndex)
    {
        if (report.Length < 6 || report[0] != 0x11 || report[1] != 0xFF || report[2] != encoderIndex || (report[3] & 0x0F) != 0) return null;
        var enc = report[4];
        if (enc is not (EncoderRoller or EncoderDial)) return null;
        var raw = unchecked((sbyte)report[5]);
        if (raw == 0) return null;
        var delta = enc == EncoderRoller ? -raw : raw;
        return (new ControlId(enc == EncoderRoller ? ControlKind.Roller : ControlKind.Dial, 0), delta);
    }

    /// <summary>Diverted corner-button notification: 11 FF {reprogIndex} 00 then held CID pairs. Returns held button CIDs.</summary>
    public static HashSet<ushort>? ParseButtons(ReadOnlySpan<byte> report, byte reprogIndex)
    {
        if (report.Length < 6 || report[0] != 0x11 || report[1] != 0xFF || report[2] != reprogIndex || (report[3] & 0x0F) != 0) return null;
        var held = Hidpp.ParseHeldCids(report);
        held.IntersectWith(ButtonCids);
        return held;
    }

    /// <summary>Unified battery getStatus reply: percent, level, charging status byte. Charging statuses 1-4 are treated as charging (status meaning not verified by the probes).</summary>
    public static (int Percent, bool Charging) ParseBattery(ReadOnlySpan<byte> reply) =>
        (reply[0], reply[2] is >= 1 and <= 4);
}

/// <summary>Turns decoded report state into Down/Up transitions, deduplicating repeats.</summary>
public sealed class HeldSetTracker<T> where T : notnull
{
    private HashSet<T> _held = new();
    public IReadOnlyCollection<T> Held => _held;

    public (List<T> Down, List<T> Up) Update(IReadOnlyCollection<T> current)
    {
        var down = current.Where(c => !_held.Contains(c)).ToList();
        var up = _held.Where(h => !current.Contains(h)).ToList();
        _held = new HashSet<T>(current);
        return (down, up);
    }

    public List<T> Clear()
    {
        var up = _held.ToList();
        _held = new HashSet<T>();
        return up;
    }
}
