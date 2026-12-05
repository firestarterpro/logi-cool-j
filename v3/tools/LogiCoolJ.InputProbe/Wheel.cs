using LogiCoolJ.Hardware.Hid;
using LogiCoolJ.Hardware.Protocol;

/// <summary>
/// `wheel <pid> [native|hidpp]`: reads, and optionally sets, LOWRES_WHEEL (0x2130) reporting. Options+ diverts the wheel to HID++
/// (smooth scrolling) and re-injects it; with Options+ closed a diverted wheel scrolls nothing. "native" sends it back to Windows.
/// Documented setter (Solaar LowresMode: read fn0, write fn1, bit0 = HID++). Not persistent: a power cycle or Options+ resets it.
/// </summary>
internal static class Wheel
{
    public static async Task<int> RunAsync(ushort pid, string? mode)
    {
        var provider = new WindowsHidProvider();
        var info = provider.Enumerate().FirstOrDefault(i => i.VendorId == 0x046D && i.ProductId == pid && i.UsagePage == 0xFF43 && i.OutputReportLength == 20);
        if (info == null) { Console.WriteLine($"Device {pid:X4} not connected (wake it and retry)."); return 1; }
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
            var t = TimeSpan.FromSeconds(2);
            var table = await HidppFeatureTable.LoadAsync(client, t, CancellationToken.None);
            if (!table.TryGetIndex(Hidpp.FeatureLowResWheel, out var idx)) { Console.WriteLine("No LOWRES_WHEEL (0x2130) on this device."); return 1; }
            var before = (await client.RequestAsync(idx, 0, null, t, CancellationToken.None))[0];
            Console.WriteLine($"wheel now: {Describe(before)}");
            if (mode is null) return 0;
            var want = mode == "hidpp" ? (byte)1 : (byte)0;
            await client.RequestAsync(idx, 1, new[] { want }, t, CancellationToken.None);
            var after = (await client.RequestAsync(idx, 0, null, t, CancellationToken.None))[0];
            Console.WriteLine($"wheel set:  {Describe(after)}  ({((after & 1) == want ? "confirmed by readback" : "READBACK MISMATCH")})");
            return (after & 1) == want ? 0 : 1;
        }
        finally { stop.Cancel(); await Task.WhenAny(reader, Task.Delay(500)); }
    }

    private static string Describe(byte b) => (b & 1) != 0 ? "diverted to HID++ (only software sees it)" : "native (Windows scrolls)";
}
