using LogiCoolJ.Contracts.Hardware;
using LogiCoolJ.Hardware.Time;
using Xunit;

namespace LogiCoolJ.Hardware.Tests;

public class DirectHardwareServiceTests
{
    private static (DirectHardwareService Service, FakeKeypad Keypad, FakeDialpad Dialpad, FakeHidProvider Provider) Make(IReadOnlyList<string>? logitech = null, bool allowTakeOver = true)
    {
        var provider = new FakeHidProvider();
        var keypad = new FakeKeypad(); var dialpad = new FakeDialpad();
        provider.Add(keypad, FakeKeypad.Infos());
        provider.Add(dialpad, FakeDialpad.Infos());
        var service = new DirectHardwareService(provider, SystemClock.Instance, jpeg: new StubJpeg(),
            discoveryInterval: TimeSpan.FromMilliseconds(25), processProbe: () => logitech ?? Array.Empty<string>(), allowClaimWhileLogitech: allowTakeOver);
        return (service, keypad, dialpad, provider);
    }

    [Fact]
    public async Task Start_claims_both_devices_reports_logitech_software_and_stop_releases_everything()
    {
        var (svc, keypad, dialpad, provider) = Make(new[] { "logioptionsplus" });
        var statuses = new List<DeviceStatus>();
        svc.DeviceStatusChanged += (_, s) => statuses.Add(s);
        await svc.StartAsync(default);

        Assert.Equal(2, svc.Devices.Count);
        Assert.All(svc.Devices, d => Assert.Equal(ConnectionState.Claimed, d.State));
        Assert.All(svc.Devices, d => Assert.Contains("logioptionsplus", d.Detail));
        Assert.Equal(87, svc.Devices.Single(d => d.Identity.Kind == DeviceKind.Dialpad).BatteryPercent);
        Assert.Equal(0x03, keypad.Cids[0x01A1].Flags);

        await svc.StopAsync(default);
        Assert.Equal(0x02, keypad.Cids[0x01A1].Flags);
        Assert.Equal(0, dialpad.EncoderReporting[1]);
        Assert.All(provider.Opened, c => Assert.True(c.Disposed));
        Assert.All(svc.Devices, d => Assert.Equal(ConnectionState.Released, d.State));
        Assert.Contains(statuses, s => s.State == ConnectionState.Released && s.Detail!.Contains("released"));
        await svc.StopAsync(default);                                   // idempotent
        await svc.DisposeAsync();
    }

    [Fact]
    public async Task Absent_devices_are_not_listed_and_appear_when_plugged_in()
    {
        var (svc, keypad, dialpad, _) = Make();
        keypad.Attached = false;
        await svc.StartAsync(default);
        Assert.Equal(DeviceKind.Dialpad, Assert.Single(svc.Devices).Identity.Kind);
        keypad.Attached = true;
        await Wait.Until(() => svc.Devices.Count == 2);
        await svc.DisposeAsync();
    }

    [Fact]
    public async Task Raw_input_and_tap_gestures_flow_from_the_wire()
    {
        var (svc, keypad, dialpad, _) = Make();
        var raw = new System.Collections.Concurrent.ConcurrentQueue<RawInputEvent>(); var gestures = new System.Collections.Concurrent.ConcurrentQueue<GestureEvent>();
        svc.RawInput += (_, e) => raw.Enqueue(e);
        svc.Gesture += (_, e) => gestures.Enqueue(e);
        await svc.StartAsync(default);

        keypad.HoldKeys(3); await Task.Delay(30); keypad.HoldKeys();
        dialpad.Encoder(1, 2); dialpad.Encoder(1, 2);
        await Wait.Until(() => gestures.Any(g => g.Kind == GestureKind.Tap) && gestures.Any(g => g.Kind == GestureKind.Rotate));
        var tap = gestures.First(g => g.Kind == GestureKind.Tap);
        Assert.Equal(DirectHardwareService.KeypadId, tap.DeviceId);
        Assert.Equal(new[] { new ControlId(ControlKind.LcdKey, 3) }, tap.Controls);
        Assert.Equal(4, gestures.First(g => g.Kind == GestureKind.Rotate).Magnitude);
        Assert.Equal(4, raw.Count);
        await svc.DisposeAsync();
    }

