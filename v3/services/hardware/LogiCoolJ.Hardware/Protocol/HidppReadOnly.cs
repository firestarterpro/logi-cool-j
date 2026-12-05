namespace LogiCoolJ.Hardware.Protocol;

/// <summary>How the parameters of an allowlisted getter are constrained.</summary>
public enum GetterParams
{
    /// <summary>No parameter bytes at all.</summary>
    None,
    /// <summary>Exactly the bytes in <see cref="ReadOnlyGetter.Fixed"/>.</summary>
    Exact,
    /// <summary>One index byte (entity / control / sensor index, 0..0x7F).</summary>
    Index1,
    /// <summary>Two bytes: a control id (CID), big-endian.</summary>
    Cid,
    /// <summary>IRoot GetFeature: two bytes, a feature id.</summary>
    FeatureId,
}

/// <summary>One (feature id, function index) pair that may be sent. Everything not listed here is refused.</summary>
public sealed record ReadOnlyGetter(ushort FeatureId, byte Function, string Name, GetterParams Rule = GetterParams.None, byte[]? Fixed = null, byte MinVersion = 0, string Source = "");

/// <summary>
/// Hard allowlist of HID++ 2.0 GETTER functions. The device-settings probe can only send a request that appears here, with
/// parameters that satisfy the entry's rule. There is deliberately no deny-list logic: unknown means refused.
/// Function indices follow Solaar (lib/logitech_receiver/hidpp20.py, settings_templates.py; "fnid" 0x10 = function 1, 0x20 = 2, ...)
/// and the OpenLogi feature pages (https://openlogi.org/hidpp/features). Entries marked "Spec" are the Logitech-published
/// getter at function 0 of that feature (not confirmed in public code beyond the feature id).
/// </summary>
public static class HidppReadOnlyGate
{
    /// <summary>Features that must never receive any request from the probe (listed only): DFU, reset, factory/engineering and unknown ones.</summary>
    public static readonly IReadOnlySet<ushort> NeverCall = new HashSet<ushort>
    {
        0x00C0, 0x00C1, 0x00C2, 0x00C3, 0x00D0,   // DFU control / DFU
        0x1802,                                   // DeviceReset
        0x1803, 0x1805, 0x1806, 0x1813, 0x1816,   // generic test, OOB state, configurable props, undocumented, BLE pre-pairing
        0x1830, 0x1891, 0x18A1, 0x1E02, 0x1EB0,   // PowerModes (no public getter), hidden/engineering
    };

