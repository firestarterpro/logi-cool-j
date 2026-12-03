using LogiCoolJ.Contracts.Hardware;
using LogiCoolJ.Hardware.Simulator;
using LogiCoolJ.Hardware.Time;
using Xunit;

namespace LogiCoolJ.Hardware.Tests;

public class SimulatorTests
{
    private const string Pad = SimulatedHardwareService.KeypadId, Dpad = SimulatedHardwareService.DialpadId;
    private static TimeSpan Ms(int ms) => TimeSpan.FromMilliseconds(ms);

    private static async Task<SimulatedHardwareService> Started(SimulatorOptions? options = null, ManualClock? clock = null)
    {
        var sim = new SimulatedHardwareService(clock, options: options);
        await sim.StartAsync(default);
        return sim;
    }

    private static async Task Pump(SimulatedHardwareService sim, params Task[] tasks)
    {
        for (var i = 0; i < 400 && !tasks.All(t => t.IsCompleted); i++) { sim.AdvanceTime(Ms(10)); await Task.Delay(2); }
        await Task.WhenAll(tasks);
    }

    [Fact]
    public async Task Capabilities_match_the_probed_hardware()
    {
        var sim = await Started();
        var k = sim.GetCapabilities(Pad)!;
        Assert.Equal((3, 3, 118, 118, 480, 480), (k.GridColumns, k.GridRows, k.TilePixelWidth, k.TilePixelHeight, k.CanvasPixelWidth, k.CanvasPixelHeight));
        Assert.True(k.SupportsBrightness && k.SupportsEdgeGlow && k.SupportsRegionRender);
        Assert.Equal((10, 100), (k.BrightnessMin, k.BrightnessMax));
        Assert.Equal(11, k.Controls.Count);
        var d = sim.GetCapabilities(Dpad)!;
        Assert.True(d.ReportsBattery);
        Assert.Equal(6, d.Controls.Count);
        Assert.Null(sim.GetCapabilities("nope"));
    }

    [Fact]
    public async Task Start_connects_both_devices_unless_disabled_and_reports_status_events()
    {
        var sim = new SimulatedHardwareService(options: new SimulatorOptions { ConnectOnStart = false });
        var seen = new List<DeviceStatus>();
        sim.DeviceStatusChanged += (_, s) => seen.Add(s);
        await sim.StartAsync(default);
        Assert.Empty(sim.Devices);

        sim.Connect(DeviceKind.Dialpad);
        var status = Assert.Single(sim.Devices);
        Assert.Equal(ConnectionState.Claimed, status.State);
        Assert.Equal(95, status.BatteryPercent);
        Assert.Equal(ConnectionState.Claimed, seen[^1].State);

        sim.SetBattery(Dpad, 40, true);
        Assert.Equal((40, true), (sim.Devices[0].BatteryPercent!.Value, sim.Devices[0].Charging!.Value));

        sim.Disconnect(DeviceKind.Dialpad);
        Assert.Empty(sim.Devices);
        Assert.Equal(ConnectionState.Absent, seen[^1].State);
        Assert.Throws<InvalidOperationException>(() => sim.SetBattery(Pad, 10, false));
    }

    [Fact]
    public void Input_while_unplugged_is_ignored_and_invalid_controls_throw()
    {
        var sim = new SimulatedHardwareService(options: new SimulatorOptions { ConnectOnStart = false });
        var raw = new List<RawInputEvent>();
        sim.RawInput += (_, e) => raw.Add(e);
        sim.Press(Pad, new ControlId(ControlKind.LcdKey, 0));
        Assert.Empty(raw);
        sim.Connect(DeviceKind.Keypad);
        Assert.Throws<ArgumentException>(() => sim.Press(Pad, new ControlId(ControlKind.LcdKey, 9)));
        Assert.Throws<ArgumentException>(() => sim.Press(Pad, new ControlId(ControlKind.Dial, 0)));
        Assert.Throws<ArgumentException>(() => sim.Press("missing", new ControlId(ControlKind.LcdKey, 0)));
        Assert.Throws<ArgumentException>(() => sim.Rotate(Pad, new ControlId(ControlKind.LcdKey, 0), 1));
    }