    [Fact]
    public async Task Render_goes_through_the_queue_and_reports_ack_state()
    {
        var (svc, keypad, _, _) = Make();
        await svc.StartAsync(default);
        var r = await svc.RenderAsync(new RenderBatch(DirectHardwareService.KeypadId, 1,
            new RenderCommand[] { new TileRender(0, Pixels.Tile(1, 2, 3)), new BrightnessSet(50) }, true), default);
        Assert.Equal(RenderOutcome.Acknowledged, r.Outcome);
        Assert.Equal(2, r.CommandsAcknowledged);
        Assert.Equal(50, keypad.Brightness);

        var dial = await svc.RenderAsync(new RenderBatch(DirectHardwareService.DialpadId, 1, Array.Empty<RenderCommand>(), false), default);
        Assert.Equal(RenderOutcome.Failed, dial.Outcome);
        var unknown = await svc.RenderAsync(new RenderBatch("zzz", 1, Array.Empty<RenderCommand>(), false), default);
        Assert.Equal(RenderOutcome.Failed, unknown.Outcome);
        await svc.DisposeAsync();
    }

    [Fact]
    public async Task Unplug_clears_gesture_state_then_replug_reclaims_and_repaints_the_last_good_frame()
    {
        var (svc, keypad, _, provider) = Make();
        var gestures = new System.Collections.Concurrent.ConcurrentQueue<GestureEvent>();
        var statuses = new System.Collections.Concurrent.ConcurrentQueue<DeviceStatus>();
        svc.Gesture += (_, e) => gestures.Enqueue(e);
        svc.DeviceStatusChanged += (_, s) => statuses.Enqueue(s);
        await svc.StartAsync(default);
        await svc.RenderAsync(new RenderBatch(DirectHardwareService.KeypadId, 1, new RenderCommand[] { new TileRender(2, Pixels.Tile(7, 7, 7)) }, false), default);

        keypad.HoldKeys(1);
        await Task.Delay(20);
        keypad.Unplug();
        await Wait.Until(() => svc.Devices.All(d => d.Identity.Kind != DeviceKind.Keypad));
        Assert.Contains(statuses, s => s.Identity.Kind == DeviceKind.Keypad && s.State == ConnectionState.Absent && s.Detail!.StartsWith("Lost"));
        Assert.DoesNotContain(gestures, g => g.Kind == GestureKind.Tap);            // the half-pressed key never completes

        var r = await svc.RenderAsync(new RenderBatch(DirectHardwareService.KeypadId, 2, new RenderCommand[] { new TileRender(0, Pixels.Tile(1, 1, 1)) }, false), default);
        Assert.Equal(RenderOutcome.DeviceUnavailable, r.Outcome);

        var fresh = new FakeKeypad();                                               // replugged unit
        provider.Add(fresh, FakeKeypad.Infos("k2"));
        await Wait.Until(() => svc.Devices.Any(d => d.Identity.Kind == DeviceKind.Keypad && d.State == ConnectionState.Claimed));
        await Wait.Until(() => fresh.Commits >= 1);                                 // last good frame repainted
        var (x, y, _, _, _) = Protocol.LcdPacketBuilder.Parse(fresh.LcdPackets.Take(2).ToList());
        Assert.Equal((339, 6), (x, y));                                             // tile 2
        Assert.Equal(0x03, fresh.Cids[0x01A1].Flags);

        fresh.HoldKeys(5); await Task.Delay(10); fresh.HoldKeys();                  // per-connection state: new press works cleanly
        await Wait.Until(() => gestures.Any(g => g.Kind == GestureKind.Tap && g.Controls[0].Index == 5));
        await svc.DisposeAsync();
    }

    [Fact]
    public async Task A_claim_failure_marks_the_device_faulted_with_detail_and_keeps_other_devices_working()
    {
        var (svc, keypad, _, provider) = Make();
        keypad.Locked = true;
        await svc.StartAsync(default);
        var kp = svc.Devices.Single(d => d.Identity.Kind == DeviceKind.Keypad);
        Assert.Equal(ConnectionState.Faulted, kp.State);
        Assert.Contains("exclusively", kp.Detail);
        Assert.Equal(ConnectionState.Claimed, svc.Devices.Single(d => d.Identity.Kind == DeviceKind.Dialpad).State);
        Assert.All(provider.Opened.Where(c => c.Info.ProductId == 0xC354), c => Assert.True(c.Disposed));
        await svc.DisposeAsync();
    }

    [Fact]
    public void Capabilities_are_available_for_known_ids_only()
    {
        var (svc, _, _, _) = Make();
        Assert.Equal(480, svc.GetCapabilities(DirectHardwareService.KeypadId)!.CanvasPixelWidth);
        Assert.True(svc.GetCapabilities(DirectHardwareService.DialpadId)!.ReportsBattery);
        Assert.Null(svc.GetCapabilities("other"));
    }

    [Fact]
    public async Task Repaint_with_nothing_painted_is_null()
    {
        var (svc, _, _, _) = Make();
        await svc.StartAsync(default);
        Assert.Null(await svc.RepaintAsync(DirectHardwareService.KeypadId, default));
        Assert.Null(await svc.RepaintAsync("zzz", default));
        await svc.DisposeAsync();
    }
}