    public static readonly IReadOnlyList<ReadOnlyGetter> Getters = new ReadOnlyGetter[]
    {
        new(0x0000, 0, "IRoot.GetFeature", GetterParams.FeatureId, Source: "HID++ 2.0 IRoot"),
        new(0x0000, 1, "IRoot.GetProtocolVersion", Source: "HID++ 2.0 IRoot"),
        new(0x0001, 0, "FeatureSet.GetCount", Source: "Solaar hidpp20.py"),
        new(0x0001, 1, "FeatureSet.GetFeatureId", GetterParams.Index1, Source: "Solaar hidpp20.py"),
        new(0x0003, 0, "DeviceFwVersion.GetEntityCount (only byte 0 is read)", Source: "Solaar hidpp20.py"),
        new(0x0003, 1, "DeviceFwVersion.GetFwInfo", GetterParams.Index1, Source: "Solaar hidpp20.py"),
        new(0x0005, 0, "DeviceName.GetCount", Source: "Solaar hidpp20.py"),
        new(0x0005, 1, "DeviceName.GetName", GetterParams.Index1, Source: "Solaar hidpp20.py"),
        new(0x0020, 0, "ConfigChange.Get (raw)", Source: "Spec fn0; no public decode"),
        new(0x1000, 0, "BatteryStatus.GetStatus", Source: "Solaar hidpp20.py"),
        new(0x1000, 1, "BatteryStatus.GetCapability", Source: "Spec"),
        new(0x1004, 0, "UnifiedBattery.GetCapabilities", Source: "Solaar hidpp20.py"),
        new(0x1004, 1, "UnifiedBattery.GetStatus", Source: "Solaar hidpp20.py"),
        new(0x1814, 0, "ChangeHost.GetHostInfo", Source: "Solaar settings_templates.py ChangeHost"),
        new(0x1982, 0, "Backlight2.GetBacklightConfig", Source: "Solaar hidpp20.py class Backlight"),
        new(0x1982, 2, "Backlight2.GetLevelRange (v3)", MinVersion: 3, Source: "Solaar settings_templates.py Backlight2Level"),
        new(0x1983, 1, "Backlight3.GetTimed (param 09)", GetterParams.Exact, new byte[] { 0x09 }, Source: "Solaar settings_templates.py Backlight3 read_fnid 0x10 suffix 09"),
        new(0x1B04, 0, "ReprogControlsV4.GetControlCount", Source: "Solaar hidpp20.py"),
        new(0x1B04, 1, "ReprogControlsV4.GetControlInfo", GetterParams.Index1, Source: "Solaar hidpp20.py"),
        new(0x1B04, 2, "ReprogControlsV4.GetCidReporting", GetterParams.Cid, Source: "Solaar hidpp20.py; Hidpp.ReprogGetCidReporting"),
        new(0x1E00, 0, "EnableHiddenFeatures.GetEnabled", Source: "Solaar issue 3308"),
        new(0x1F20, 1, "ADCMeasurement.GetPowerOffMinutes (v2)", MinVersion: 2, Source: "Solaar settings_templates.py ADCPower read_fnid 0x10"),
        new(0x2110, 0, "SmartShift.GetRatchetMode", Source: "Solaar settings_templates.py"),
        new(0x2111, 0, "SmartShiftEnhanced.GetCapabilities", Source: "Solaar settings_templates.py"),
        new(0x2111, 1, "SmartShiftEnhanced.GetRatchetMode", Source: "Solaar settings_templates.py"),
        new(0x2130, 0, "LowResWheel.GetWheelReporting (bit0 = diverted to HID++)", Source: "Solaar settings_templates.py LowresMode read_fnid 0x00"),
        new(0x2121, 0, "HiResWheel.GetCapability", Source: "Solaar settings_templates.py"),
        new(0x2121, 1, "HiResWheel.GetWheelMode", Source: "Solaar settings_templates.py HiresSmooth* read_fnid 0x10"),
        new(0x2201, 0, "AdjustableDPI.GetSensorCount", Source: "Solaar hidpp20.py"),
        new(0x2201, 1, "AdjustableDPI.GetDpiList (sensor 0)", GetterParams.Exact, new byte[] { 0x00 }, Source: "Solaar settings_templates.py"),
        new(0x2201, 2, "AdjustableDPI.GetDpi (sensor 0)", GetterParams.Exact, new byte[] { 0x00 }, Source: "Solaar settings_templates.py read_fnid 0x20"),
        new(0x40A0, 0, "FnInversion.Get", Source: "Solaar settings_templates.py FnSwap"),
        new(0x40A2, 0, "NewFnInversion.Get", Source: "Solaar hidpp20.py get_new_fn_inversion"),
        new(0x40A3, 0, "FnInversionForMultiHost.Get (current host ff)", GetterParams.Exact, new byte[] { 0xFF }, Source: "Solaar settings_templates.py K375sFnSwap; OpenLogi"),
        new(0x4521, 0, "DisableKeys.GetMask", Source: "Solaar settings_templates.py DisableKeyboardKeys"),
        new(0x4521, 1, "DisableKeys.GetState", Source: "Solaar settings_templates.py read_fnid 0x10"),
        new(0x4531, 0, "MultiPlatform.GetInfo (raw)", Source: "Solaar settings_templates.py Multiplatform read_fnid 0x00"),
        new(0x8040, 0, "BrightnessControl.GetInfo", Source: "Solaar settings_templates.py BrightnessControl"),
        new(0x8040, 1, "BrightnessControl.GetBrightness", Source: "Solaar settings_templates.py default read"),
        new(0x8040, 3, "BrightnessControl.GetOnOff", Source: "Solaar settings_templates.py read 0x30"),
    };

    public static ReadOnlyGetter? Find(ushort featureId, int function, ReadOnlySpan<byte> parameters, int featureVersion)
    {
        if (NeverCall.Contains(featureId)) return null;
        foreach (var g in Getters)
        {
            if (g.FeatureId != featureId || g.Function != function || featureVersion < g.MinVersion) continue;
            var ok = g.Rule switch
            {
                GetterParams.None => parameters.Length == 0,
                GetterParams.Exact => parameters.SequenceEqual(g.Fixed),
                GetterParams.Index1 => parameters.Length == 1 && parameters[0] < 0x80,
                GetterParams.Cid => parameters.Length == 2,
                GetterParams.FeatureId => parameters.Length == 2,
                _ => false,
            };
            if (ok) return g;
        }
        return null;
    }

    public static bool IsAllowed(ushort featureId, int function, ReadOnlySpan<byte> parameters, int featureVersion = 255) =>
        Find(featureId, function, parameters, featureVersion) != null;
}

public sealed class HidppGateException(string message) : InvalidOperationException(message);

/// <summary>One FeatureSet entry: index, id, type flags (from getFeatureID byte 2) and version (byte 3).</summary>
public readonly record struct HidppFeatureEntry(byte Index, ushort Id, byte TypeFlags, byte Version)
{
    // Solaar FeatureFlag: INTERNAL 0x20, HIDDEN 0x40, OBSOLETE 0x80; Logitech spec also defines 0x10 (manufacturing deactivatable) and 0x08.
    public bool Obsolete => (TypeFlags & 0x80) != 0;
    public bool Hidden => (TypeFlags & 0x40) != 0;
    public bool Engineering => (TypeFlags & 0x20) != 0;
    public bool ManufacturingDeactivatable => (TypeFlags & 0x10) != 0;
    public bool ComplianceDeactivatable => (TypeFlags & 0x08) != 0;
    public string FlagText()
    {
        var p = new List<string>();
        if (Obsolete) p.Add("obsolete");
        if (Hidden) p.Add("hidden");
        if (Engineering) p.Add("engineering");
        if (ManufacturingDeactivatable) p.Add("mfg-deactivatable");
        if (ComplianceDeactivatable) p.Add("compliance-deactivatable");
        return p.Count == 0 ? "-" : string.Join(",", p);
    }
}

