using System.Text;
using System.Text.Json;
using LogiCoolJ.Hardware.Adapters;
using LogiCoolJ.Hardware.Hid;
using LogiCoolJ.Hardware.Protocol;

/// <summary>
/// `features`: READ-ONLY map of every HID++ 2.0 feature on the owner's devices (full FeatureSet with type flags and versions)
/// plus decoded values from an allowlist of documented GETTER functions (HidppReadOnlyGate). No set/write function can be sent.
/// Serial numbers, unit ids and device paths are never read or printed.
/// </summary>
internal static class Features
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);
    private static readonly Dictionary<ushort, string> Roles = new()
    {
        [0xB35B] = "MX Keys", [0xB031] = "MX Lift", [0xC354] = "MX Creative Keypad", [0xBC00] = "MX Creative Dialpad",
    };

    private sealed record Reading(string Feature, string Name, int Fn, string Params, string Hex, string Text, string? Error);
    private sealed record Control(ushort Cid, ushort Tid, byte Flags, byte Addl, byte? RepFlags, ushort Remap, byte RepFlags2, string? Error);
    private sealed class DeviceReport
    {
        public ushort Pid; public string Role = "";
        public string Collection = ""; public ushort Usage;
        public string Protocol = "";
        public HidppReadOnlySession? Session;
        public List<Reading> Readings = new();
        public List<Control> Controls = new();
        public List<(bool Ok, string Text)> Checks = new();
        public string? Fatal;
    }

    public static async Task<int> RunAsync(string[] args)
    {
        string? jsonPath = null; HashSet<ushort>? only = null; var all = false;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--json" && i + 1 < args.Length) jsonPath = args[++i];
            else if (args[i] == "--pid" && i + 1 < args.Length)
            {
                var v = args[++i];
                if (v.Equals("all", StringComparison.OrdinalIgnoreCase)) all = true;
                else only = v.Split(',').Select(p => Convert.ToUInt16(p, 16)).ToHashSet();
            }
        }
        only ??= all ? null : Roles.Keys.ToHashSet();

        var running = LogitechProcessDetector.AllRunning();
        Console.WriteLine("# LogiCoolJ device feature map (READ-ONLY: allowlisted HID++ getters only; nothing is written)");
        Console.WriteLine(running.Count == 0 ? "Logitech processes running: none" : "Logitech processes running: " + string.Join(", ", running));
        Console.WriteLine();

        var provider = new WindowsHidProvider();
        var cols = provider.Enumerate().Where(i => i.VendorId == 0x046D).ToList();
        var reports = new List<DeviceReport>();
        foreach (var g in cols.GroupBy(i => i.ProductId).OrderBy(g => g.Key))
        {
            if (only != null && !only.Contains(g.Key)) continue;
            var info = Pick(g.Key, g.ToList());
            if (info == null) continue;
            var rep = new DeviceReport { Pid = g.Key, Role = Roles.TryGetValue(g.Key, out var r) ? r : "Logitech device", Collection = $"{info.UsagePage:X4}:{info.Usage:X4}", Usage = info.Usage };
            reports.Add(rep);
            try { await ProbeAsync(provider, info, rep); }
            catch (Exception ex) { rep.Fatal = $"{ex.GetType().Name}: {ex.Message}"; }
            Print(rep);
        }
        foreach (var p in (only ?? new HashSet<ushort>()).Where(p => reports.All(r => r.Pid != p)))
            Console.WriteLine($"PID {p:X4} {(Roles.TryGetValue(p, out var rn) ? rn : "")}: no HID++ collection found (device off, asleep or not paired?)");

        PrintImplications(reports, running);
        if (jsonPath != null) WriteJson(jsonPath, reports);
        return 0;
    }

    private static HidCollectionInfo? Pick(ushort pid, List<HidCollectionInfo> g) => pid switch
    {
        // Keypad: the HID++ vendor collection the hardware adapter uses (Col01, FF43:1A02).
        0xC354 => g.FirstOrDefault(i => i.UsagePage == KeypadProtocol.VendorUsagePage && i.Usage == KeypadProtocol.Col01Usage),
        0xBC00 => g.FirstOrDefault(i => i.UsagePage == DialpadProtocol.VendorUsagePage && i.Usage == DialpadProtocol.HidppUsage)
                  ?? g.FirstOrDefault(i => i.UsagePage == DialpadProtocol.VendorUsagePage && i.OutputReportLength == 20),
        _ => g.FirstOrDefault(i => i.UsagePage == 0xFF43 && i.OutputReportLength == 20) ?? g.FirstOrDefault(i => i.UsagePage == 0xFF00 && i.OutputReportLength == 20),
    };

    private static async Task ProbeAsync(IHidProvider provider, HidCollectionInfo info, DeviceReport rep)
    {
        await using var col = provider.Open(info, HidAccess.ReadWriteShared);
        var client = new HidppClient((r, t) => col.WriteAsync(r, t).AsTask(), info.OutputReportLength);
        using var stop = new CancellationTokenSource();
        var reader = Task.Run(async () =>
        {
            var buf = new byte[Math.Max(64, info.InputReportLength)];
            while (!stop.IsCancellationRequested)
            {
                int n; try { n = await col.ReadAsync(buf, stop.Token); } catch { return; }
                if (n > 0) client.TryHandleReport(buf.AsSpan(0, n));
            }
        });
        try
        {
            var s = await HidppReadOnlySession.OpenAsync(client, Timeout, CancellationToken.None);
            rep.Session = s;
            if (s.ProtocolVersion is { } pv) rep.Protocol = $"{pv.Major}.{pv.Minor}";
            foreach (var e in s.Entries) await ReadFeatureAsync(s, e, rep);
            Assumptions(rep);
        }
        finally { stop.Cancel(); await Task.WhenAny(reader, Task.Delay(500)); }
    }

    private static async Task Try(DeviceReport rep, HidppReadOnlySession s, HidppFeatureEntry e, int fn, byte[]? p, string name, Func<byte[], (string Text, string Hex)> decode)
    {
        var fid = $"{e.Id:X4}";
        var ps = p == null || p.Length == 0 ? "" : Convert.ToHexString(p);
        try
        {
            var r = await s.GetAsync(e.Id, fn, p, CancellationToken.None);
            var (text, hex) = decode(r);
            rep.Readings.Add(new Reading(fid, name, fn, ps, hex, text, null));
        }
        catch (HidppGateException) { throw; }
        catch (Exception ex) { rep.Readings.Add(new Reading(fid, name, fn, ps, "", "", ex is HidppException he ? $"device error 0x{he.ErrorCode:X2}" : ex.Message)); }
    }

    private static string Hex(byte[] r, int n = 12) => Convert.ToHexString(r, 0, Math.Min(n, r.Length));
    private static int Be(byte[] r, int o) => (r[o] << 8) | r[o + 1];
    private static int Le(byte[] r, int o) => r[o] | (r[o + 1] << 8);

    private static async Task ReadFeatureAsync(HidppReadOnlySession s, HidppFeatureEntry e, DeviceReport rep)
    {
        if (HidppReadOnlyGate.NeverCall.Contains(e.Id) || e.Id is 0x0000 or 0x0001 or 0x1D4B) return; // listed only / IRoot, FeatureSet already read
        switch (e.Id)
        {
            case 0x0003: await ReadFwAsync(s, e, rep); return;
            case 0x0005: await ReadNameAsync(s, e, rep); return;
            case 0x1B04: await ReadReprogAsync(s, e, rep); return;
        }
        foreach (var g in HidppReadOnlyGate.Getters.Where(g => g.FeatureId == e.Id && g.Rule is GetterParams.None or GetterParams.Exact && e.Version >= g.MinVersion))
            await Try(rep, s, e, g.Function, g.Fixed, g.Name, r => (Decode(e.Id, g.Function, r), Hex(r)));
    }

    private static async Task ReadFwAsync(HidppReadOnlySession s, HidppFeatureEntry e, DeviceReport rep)
    {
        byte count;
        try { count = (await s.GetAsync(0x0003, 0, null, CancellationToken.None))[0]; } // only byte 0 (entity count); unit id bytes are discarded
        catch (HidppGateException) { throw; }
        catch (Exception ex) { rep.Readings.Add(new Reading("0003", "DeviceFwVersion.GetEntityCount", 0, "", "", "", ex.Message)); return; }
        rep.Readings.Add(new Reading("0003", "DeviceFwVersion.GetEntityCount", 0, "", "", $"{count} firmware entities", null));
        for (var i = 0; i < count && i < 8; i++)
            await Try(rep, s, e, 1, new[] { (byte)i }, "DeviceFwVersion.GetFwInfo", r =>
            {
                var kind = r[0] & 0x0F;
                var name = new string(r.Skip(1).Take(3).Select(b => b is >= 0x20 and < 0x7F ? (char)b : '?').ToArray());
                var kindText = kind switch { 0 => "firmware", 1 => "bootloader", 2 => "hardware", 3 => "other", _ => $"type{kind}" };
                return ($"entity {i}: {kindText} {name} v{r[4]:X2}.{r[5]:X2} build {Be(r, 6):X4}", Hex(r, 8));
            });
    }

    private static async Task ReadNameAsync(HidppReadOnlySession s, HidppFeatureEntry e, DeviceReport rep)
    {
        try
        {
            var len = (await s.GetAsync(0x0005, 0, null, CancellationToken.None))[0];
            var name = new List<byte>();
            while (name.Count < len && name.Count < 64)
            {
                var chunk = await s.GetAsync(0x0005, 1, new[] { (byte)name.Count }, CancellationToken.None);
                name.AddRange(chunk.Take(Math.Min(16, len - name.Count)));
            }
            rep.Readings.Add(new Reading("0005", "DeviceName.GetName", 1, "", "", "name: " + Encoding.ASCII.GetString(name.ToArray()), null));
        }
        catch (HidppGateException) { throw; }
        catch (Exception ex) { rep.Readings.Add(new Reading("0005", "DeviceName.GetName", 1, "", "", "", ex.Message)); }
    }

    private static async Task ReadReprogAsync(HidppReadOnlySession s, HidppFeatureEntry e, DeviceReport rep)
    {
        int count;
        try { count = (await s.GetAsync(0x1B04, 0, null, CancellationToken.None))[0]; }
        catch (HidppGateException) { throw; }
        catch (Exception ex) { rep.Readings.Add(new Reading("1B04", "ReprogControlsV4.GetControlCount", 0, "", "", "", ex.Message)); return; }
        rep.Readings.Add(new Reading("1B04", "ReprogControlsV4.GetControlCount", 0, "", "", $"{count} controls", null));
        for (var i = 0; i < count; i++)
        {
            try
            {
                var r = await s.GetAsync(0x1B04, 1, new[] { (byte)i }, CancellationToken.None);
                var cid = (ushort)Be(r, 0); var tid = (ushort)Be(r, 2);
                byte? rf = null; ushort remap = 0; byte rf2 = 0; string? err = null;
                try
                {
                    var rr = await s.GetAsync(0x1B04, Hidpp.ReprogGetCidReporting, Hidpp.GetCidParams(cid), CancellationToken.None, echoBytes: 2);
                    var c = Hidpp.ParseCidReporting(rr); rf = c.Flags; remap = c.Remap; rf2 = c.Flags2;
                }
                catch (HidppGateException) { throw; }
                catch (Exception ex) { err = ex is HidppException he ? $"reporting n/a (0x{he.ErrorCode:X2})" : ex.Message; }
                rep.Controls.Add(new Control(cid, tid, r[4], r.Length > 8 ? r[8] : (byte)0, rf, remap, rf2, err));
            }
            catch (HidppGateException) { throw; }
            catch (Exception ex) { rep.Controls.Add(new Control(0, 0, 0, 0, null, 0, 0, $"control {i}: {ex.Message}")); }
        }
    }

    private static string Decode(ushort id, int fn, byte[] r)
    {
        try
        {
            switch (id, fn)
            {
                case (0x1000, 0): return $"level {r[0]}%, next {r[1]}%, status code {r[2]}";
                case (0x1004, 0): return $"capabilities raw {Hex(r, 4)} (byte0 levels, byte1 flags)";
                case (0x1004, 1):
                {
                    var st = r[2] switch { 0 => "discharging", 1 => "charging", 2 => "charging (slow)", 3 => "full", 4 => "error", _ => $"code {r[2]}" };
                    var lv = new List<string>(); if ((r[1] & 1) != 0) lv.Add("critical"); if ((r[1] & 2) != 0) lv.Add("low"); if ((r[1] & 4) != 0) lv.Add("good"); if ((r[1] & 8) != 0) lv.Add("full");
                    return $"{r[0]}% , level [{string.Join(",", lv)}], {st}";
                }
                case (0x1814, 0): return $"hosts {r[0]}, current host index {r[1]}";
                case (0x1982, 0):
                {
                    var mode = (r[1] >> 3) & 3;
                    return $"enabled={r[0]} options=0x{r[1]:X2} mode={mode} supported=0x{r[2]:X2} effects=0x{Le(r, 3):X4} level={r[5]} " +
                           $"| durations (raw*5 s per Solaar): hands-out {Le(r, 6) * 5}s, hands-in {Le(r, 8) * 5}s, powered {Le(r, 10) * 5}s (raw {Le(r, 6)}/{Le(r, 8)}/{Le(r, 10)})";
                }
                case (0x1982, 2): return $"level count {r[0]}";
                case (0x1983, 1): return $"timed value {Be(r, 0)} (units unverified; Solaar range 0..1000)";
                case (0x1E00, 0): return r[0] == 0 ? "hidden features DISABLED" : "hidden features ENABLED";
                case (0x1F20, 1): return $"power off after {r[0]} min (0 = never)";
                case (0x2110, 0): return $"mode {(r[0] == 1 ? "freespin" : r[0] == 2 ? "ratchet" : r[0].ToString())}, auto-disengage {r[1]}, default {r[2]}";
                case (0x2111, 0): return $"caps raw {Hex(r, 4)} (bit0 tunable torque)";
                case (0x2111, 1): return $"mode {r[0]}, auto-disengage {r[1]}, torque {r[2]}";
                case (0x2121, 1): return $"wheel mode 0x{r[0]:X2} (bit0 diverted, bit1 hi-res, bit2 inverted)";
                case (0x2201, 0): return $"{r[0]} sensor(s)";
                case (0x2201, 2): return $"DPI {Be(r, 1)}, default {Be(r, 3)}";
                case (0x4521, 0): return $"disable-able key mask 0x{r[0]:X2}";
                case (0x8040, 0): return $"max {Be(r, 0)}, min {Be(r, 4)}, steps {r[2] & 0x0F}, caps 0x{r[3]:X2} (bit2 on/off)";
                case (0x8040, 1): return $"brightness {Be(r, 0)}";
                case (0x8040, 3): return $"on/off byte 0x{r[0]:X2} (bit0 on)";
                default: return "raw " + Hex(r);
            }
        }
        catch (IndexOutOfRangeException) { return "raw (short reply) " + Hex(r); }
    }

    private static void Assumptions(DeviceReport rep)
    {
        var s = rep.Session!;
        bool Has(ushort id) => s.TryGet(id, out _);
        bool Cids(IEnumerable<ushort> need) => need.All(c => rep.Controls.Any(x => x.Cid == c));
        bool Ok(ushort id, int fn) => rep.Readings.Any(r => r.Feature == $"{id:X4}" && r.Fn == fn && r.Error == null);
        void C(bool ok, string t) => rep.Checks.Add((ok, t));
        if (rep.Pid == 0xC354)
        {
            C(rep.Usage == KeypadProtocol.Col01Usage, $"HID++ collection FF43:{KeypadProtocol.Col01Usage:X4} (Col01) is the one that answers");
            C(Has(Hidpp.FeatureReprog), $"Reprog feature {Hidpp.FeatureReprog:X4} present (page keys / divert)");
            C(Has(Hidpp.FeatureBrightness), $"Brightness feature {Hidpp.FeatureBrightness:X4} present (adapter sets brightness by id)");
            C(Ok(Hidpp.FeatureBrightness, Hidpp.BrightnessGet), $"Brightness getter fn{Hidpp.BrightnessGet} answers (adapter comment: 'Get is the standard number, NOT probed')");
            C(Cids(KeypadProtocol.PageKeyCids), "page-key CIDs " + string.Join("/", KeypadProtocol.PageKeyCids.Select(c => c.ToString("X4"))) + " exist in the control list");
        }
        else if (rep.Pid == 0xBC00)
        {
            C(rep.Usage == DialpadProtocol.HidppUsage, $"HID++ collection FF43:{DialpadProtocol.HidppUsage:X4} is the one that answers");
            C(Has(Hidpp.FeatureReprog), $"Reprog feature {Hidpp.FeatureReprog:X4} present (corner buttons)");
            C(Has(Hidpp.FeatureDialpadEncoder), $"Encoder feature {Hidpp.FeatureDialpadEncoder:X4} present (dial/roller)");
            C(Has(Hidpp.FeatureBattery), $"Battery feature {Hidpp.FeatureBattery:X4} present");
            C(Ok(Hidpp.FeatureBattery, Hidpp.BatteryGetStatus), $"Battery getStatus fn{Hidpp.BatteryGetStatus} answers");
            C(Cids(DialpadProtocol.ButtonCids), "corner-button CIDs " + string.Join("/", DialpadProtocol.ButtonCids.Select(c => c.ToString("X4"))) + " exist in the control list");
        }
    }

    private static void Print(DeviceReport rep)
    {
        Console.WriteLine($"# PID {rep.Pid:X4}  {rep.Role}  (HID++ collection {rep.Collection}, protocol {(rep.Protocol == "" ? "?" : rep.Protocol)})");
        if (rep.Session != null)
        {
            var s = rep.Session;
            Console.WriteLine($"features: FeatureSet reports {s.ReportedCount} (+IRoot) = {s.ReportedCount + 1}; read {s.Entries.Count}; printing all {s.Entries.Count}");
            foreach (var w in s.Warnings) Console.WriteLine($"  WARNING: {w}");
            foreach (var e in s.Entries)
            {
                var neverCall = HidppReadOnlyGate.NeverCall.Contains(e.Id) ? "  [listed only, never called]" : "";
                Console.WriteLine($"  [{e.Index:X2}] {e.Id:X4} v{e.Version} flags 0x{e.TypeFlags:X2} {e.FlagText(),-22} {FeatureCatalog.Name(e.Id)}{neverCall}");
            }
        }
        if (rep.Fatal != null) Console.WriteLine($"  probe failed: {rep.Fatal}");
        if (rep.Readings.Count > 0)
        {
            Console.WriteLine("getter reads:");
            foreach (var r in rep.Readings)
                Console.WriteLine($"  {r.Feature} fn{r.Fn}{(r.Params == "" ? "" : "(" + r.Params + ")")} {r.Name}: {(r.Error != null ? "ERROR " + r.Error : r.Text)}");
        }
        if (rep.Session != null && rep.Session.TryGet(0x1D4B, out _))
            Console.WriteLine("  1D4B WirelessDeviceStatus: present; event-only feature (no getter exists), not called");
        if (rep.Controls.Count > 0)
        {
            Console.WriteLine("1B04 controls (CID TID flags | addl | current reporting):");
            foreach (var c in rep.Controls)
            {
                var cur = c.RepFlags is { } f ? Inventory.ReportingText(new CidReporting(f, c.Remap, c.RepFlags2)) : (c.Error ?? "-");
                Console.WriteLine($"  {c.Cid:X4} {c.Tid:X4} {Inventory.CidFlags(c.Flags),-28} {Inventory.AddlFlags(c.Addl),-14} {cur}  {Inventory.CidName(c.Cid)}");
            }
        }
        if (rep.Checks.Count > 0)
        {
            Console.WriteLine("v1 adapter assumptions:");
            foreach (var (ok, t) in rep.Checks) Console.WriteLine($"  {(ok ? "MATCH   " : "MISMATCH")} {t}");
        }
        Console.WriteLine();
    }

    private static void PrintImplications(List<DeviceReport> reports, IReadOnlyList<string> running)
    {
        Console.WriteLine("# PR 11 implications");
        Console.WriteLine(running.Count > 0
            ? "(Logitech software was running during this read, so divert state may be Options+'s live state. For the 'persists after close' question, quit Options+ and run again.)"
            : "(No Logitech processes were running: divert flags below are what the device itself retained.)");
        Console.WriteLine("1. Divert/persist state (1B04 getCidReporting):");
        foreach (var r in reports.Where(r => r.Controls.Count > 0))
        {
            var div = r.Controls.Where(c => c.RepFlags is { } f && (f & 0x01) != 0).ToList();
            var per = div.Where(c => (c.RepFlags!.Value & 0x04) != 0).ToList();
            string L(IEnumerable<Control> cs) => string.Join(" ", cs.Select(c => $"{c.Cid:X4}{(Inventory.CidName(c.Cid) is { Length: > 0 } n ? "(" + n + ")" : "")}"));
            if (div.Count == 0) Console.WriteLine($"   {r.Role}: no control diverted; Stage B must divert for itself (nothing inherited).");
            else Console.WriteLine($"   {r.Role}: diverted [{L(div)}]" + (per.Count > 0 ? $"; diverted+persist [{L(per)}] -> survives process exit, Stage B needs an explicit re-divert/undivert on takeover." : "; temporary divert only (no persist flag). Per E11 it stays on the device until the device reconnects or wakes, so Logi Cool J must set the divert state itself at takeover."));
        }
        Console.WriteLine("2. Wireless / config change:");
        foreach (var r in reports.Where(r => r.Session != null))
        {
            var w = r.Session!.TryGet(0x1D4B, out _) ? "1D4B present (events only, no getter)" : "1D4B absent";
            var c = r.Readings.FirstOrDefault(x => x.Feature == "0020");
            var cc = c == null ? "0020 absent" : c.Error != null ? $"0020 getter error ({c.Error})" : $"0020 fn0 {c.Text}";
            Console.WriteLine($"   {r.Role}: {w}; {cc}. Reconnect/wake can only be observed via 1D4B/0020 notifications or a failed read, not polled state.");
        }
        Console.WriteLine("3. Firmware idle/sleep/backlight timers readable:");
        foreach (var r in reports.Where(r => r.Session != null))
        {
            var t = r.Readings.Where(x => x.Feature is "1982" or "1983" or "1F20" && x.Error == null).ToList();
            var hid = r.Session!.Entries.Where(e => e.Id is 0x1830 or 0x18A1).Select(e => e.Id.ToString("X4")).ToList();
            Console.WriteLine(t.Count > 0
                ? $"   {r.Role}: {string.Join(" | ", t.Select(x => x.Feature + " " + x.Text))}"
                : $"   {r.Role}: no documented timer getter answered" + (hid.Count > 0 ? $"; hidden {string.Join("/", hid)} present but has no public getter (not called)" : "") + ". Sleep timing is not host-readable here; treat as firmware-fixed.");
        }
        Console.WriteLine("5. v1 adapter assumptions:");
        var bad = reports.SelectMany(r => r.Checks.Where(c => !c.Ok).Select(c => $"{r.Role}: {c.Text}")).ToList();
        var good = reports.Sum(r => r.Checks.Count(c => c.Ok));
        Console.WriteLine($"   {good} MATCH, {bad.Count} MISMATCH" + (bad.Count == 0 ? " -> adapters' assumptions hold for the devices that answered." : ""));
        foreach (var b in bad) Console.WriteLine("   MISMATCH " + b);
    }

    private static void WriteJson(string path, List<DeviceReport> reports)
    {
        var obj = reports.Select(r => new
        {
            pid = r.Pid.ToString("X4"), role = r.Role, collection = r.Collection, protocol = r.Protocol, error = r.Fatal,
            reportedFeatureCount = r.Session?.ReportedCount, warnings = r.Session?.Warnings,
            features = r.Session?.Entries.Select(e => new { index = e.Index, id = e.Id.ToString("X4"), name = FeatureCatalog.Name(e.Id), version = e.Version, typeFlags = e.TypeFlags, flags = e.FlagText(), listedOnly = HidppReadOnlyGate.NeverCall.Contains(e.Id) }),
            reads = r.Readings.Select(x => new { feature = x.Feature, fn = x.Fn, parameters = x.Params, name = x.Name, hex = x.Hex, text = x.Text, error = x.Error }),
            controls = r.Controls.Select(c => new { cid = c.Cid.ToString("X4"), tid = c.Tid.ToString("X4"), flags = c.Flags, addl = c.Addl, reportingFlags = c.RepFlags, remap = c.Remap, reportingFlags2 = c.RepFlags2, error = c.Error }),
            adapterChecks = r.Checks.Select(c => new { match = c.Ok, text = c.Text }),
        });
        File.WriteAllText(path, JsonSerializer.Serialize(obj, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"JSON written: {path}");
    }
}
