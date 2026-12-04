using LogiCoolJ.Hardware.Hid;
using LogiCoolJ.Hardware.Protocol;

/// <summary>
/// Listen-only Stage A feasibility test (LIFT_GESTURE_ASSESSMENT.md): opens the device's HID++ collection shared, resolves the
/// REPROG_CONTROLS_V4 index (GET requests only), then reads the diverted-button (event 0) and raw-XY (event 1) notifications that
/// the device already sends because Options+ diverted the control. Never writes settings, never injects, never acts: it only
/// prints the gesture it would have recognized.
/// </summary>
internal static class Listen
{
    public static async Task<int> RunAsync(ushort pid, ushort cid, int seconds, int threshold)
    {
        var provider = new WindowsHidProvider();
        var info = provider.Enumerate().FirstOrDefault(i => i.VendorId == 0x046D && i.ProductId == pid && i.UsagePage == 0xFF43 && i.OutputReportLength == 20);
        if (info == null) { Console.WriteLine($"PID {pid:X4} HID++ collection not found."); return 1; }
        await using var col = provider.Open(info, HidAccess.ReadWriteShared);
        var client = new HidppClient((r, t) => col.WriteAsync(r, t).AsTask(), info.OutputReportLength);
        byte reprog = 0xFF;
        bool held = false; int dx = 0, dy = 0, rawEvents = 0; long downAt = 0;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        var reader = Task.Run(async () =>
        {
            var buf = new byte[64];
            while (!stop.IsCancellationRequested)
            {
                int n; try { n = await col.ReadAsync(buf, stop.Token); } catch { return; }
                if (n < 8 || client.TryHandleReport(buf.AsSpan(0, n))) continue;
                if (buf[0] != 0x11 || buf[2] != reprog) continue;
                var ev = buf[3] >> 4;
                if (ev == 0)
                {
                    var cids = Hidpp.ParseHeldCids(buf.AsSpan(0, n));
                    var now = cids.Contains(cid);
                    if (now && !held) { held = true; dx = dy = rawEvents = 0; downAt = clock.ElapsedMilliseconds; Console.WriteLine($"{downAt,6} ms  0x{cid:X4} DOWN"); }
                    else if (!now && held)
                    {
                        held = false;
                        var ax = Math.Abs(dx); var ay = Math.Abs(dy);
                        var dir = Math.Max(ax, ay) < threshold ? "click" : ax >= ay ? (dx > 0 ? "right" : "left") : (dy > 0 ? "down" : "up");
                        Console.WriteLine($"{clock.ElapsedMilliseconds,6} ms  0x{cid:X4} UP after {clock.ElapsedMilliseconds - downAt} ms, dx {dx} dy {dy} ({rawEvents} raw-XY reports) => would be: {dir}");
                    }
                }
                else if (ev == 1 && held)
                {
                    dx += (short)((buf[4] << 8) | buf[5]);
                    dy += (short)((buf[6] << 8) | buf[7]);
                    rawEvents++;
                }
            }
        });
        try
        {
            var table = await HidppFeatureTable.LoadAsync(client, TimeSpan.FromSeconds(2), CancellationToken.None);
            if (!table.TryGetIndex(Hidpp.FeatureReprog, out var idx)) { Console.WriteLine("No 0x1B04."); return 1; }
            reprog = idx;
            Console.WriteLine($"Listening {seconds} s for control 0x{cid:X4} (read-only). Hold Back, move, release.");
            await reader;
        }
        finally { stop.Cancel(); }
        Console.WriteLine("done.");
        return 0;
    }
}
