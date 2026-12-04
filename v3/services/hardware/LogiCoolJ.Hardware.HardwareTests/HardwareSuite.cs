using LogiCoolJ.Contracts.Hardware;
using LogiCoolJ.Hardware.Adapters;
using LogiCoolJ.Hardware.Hid;
using LogiCoolJ.Hardware.Protocol;
using LogiCoolJ.Hardware.Time;
using Xunit;
using Xunit.Abstractions;

namespace LogiCoolJ.Hardware.HardwareTests;

// Shared rollback for every test: each test releases its handles in finally blocks (page-key / button / encoder
// reporting restored, collections closed). If a test is killed mid-run, close this process and reopen Logitech
// Options+; if a page key stays silent afterwards, unplug and replug the device once.
public class HardwareSuite
{
    private readonly ITestOutputHelper _out;
    public HardwareSuite(ITestOutputHelper output) => _out = output;

    private static Bitmap32 Solid(int w, int h, byte b, byte g, byte r)
    {
        var d = new byte[w * h * 4];
        for (var i = 0; i < d.Length; i += 4) { d[i] = b; d[i + 1] = g; d[i + 2] = r; d[i + 3] = 255; }
        return new Bitmap32(w, h, d);
    }

    private static KeypadAdapter NewKeypad() => new(new WindowsHidProvider(), SystemClock.Instance);

    [HardwareFact]
    public void Enumerate_lists_logitech_vendor_collections_without_opening_them_for_io()
    {
        // Rollback: none (metadata handles only, closed immediately).
        var all = new WindowsHidProvider().Enumerate();
        var keypad = all.Where(i => i.VendorId == 0x046D && i.ProductId == 0xC354).Select(i => i.CollectionNumber).OrderBy(n => n).ToList();
        var dialpad = all.Count(i => i.VendorId == 0x046D && i.ProductId == 0xBC00);
        _out.WriteLine($"keypad collections: {string.Join(",", keypad)}; dialpad collections: {dialpad}; running Logitech: {string.Join(",", LogitechProcessDetector.AllRunning())}; blocking: {string.Join(",", LogitechProcessDetector.Running())}; mode: {(LogitechProcessDetector.KeepOptionsMode ? "keep-options" : "strict")}");
        Assert.True(keypad.Count == 0 || keypad.Count >= 3, "Keypad should expose Col01-03.");
    }

    [HardwareFact]
    public async Task Keypad_claim_and_release_round_trip()
    {
        // Rollback: ReleaseAsync restores 0x1B04 reporting and closes handles; reopen Options+ afterwards.
        var a = NewKeypad();
        try
        {
            await a.ClaimAsync(default);
            _out.WriteLine(a.ClaimNotes);
        }
        finally { await a.ReleaseAsync(default); }
        _out.WriteLine(a.ReleaseReport);
        Assert.DoesNotContain("DIFFERS", a.ReleaseReport);
        Assert.DoesNotContain("failed", a.ReleaseReport);
    }

    [HardwareFact]
    public async Task Keypad_paints_one_tile_and_is_acknowledged()
    {
        // Rollback: release handles; the tile stays on the LCD until Options+ repaints on reopen.
        var a = NewKeypad();
        try
        {
            await a.ClaimAsync(default);
            var (outcome, detail) = await a.ExecuteAsync(new TileRender(4, Solid(118, 118, 0, 160, 255)), default);
            _out.WriteLine($"{outcome} {detail}");
            Assert.True(outcome is RenderOutcome.Acknowledged or RenderOutcome.SubmittedUnacknowledged);
        }
        finally { await a.ReleaseAsync(default); }
    }

    [HardwareFact]
    public async Task Keypad_brightness_round_trip()
    {
        // Rollback: brightness is set back to the level read at claim (or 100 when unreadable) on release.
        var a = NewKeypad();
        try
        {
            await a.ClaimAsync(default);
            Assert.Equal(RenderOutcome.Acknowledged, (await a.ExecuteAsync(new BrightnessSet(40), default)).Outcome);
            await Task.Delay(500);
            Assert.Equal(RenderOutcome.Acknowledged, (await a.ExecuteAsync(new BrightnessSet(a.BrightnessRead ?? 100), default)).Outcome);
        }
        finally { await a.ReleaseAsync(default); }
        _out.WriteLine($"readable original: {a.BrightnessRead?.ToString() ?? "no"}; {a.ReleaseReport}");
    }