    [Fact]
    public async Task Raw_events_carry_monotonic_ticks_sequence_and_signed_delta_and_ignore_duplicates()
    {
        var sim = await Started();
        var raw = new List<RawInputEvent>();
        sim.RawInput += (_, e) => raw.Add(e);
        var key = new ControlId(ControlKind.LcdKey, 2);
        sim.Press(Pad, key); sim.Press(Pad, key);                 // duplicate down
        sim.AdvanceTime(Ms(10));
        sim.Release(Pad, key); sim.Release(Pad, key);             // duplicate up
        sim.Rotate(Dpad, new ControlId(ControlKind.Roller, 0), -4);
        Assert.Equal(new[] { InputKind.Down, InputKind.Up, InputKind.Rotate }, raw.Select(e => e.Kind));
        Assert.Equal(new long[] { 1, 2 }, raw.Take(2).Select(e => e.Sequence));
        Assert.Equal(Ms(10).Ticks, raw[1].TimestampTicks - raw[0].TimestampTicks);
        Assert.Equal(-4, raw[2].Delta);
    }

    [Fact]
    public async Task Tile_render_shows_up_in_current_tiles_at_the_right_origin()
    {
        var sim = await Started();
        var result = await sim.RenderAsync(new RenderBatch(Pad, 1, new RenderCommand[] { new TileRender(4, Pixels.Tile(200, 100, 50)) }, false), default);
        Assert.Equal(RenderOutcome.Acknowledged, result.Outcome);
        var tiles = sim.CurrentTiles(Pad);
        Assert.Equal(9, tiles.Count);
        Assert.Equal((200, 100, 50), Pixels.At(tiles[4], 60, 60));
        Assert.Equal((0, 0, 0), Pixels.At(tiles[3], 60, 60));
        var canvas = sim.CurrentCanvas(Pad);
        Assert.Equal((200, 100, 50), Pixels.At(canvas, 181 + 5, 164 + 5));      // tile 4 origin = (181, 164)
        Assert.Empty(sim.CurrentTiles(Dpad));
    }

    [Fact]
    public async Task Region_canvas_and_edge_glow_compose_like_the_device()
    {
        var sim = await Started();
        await sim.RenderAsync(new RenderBatch(Pad, 1, new RenderCommand[] { new CanvasRender(Pixels.Solid(480, 480, 10, 10, 10)) }, true), default);
        await sim.RenderAsync(new RenderBatch(Pad, 2, new RenderCommand[]
        {
            new TileRender(0, Pixels.Tile(255, 0, 0)),
            new RegionRender(300, 300, Pixels.Solid(20, 20, 1, 2, 3)),
            new EdgeGlow(0, new Rgb(R: 9, G: 8, B: 7), 6),
        }, true), default);
        var canvas = sim.CurrentCanvas(Pad);
        Assert.Equal((1, 2, 3), Pixels.At(canvas, 305, 305));
        Assert.Equal((255, 0, 0), Pixels.At(canvas, 23 + 50, 6 + 50));          // tile body untouched by the glow
        Assert.Equal((7, 8, 9), Pixels.At(canvas, 23 - 3, 6 + 50));             // glow in the gutter (B,G,R order)
        Assert.Equal((10, 10, 10), Pixels.At(canvas, 23 - 8, 6 + 50));          // beyond the thickness
        Assert.Equal((10, 10, 10), Pixels.At(sim.CurrentTiles(Pad)[1], 5, 5));
    }

    [Fact]
    public async Task Invalid_images_fail_without_changing_the_frame_and_brightness_is_clamped()
    {
        var sim = await Started();
        var bad = await sim.RenderAsync(new RenderBatch(Pad, 1, new RenderCommand[] { new TileRender(0, Pixels.Solid(10, 10, 1, 1, 1)) }, false), default);
        Assert.Equal(RenderOutcome.Failed, bad.Outcome);
        await sim.RenderAsync(new RenderBatch(Pad, 2, new RenderCommand[] { new BrightnessSet(3) }, false), default);
        Assert.Equal(10, sim.CurrentBrightness(Pad));
        await sim.RenderAsync(new RenderBatch(Pad, 3, new RenderCommand[] { new BrightnessSet(500) }, false), default);
        Assert.Equal(100, sim.CurrentBrightness(Pad));
    }

