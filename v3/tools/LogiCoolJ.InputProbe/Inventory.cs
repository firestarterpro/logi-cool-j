using LogiCoolJ.Hardware.Hid;
using LogiCoolJ.Hardware.Protocol;

/// <summary>Read-only HID++ 2.0 inventory. Only GET functions are sent (FeatureSet, device name, REPROG getCount/getCidInfo/getCidReporting).</summary>
internal static class Inventory
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);

    public static async Task<int> RunAsync(string[] args)
    {
        var provider = new WindowsHidProvider();
        var all = provider.Enumerate().Where(i => i.VendorId == 0x046D).ToList();
        HashSet<ushort>? only = null;
        var pidArg = Array.IndexOf(args, "--pid");
        if (pidArg >= 0 && pidArg + 1 < args.Length)
            only = args[pidArg + 1].Split(',').Select(p => Convert.ToUInt16(p, 16)).ToHashSet();

        Console.WriteLine("# Logitech HID collections (vendor 046D)");
        foreach (var g in all.GroupBy(i => i.ProductId).OrderBy(g => g.Key))
        {
            Console.WriteLine($"PID {g.Key:X4}");
            foreach (var c in g.OrderBy(c => c.UsagePage).ThenBy(c => c.Usage))
                Console.WriteLine($"  usage {c.UsagePage:X4}:{c.Usage:X4}  in {c.InputReportLength,4}  out {c.OutputReportLength,4}  {Describe(c.UsagePage, c.Usage)}");
        }

        foreach (var g in all.GroupBy(i => i.ProductId).OrderBy(g => g.Key))
        {
            if (only != null && !only.Contains(g.Key)) continue;
            if (g.Key is 0xC354 or 0xBC00) continue; // Creative Console has its own adapters; not touched here
            var hidpp = g.FirstOrDefault(i => i.UsagePage == 0xFF43 && i.OutputReportLength == 20)
                        ?? g.FirstOrDefault(i => i.UsagePage == 0xFF00 && i.OutputReportLength == 20);
            if (hidpp == null) continue;
            Console.WriteLine();
            Console.WriteLine($"# PID {g.Key:X4} HID++ (usage {hidpp.UsagePage:X4}:{hidpp.Usage:X4})");
            try { await ProbeAsync(provider, hidpp); }
            catch (Exception ex) { Console.WriteLine($"  probe failed: {ex.GetType().Name}: {ex.Message}"); }
        }
        return 0;
    }

    /// <summary>
    /// Explicit owner-run test: clears the divert bit on one control (HID++ setCidReporting, not persistent) so the firmware reports
    /// it natively again, then re-reads it after 0, 5 and 15 s to see whether other software (Options+) diverts it back.
    /// Undo: Options+ re-applies its own setting on reconnect/restart, or toggle the button's assignment in Options+.
    /// </summary>
    public static async Task<int> UndivertAsync(ushort pid, ushort cid, bool divert = false)
    {
        var provider = new WindowsHidProvider();
        var info = provider.Enumerate().FirstOrDefault(i => i.VendorId == 0x046D && i.ProductId == pid && i.UsagePage == 0xFF43 && i.OutputReportLength == 20);
        if (info == null) { Console.WriteLine($"PID {pid:X4} HID++ collection not found."); return 1; }
        await using var col = provider.Open(info, HidAccess.ReadWriteShared);
        var client = new HidppClient((r, t) => col.WriteAsync(r, t).AsTask(), info.OutputReportLength);
        using var stop = new CancellationTokenSource();
        var reader = Task.Run(async () =>
        {
            var buf = new byte[64];
            while (!stop.IsCancellationRequested)
            {
                int n; try { n = await col.ReadAsync(buf, stop.Token); } catch { return; }
                if (n > 0) client.TryHandleReport(buf.AsSpan(0, n));
            }
        });
        try
        {
            var table = await HidppFeatureTable.LoadAsync(client, Timeout, CancellationToken.None);
            if (!table.TryGetIndex(Hidpp.FeatureReprog, out var reprog)) { Console.WriteLine("No 0x1B04."); return 1; }
            async Task<CidReporting> Read() => Hidpp.ParseCidReporting(await client.RequestAsync(reprog, Hidpp.ReprogGetCidReporting, Hidpp.GetCidParams(cid), Timeout, CancellationToken.None, echoBytes: 2));
            var before = await Read();
            Console.WriteLine($"before: {ReportingText(before)}");
            // divert off + dvalid; rawXY off + rvalid (0x20); remap 0 = no change; persist untouched.
            var flags = (byte)(Hidpp.DivertValidBit | 0x20 | (divert ? Hidpp.DivertBit : 0));
            await client.RequestAsync(reprog, Hidpp.ReprogSetCidReporting, Hidpp.SetCidReporting(cid, new CidReporting(flags, 0, 0)), Timeout, CancellationToken.None);
            foreach (var wait in new[] { 0, 5, 15 })
            {
                await Task.Delay(TimeSpan.FromSeconds(wait == 0 ? 0 : wait == 5 ? 5 : 10));
                Console.WriteLine($"after {wait,2} s: {ReportingText(await Read())}");
            }
        }
        finally { stop.Cancel(); await Task.WhenAny(reader, Task.Delay(500)); }
        return 0;
    }

    private static async Task ProbeAsync(IHidProvider provider, HidCollectionInfo info)
    {
        await using var col = provider.Open(info, HidAccess.ReadWriteShared);
        var client = new HidppClient((r, t) => col.WriteAsync(r, t).AsTask(), info.OutputReportLength);
        using var stop = new CancellationTokenSource();
        var notifications = new List<string>();
        var reader = Task.Run(async () =>
        {
            var buf = new byte[Math.Max(64, info.InputReportLength)];
            while (!stop.IsCancellationRequested)
            {
                int n;
                try { n = await col.ReadAsync(buf, stop.Token); } catch { return; }
                if (n <= 0) continue;
                if (!client.TryHandleReport(buf.AsSpan(0, n)) && notifications.Count < 8)
                    lock (notifications) notifications.Add(Convert.ToHexString(buf, 0, Math.Min(n, 12)));
            }
        });

        try
        {
            var table = await HidppFeatureTable.LoadAsync(client, Timeout, CancellationToken.None);
            Console.WriteLine($"  features ({table.Features.Count}):");
            foreach (var (id, idx) in table.Features.OrderBy(kv => kv.Value))
                Console.WriteLine($"    [{idx:X2}] {id:X4} {FeatureName(id)}");

            if (table.TryGetIndex(0x0005, out var nameIdx))
            {
                try
                {
                    var len = (await client.RequestAsync(nameIdx, 0, null, Timeout, CancellationToken.None))[0];
                    var name = new List<byte>();
                    while (name.Count < len)
                    {
                        var chunk = await client.RequestAsync(nameIdx, 1, new[] { (byte)name.Count }, Timeout, CancellationToken.None);
                        name.AddRange(chunk.Take(Math.Min(16, len - name.Count)));
                    }
                    Console.WriteLine($"  name: {System.Text.Encoding.ASCII.GetString(name.ToArray())}");
                }
                catch (Exception ex) { Console.WriteLine($"  name: unreadable ({ex.Message})"); }
            }

            if (table.TryGetIndex(Hidpp.FeatureReprog, out var reprog))
            {
                var count = (await client.RequestAsync(reprog, 0, null, Timeout, CancellationToken.None))[0];
                Console.WriteLine($"  REPROG_CONTROLS_V4 controls ({count}):");
                Console.WriteLine("    CID   TID   flags                         addl              current reporting");
                for (var i = 0; i < count; i++)
                {
                    var r = await client.RequestAsync(reprog, 1, new[] { (byte)i }, Timeout, CancellationToken.None);
                    var cid = (ushort)((r[0] << 8) | r[1]);
                    var tid = (ushort)((r[2] << 8) | r[3]);
                    var flags = r[4];
                    var addl = r.Length > 8 ? r[8] : (byte)0;
                    var current = "-";
                    if ((flags & 0x20) != 0)
                    {
                        try
                        {
                            var rep = await client.RequestAsync(reprog, Hidpp.ReprogGetCidReporting, Hidpp.GetCidParams(cid), Timeout, CancellationToken.None, echoBytes: 2);
                            var cr = Hidpp.ParseCidReporting(rep);
                            current = ReportingText(cr);
                        }
                        catch (Exception ex) { current = "unreadable: " + ex.Message; }
                    }
                    Console.WriteLine($"    {cid:X4}  {tid:X4}  {CidFlags(flags),-29} {AddlFlags(addl),-17} {current}   {CidName(cid)}");
                }
            }
            else Console.WriteLine("  no REPROG_CONTROLS_V4 (0x1B04)");
        }
        finally
        {
            stop.Cancel();
            await Task.WhenAny(reader, Task.Delay(500));
        }
        if (notifications.Count > 0)
            Console.WriteLine($"  unsolicited reports seen during probe: {notifications.Count} (first: {notifications[0]})");
    }

    internal static string ReportingText(CidReporting c)
    {
        var parts = new List<string>();
        if ((c.Flags & 0x01) != 0) parts.Add("DIVERTED");
        if ((c.Flags & 0x04) != 0) parts.Add("persist");
        if ((c.Flags & 0x10) != 0) parts.Add("rawXY");
        if ((c.Flags & 0x40) != 0) parts.Add("forceRawXY");
        if (c.Remap != 0) parts.Add($"remap->{c.Remap:X4}");
        if ((c.Flags2 & 0x01) != 0) parts.Add("analytics");
        if ((c.Flags2 & 0x04) != 0) parts.Add("rawWheel");
        return parts.Count == 0 ? "native" : string.Join(",", parts);
    }

    internal static string CidFlags(byte f)
    {
        var p = new List<string>();
        if ((f & 0x01) != 0) p.Add("mse");
        if ((f & 0x02) != 0) p.Add("fn");
        if ((f & 0x04) != 0) p.Add("nonstd");
        if ((f & 0x08) != 0) p.Add("fnToggle");
        if ((f & 0x10) != 0) p.Add("reprog");
        if ((f & 0x20) != 0) p.Add("divert");
        if ((f & 0x40) != 0) p.Add("pdivert");
        if ((f & 0x80) != 0) p.Add("virtual");
        return string.Join(",", p);
    }

    internal static string AddlFlags(byte f)
    {
        var p = new List<string>();
        if ((f & 0x01) != 0) p.Add("rawXY");
        if ((f & 0x02) != 0) p.Add("forceRawXY");
        if ((f & 0x04) != 0) p.Add("analytics");
        if ((f & 0x08) != 0) p.Add("rawWheel");
        return p.Count == 0 ? "-" : string.Join(",", p);
    }

    private static string Describe(ushort page, ushort usage) => (page, usage) switch
    {
        (0x0001, 0x0006) => "keyboard",
        (0x0001, 0x0002) => "mouse",
        (0x0001, 0x0080) => "system control",
        (0x000C, 0x0001) => "consumer control",
        (0xFF43, _) or (0xFF00, _) => "Logitech vendor (HID++)",
        _ => "",
    };

    // Names from the public HID++ 2.0 feature list (Logitech's published spec ids, also used by Solaar/OpenLogi).
    private static string FeatureName(ushort id) => id switch
    {
        0x0000 => "IRoot", 0x0001 => "FeatureSet", 0x0003 => "DeviceInfo", 0x0005 => "DeviceName",
        0x0007 => "DeviceFriendlyName", 0x0020 => "ConfigChange", 0x0021 => "UniqueRandomId", 0x00C2 => "DFUcontrol",
        0x00D0 => "DFU", 0x1000 => "Battery", 0x1004 => "UnifiedBattery", 0x1814 => "ChangeHost", 0x1815 => "HostsInfo",
        0x1981 => "Backlight", 0x1982 => "Backlight2", 0x1983 => "Backlight3", 0x1B04 => "ReprogControlsV4",
        0x1C00 => "PersistentRemappableAction", 0x1D4B => "WirelessStatus", 0x1DF3 => "?",
        0x2110 => "SmartShift", 0x2111 => "SmartShiftEnhanced", 0x2121 => "HiResWheel", 0x2150 => "Thumbwheel",
        0x2201 => "AdjustableDPI", 0x2202 => "ExtendedAdjustableDPI", 0x2250 => "AnalysisMode",
        0x40A0 => "FnInversion", 0x40A2 => "FnInversionDefault", 0x40A3 => "FnInversionHotKey",
        0x4220 => "LockKeyState", 0x4521 => "DisableKeys", 0x4522 => "DisableKeysByUsage", 0x4531 => "MultiPlatform",
        0x4540 => "KeyboardInternationalLayouts", 0x8100 => "OnboardProfiles", 0x8110 => "MouseButtonSpy",
        0x18A1 => "LEDcontrol", 0x1802 => "DeviceReset", 0x1803 => "?", 0x1805 => "OOBstate", 0x1806 => "ConfigurableDeviceProperties",
        0x1830 => "PowerModes", 0x1891 => "?", 0x18B1 => "?", 0x1E00 => "EnableHiddenFeatures", 0x1E02 => "?", 0x1EB0 => "?",
        0x9300 => "?", 0x1602 => "PasswordAuth", 0x1F20 => "ADCmeasurement",
        _ => "",
    };

    // A few well-known CIDs from public HID++ references (Solaar special_keys table). Informational only.
    internal static string CidName(ushort cid) => cid switch
    {
        0x0050 => "Left button", 0x0051 => "Right button", 0x0052 => "Middle button", 0x0053 => "Back", 0x0056 => "Forward",
        0x00C3 => "Gesture button", 0x00C4 => "Smart shift", 0x00D7 => "Virtual gesture button",
        
        _ => "",
    };
}