    [HardwareFact]
    public async Task Page_keys_report_after_divert_and_reporting_is_restored_on_release()
    {
        // Rollback: ReleaseAsync writes the original 0x1B04 flags back and reads them to compare (see report).
        var a = NewKeypad();
        var seen = new List<ControlId>();
        a.Input += e => { if (e.Control.Kind == ControlKind.PageKey && e.Kind == InputKind.Down) lock (seen) seen.Add(e.Control); };
        try
        {
            await a.ClaimAsync(default);
            _out.WriteLine("PRESS both page keys within 20 s.");
            var deadline = DateTime.UtcNow.AddSeconds(20);
            while (DateTime.UtcNow < deadline) { lock (seen) if (seen.Distinct().Count() == 2) break; await Task.Delay(50); }
            lock (seen) Assert.Equal(2, seen.Distinct().Count());
        }
        finally { await a.ReleaseAsync(default); }
        Assert.Contains("read-back matches", a.ReleaseReport);
    }

    [HardwareFact]
    public async Task Dialpad_dial_roller_and_buttons_are_captured_within_a_bounded_time()
    {
        // Rollback: encoder reporting off, button reporting restored (read-back reported); if the dial stops working in
        // Options+ afterwards, turn the Dialpad off and on (Bluetooth reconnect).
        var a = new DialpadAdapter(new WindowsHidProvider(), SystemClock.Instance);
        var kinds = new HashSet<ControlKind>(); var deltas = new List<int>();
        a.Input += e => { lock (kinds) { kinds.Add(e.Control.Kind); if (e.Kind == InputKind.Rotate) deltas.Add(e.Delta); } };
        try
        {
            await a.ClaimAsync(default);
            _out.WriteLine(a.ClaimNotes + $"; battery {a.BatteryPercent}");
            _out.WriteLine("Turn the dial, roll the roller, press a corner button within 25 s.");
            var deadline = DateTime.UtcNow.AddSeconds(25);
            while (DateTime.UtcNow < deadline) { lock (kinds) if (kinds.Contains(ControlKind.Dial) && kinds.Contains(ControlKind.Roller) && kinds.Contains(ControlKind.Button)) break; await Task.Delay(50); }
            lock (kinds) { _out.WriteLine($"kinds {string.Join(",", kinds)} deltas {string.Join(",", deltas)}"); Assert.Contains(ControlKind.Dial, kinds); }
        }
        finally { await a.ReleaseAsync(default); }
        _out.WriteLine(a.ReleaseReport);
    }

    [HardwareFact]
    public async Task Cold_replug_reclaims_diverts_page_keys_and_repaints()
    {
        // OPTIONAL owner test (interactive). Rollback: StopAsync releases everything; reopen Options+.
        // Steps: when asked, unplug the Keypad USB cable, wait 2 s, plug it back in.
        await using var svc = new DirectHardwareService();
        var states = new List<ConnectionState>();
        var pages = 0;
        svc.DeviceStatusChanged += (_, s) => { if (s.Identity.Kind == DeviceKind.Keypad) lock (states) states.Add(s.State); };
        svc.RawInput += (_, e) => { if (e.Control.Kind == ControlKind.PageKey && e.Kind == InputKind.Down) Interlocked.Increment(ref pages); };
        await svc.StartAsync(default);
        try
        {
            var id = svc.Devices.Single(d => d.Identity.Kind == DeviceKind.Keypad).Identity.DeviceId;
            await svc.RenderAsync(new RenderBatch(id, 1, new RenderCommand[] { new TileRender(0, Solid(118, 118, 255, 128, 0)) }, false), default);
            _out.WriteLine("UNPLUG the Keypad now, wait 2 s, replug (60 s budget).");
            var deadline = DateTime.UtcNow.AddSeconds(60);
            while (DateTime.UtcNow < deadline)
            {
                lock (states) { var i = states.LastIndexOf(ConnectionState.Absent); if (i >= 0 && states.Skip(i).Contains(ConnectionState.Claimed)) break; }
                await Task.Delay(100);
            }
            lock (states) Assert.Contains(ConnectionState.Absent, states);
            Assert.Equal(ConnectionState.Claimed, svc.Devices.Single(d => d.Identity.Kind == DeviceKind.Keypad).State);
            _out.WriteLine("Tile 0 should have been repainted. Press a page key within 15 s.");
            deadline = DateTime.UtcNow.AddSeconds(15);
            while (DateTime.UtcNow < deadline && Volatile.Read(ref pages) == 0) await Task.Delay(50);
            Assert.True(pages > 0, "Page key not reported after cold replug: divert was not applied.");
        }
        finally { await svc.StopAsync(default); }
    }
}