    [Fact]
    public async Task Dialpad_and_unknown_devices_reject_render()
    {
        var sim = await Started();
        Assert.Equal(RenderOutcome.Failed, (await sim.RenderAsync(new RenderBatch(Dpad, 1, Array.Empty<RenderCommand>(), false), default)).Outcome);
        Assert.Equal(RenderOutcome.Failed, (await sim.RenderAsync(new RenderBatch("x", 1, Array.Empty<RenderCommand>(), false), default)).Outcome);
    }

    [Fact]
    public async Task Render_on_an_unplugged_keypad_is_device_unavailable()
    {
        var sim = await Started();
        sim.Disconnect(DeviceKind.Keypad);
        var r = await sim.RenderAsync(new RenderBatch(Pad, 1, new RenderCommand[] { new TileRender(0, Pixels.Tile(1, 1, 1)) }, false), default);
        Assert.Equal(RenderOutcome.DeviceUnavailable, r.Outcome);
    }

    [Fact]
    public async Task Reconnect_repaints_the_last_good_frame()
    {
        var painted = new List<RenderCommand>();
        var sim = await Started(new SimulatorOptions { AckPolicy = c => { lock (painted) painted.Add(c); return RenderOutcome.Acknowledged; } });
        await sim.RenderAsync(new RenderBatch(Pad, 1, new RenderCommand[] { new TileRender(0, Pixels.Tile(5, 5, 5)), new TileRender(8, Pixels.Tile(6, 6, 6)) }, true), default);
        sim.Disconnect(DeviceKind.Keypad);
        painted.Clear();
        sim.Connect(DeviceKind.Keypad);
        await sim.SettleAsync();
        Assert.Equal(new[] { 0, 8 }, painted.OfType<TileRender>().Select(t => t.TileIndex));
    }

    [Fact]
    public async Task Ack_policy_can_simulate_a_missed_commit_ack()
    {
        var sim = await Started(new SimulatorOptions { AckPolicy = _ => RenderOutcome.SubmittedUnacknowledged });
        var r = await sim.RenderAsync(new RenderBatch(Pad, 1, new RenderCommand[] { new TileRender(1, Pixels.Tile(9, 9, 9)) }, false), default);
        Assert.Equal(RenderOutcome.SubmittedUnacknowledged, r.Outcome);
        Assert.Equal((9, 9, 9), Pixels.At(sim.CurrentTiles(Pad)[1], 1, 1));         // pixels still painted
    }

    [Fact]
    public async Task Latency_makes_coalescing_deterministic_with_the_injected_clock()
    {
        var clock = new ManualClock();
        var sim = await Started(new SimulatorOptions { RenderLatency = Ms(10) }, clock);
        RenderBatch B(long g, int tile, byte shade) => new(Pad, g, new RenderCommand[] { new TileRender(tile, Pixels.Tile(shade, shade, shade)) }, false);
        var t1 = sim.RenderAsync(B(1, 0, 11), default);
        await Task.Delay(30);                                        // let g1 reach the clock delay
        var t2 = sim.RenderAsync(B(2, 1, 22), default);
        var t3 = sim.RenderAsync(B(3, 2, 33), default);
        Assert.Equal(RenderOutcome.Superseded, (await t2).Outcome);
        await Pump(sim, t1, t3);
        Assert.Equal(RenderOutcome.Acknowledged, t1.Result.Outcome);
        Assert.Equal(RenderOutcome.Acknowledged, t3.Result.Outcome);
        var tiles = sim.CurrentTiles(Pad);
        Assert.Equal(11, Pixels.At(tiles[0], 0, 0).B);
        Assert.Equal(0, Pixels.At(tiles[1], 0, 0).B);                // superseded, never painted
        Assert.Equal(33, Pixels.At(tiles[2], 0, 0).B);
    }

    [Fact]
    public async Task Stop_releases_devices_and_start_can_run_again()
    {
        var sim = await Started();
        var states = new List<ConnectionState>();
        sim.DeviceStatusChanged += (_, s) => states.Add(s.State);
        await sim.StopAsync(default);
        Assert.Equal(new[] { ConnectionState.Released, ConnectionState.Released }, states);
        Assert.All(sim.Devices, d => Assert.Equal(ConnectionState.Released, d.State));
        await sim.StartAsync(default);
        Assert.All(sim.Devices, d => Assert.Equal(ConnectionState.Claimed, d.State));
    }
}