/// <summary>
/// Read-only HID++ session: every request goes through <see cref="HidppReadOnlyGate"/>. Enumerates the FULL FeatureSet
/// (index 1..count, entries kept as a list so nothing can collapse) and records anything unexpected in <see cref="Warnings"/>.
/// </summary>
public sealed class HidppReadOnlySession
{
    private readonly HidppClient _client;
    private readonly TimeSpan _timeout;
    private readonly Dictionary<ushort, HidppFeatureEntry> _byId = new();

    private HidppReadOnlySession(HidppClient client, TimeSpan timeout) { _client = client; _timeout = timeout; }

    public List<HidppFeatureEntry> Entries { get; } = new();
    public List<string> Warnings { get; } = new();
    /// <summary>Count reported by FeatureSet.GetCount (excludes IRoot at index 0).</summary>
    public int ReportedCount { get; private set; }
    public (byte Major, byte Minor)? ProtocolVersion { get; private set; }

    public bool TryGet(ushort featureId, out HidppFeatureEntry entry) => _byId.TryGetValue(featureId, out entry);

    public static async Task<HidppReadOnlySession> OpenAsync(HidppClient client, TimeSpan timeout, CancellationToken ct)
    {
        var s = new HidppReadOnlySession(client, timeout);
        var ping = await s.RawAsync(0x00, 0x0000, 1, null, 255, ct).ConfigureAwait(false);
        if (ping.Length >= 2) s.ProtocolVersion = (ping[0], ping[1]);
        var root = await s.RawAsync(0x00, 0x0000, 0, new byte[] { 0x00, 0x01 }, 255, ct).ConfigureAwait(false);
        var fsIndex = root[0];
        s.Add(new HidppFeatureEntry(0, 0x0000, 0, 0));
        if (fsIndex == 0) { s.Warnings.Add("FeatureSet (0x0001) not reported by IRoot."); return s; }
        s.Add(new HidppFeatureEntry(fsIndex, 0x0001, 0, root.Length > 2 ? root[2] : (byte)0));
        var count = (await s.RawAsync(fsIndex, 0x0001, 0, null, 255, ct).ConfigureAwait(false))[0];
        s.ReportedCount = count;
        for (var i = 1; i <= count; i++)
        {
            try
            {
                var a = await s.RawAsync(fsIndex, 0x0001, 1, new[] { (byte)i }, 255, ct).ConfigureAwait(false);
                var e = new HidppFeatureEntry((byte)i, (ushort)((a[0] << 8) | a[1]), a[2], a[3]);
                if (i == fsIndex) { s.Entries.RemoveAll(x => x.Index == fsIndex); s._byId.Remove(0x0001); }
                s.Add(e);
            }
            catch (Exception ex) when (ex is HidppException or TimeoutException)
            {
                s.Warnings.Add($"index {i}: getFeatureID failed ({ex.Message})");
            }
        }
        s.Entries.Sort((x, y) => x.Index.CompareTo(y.Index));
        if (s.Entries.Count != count + 1)
            s.Warnings.Add($"FeatureSet reported {count} features (+IRoot) but {s.Entries.Count} entries were read.");
        return s;
    }

    private void Add(HidppFeatureEntry e)
    {
        Entries.Add(e);
        if (!_byId.TryAdd(e.Id, e)) Warnings.Add($"feature id {e.Id:X4} appears at more than one index (first at {_byId[e.Id].Index}, again at {e.Index}).");
    }

    /// <summary>Sends one allowlisted getter by feature id. Throws <see cref="HidppGateException"/> for anything not allowlisted (nothing is written).</summary>
    public Task<byte[]> GetAsync(ushort featureId, int function, byte[]? parameters, CancellationToken ct, int echoBytes = 0)
    {
        if (!_byId.TryGetValue(featureId, out var e)) throw new HidppGateException($"Feature {featureId:X4} is not present on this device.");
        return RawAsync(e.Index, featureId, function, parameters, e.Version, ct, echoBytes);
    }

    private Task<byte[]> RawAsync(byte index, ushort featureId, int function, byte[]? parameters, int version, CancellationToken ct, int echoBytes = 0)
    {
        if (!HidppReadOnlyGate.IsAllowed(featureId, function, parameters ?? Array.Empty<byte>(), version))
            throw new HidppGateException($"Refused: ({featureId:X4}, fn {function}) is not an allowlisted read-only getter with these parameters.");
        return _client.RequestAsync(index, function, parameters, _timeout, ct, echoBytes);
    }
}
