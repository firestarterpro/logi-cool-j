using LogiCoolJ.Contracts.Hardware;
using LogiCoolJ.Hardware.Adapters;
using LogiCoolJ.Hardware.Hid;
using LogiCoolJ.Hardware.Protocol;
using LogiCoolJ.Hardware.Render;
using LogiCoolJ.Hardware.Time;
using Xunit;

namespace LogiCoolJ.Hardware.Tests;

public class KeypadAdapterTests
{
    private static (KeypadAdapter Adapter, FakeKeypad Device, FakeHidProvider Provider, StubJpeg Jpeg) Make(TimeSpan? ack = null)
    {
        var provider = new FakeHidProvider();
        var device = new FakeKeypad();
        provider.Add(device, FakeKeypad.Infos());
        var jpeg = new StubJpeg();
        return (new KeypadAdapter(provider, SystemClock.Instance, jpeg, ackTimeout: ack ?? TimeSpan.FromMilliseconds(300)), device, provider, jpeg);
    }

    [Fact]
    public async Task Claim_opens_the_three_collections_diverts_page_keys_and_reports_features_by_id()
    {
        var (a, dev, provider, _) = Make();
        await a.ClaimAsync(default);
        Assert.Equal(3, provider.Opened.Count);
        Assert.Equal(HidAccess.WriteExclusive, provider.Opened.Single(c => c.Info.CollectionNumber == 3).Access);
        Assert.Equal(HidAccess.ReadShared, provider.Opened.Single(c => c.Info.CollectionNumber == 2).Access);
        Assert.Equal(HidAccess.ReadWriteShared, provider.Opened.Single(c => c.Info.CollectionNumber == 1).Access);
        Assert.Equal(0x03, dev.Cids[0x01A1].Flags);
        Assert.Equal(0x03, dev.Cids[0x01A2].Flags);
        Assert.Contains("page keys diverted", a.ClaimNotes);
        Assert.Equal(75, a.BrightnessRead);
        await a.ReleaseAsync(default);
    }

    [Fact]
    public async Task Release_restores_the_original_reporting_reads_it_back_and_closes_every_handle()
    {
        var (a, dev, provider, _) = Make();
        dev.Cids[0x01A1] = (0x20, 0x0000, 0x00);
        await a.ClaimAsync(default);
        await a.ExecuteAsync(new BrightnessSet(30), default);
        await a.ReleaseAsync(default);

        Assert.Equal(0x22, dev.Cids[0x01A1].Flags);                  // snapshot restored (dvalid set so the device applies it), not zeroed
        Assert.Equal(0x02, dev.Cids[0x01A2].Flags);                  // divert cleared, dvalid set
        Assert.Equal(75, dev.Brightness);                            // brightness put back
        Assert.Contains("read-back matches", a.ReleaseReport);
        Assert.All(provider.Opened, c => Assert.True(c.Disposed));
        Assert.False(a.IsAvailable);
        await a.ReleaseAsync(default);                               // idempotent
    }

    [Fact]
    public async Task Release_restores_even_when_the_device_stopped_answering_and_never_hangs()
    {
        var (a, dev, provider, _) = Make();
        await a.ClaimAsync(default);
        dev.Silent = true;
        var started = Environment.TickCount64;
        await a.ReleaseAsync(default);
        Assert.True(Environment.TickCount64 - started < 5000);
        Assert.All(provider.Opened, c => Assert.True(c.Disposed));
        Assert.Contains("restore failed", a.ReleaseReport);
    }

    [Fact]
    public async Task Missing_device_is_not_present_and_exclusive_open_failure_leaks_nothing()
    {
        var empty = new KeypadAdapter(new FakeHidProvider(), SystemClock.Instance, new StubJpeg());
        var ex = await Assert.ThrowsAsync<HardwareClaimException>(() => empty.ClaimAsync(default));
        Assert.True(ex.NotPresent);

        var (a, dev, provider, _) = Make();
        dev.Locked = true;
        var ex2 = await Assert.ThrowsAsync<HardwareClaimException>(() => a.ClaimAsync(default));
        Assert.False(ex2.NotPresent);
        Assert.All(provider.Opened, c => Assert.True(c.Disposed));
    }

    [Fact]
    public async Task Unexpected_usages_are_refused()
    {
        var provider = new FakeHidProvider();
        var infos = FakeKeypad.Infos();
        infos[1] = infos[1] with { Usage = 0x9999 };
        provider.Add(new FakeKeypad(), infos);
        var a = new KeypadAdapter(provider, SystemClock.Instance, new StubJpeg());
        await Assert.ThrowsAsync<HardwareClaimException>(() => a.ClaimAsync(default));
        Assert.Empty(provider.Opened);
    }

    [Fact]
    public async Task Lcd_and_page_key_reports_become_down_up_events_without_duplicates()
    {
        var (a, dev, _, _) = Make();
        var queue = new System.Collections.Concurrent.ConcurrentQueue<RawInputEvent>();
        a.Input += queue.Enqueue;
        await a.ClaimAsync(default);

        // Cross-collection ordering is not defined (two reader threads), so the phases are sequenced here.
        dev.HoldKeys(0, 4); dev.HoldKeys(0, 4); dev.HoldKeys(4); dev.HoldKeys();
        await Wait.Until(() => queue.Count >= 4);
        dev.PressPage(0x01A2); dev.PressPage(0x01A2); dev.PressPage();
        await Wait.Until(() => queue.Count >= 6);
        var events = queue.ToList();
        Assert.Equal(new[]
        {
            "LcdKey:0 Down", "LcdKey:4 Down", "LcdKey:0 Up", "LcdKey:4 Up", "PageKey:1 Down", "PageKey:1 Up",
        }, events.Select(e => $"{e.Control} {e.Kind}"));
        Assert.Equal(Enumerable.Range(1, 6).Select(i => (long)i), events.Select(e => e.Sequence));
        Assert.True(events.Zip(events.Skip(1)).All(p => p.Second.TimestampTicks >= p.First.TimestampTicks));
        await a.ReleaseAsync(default);
    }

    [Fact]
    public async Task Tile_paint_sends_framed_jpeg_to_col03_and_waits_for_the_commit_ack()
    {
        var (a, dev, _, jpeg) = Make();
        await a.ClaimAsync(default);
        var (outcome, detail) = await a.ExecuteAsync(new TileRender(4, Pixels.Tile(1, 2, 3)), default);
        Assert.Equal(RenderOutcome.Acknowledged, outcome);
        Assert.Null(detail);
        Assert.Equal(2, dev.LcdPackets.Count);                       // 5000-byte stub = 4075 + 925
        var (x, y, w, h, body) = LcdPacketBuilder.Parse(dev.LcdPackets);
        Assert.Equal((181, 164, 118, 118), (x, y, w, h));
        Assert.Equal(5000, body.Length);
        Assert.Equal(new[] { 70 }, jpeg.Qualities);
        await a.ReleaseAsync(default);
    }

    [Fact]
    public async Task Missed_ack_times_out_and_reports_submitted_unacknowledged_instead_of_blocking()
    {
        var (a, dev, _, _) = Make(ack: TimeSpan.FromMilliseconds(60));
        dev.AckLcd = false;
        await a.ClaimAsync(default);
        var started = Environment.TickCount64;
        var (outcome, _) = await a.ExecuteAsync(new TileRender(0, Pixels.Tile(1, 1, 1)), default);
        Assert.Equal(RenderOutcome.SubmittedUnacknowledged, outcome);
        Assert.True(Environment.TickCount64 - started < 3000);
        dev.AckLcd = true;
        Assert.Equal(RenderOutcome.Acknowledged, (await a.ExecuteAsync(new TileRender(0, Pixels.Tile(2, 2, 2)), default)).Outcome);
        await a.ReleaseAsync(default);
    }

    [Fact]
    public async Task A_stale_ack_from_a_previous_frame_does_not_acknowledge_the_next_one()
    {
        var (a, dev, _, _) = Make(ack: TimeSpan.FromMilliseconds(60));
        await a.ClaimAsync(default);
        dev.Find(2)!.Push(FakeKeypad.Ack());                         // stray ACK arrives before the frame is sent
        await Task.Delay(30);
        dev.AckLcd = false;
        Assert.Equal(RenderOutcome.SubmittedUnacknowledged, (await a.ExecuteAsync(new TileRender(0, Pixels.Tile(1, 1, 1)), default)).Outcome);
        await a.ReleaseAsync(default);
    }

    [Fact]
    public async Task Edge_glow_repaints_the_surrounding_region_from_the_shadow_canvas()
    {
        var (a, dev, _, _) = Make();
        await a.ClaimAsync(default);
        await a.ExecuteAsync(new TileRender(0, Pixels.Tile(9, 9, 9)), default);
        dev.LcdPackets.Clear();
        var (outcome, _) = await a.ExecuteAsync(new EdgeGlow(0, new Rgb(255, 0, 0), 6), default);
        Assert.Equal(RenderOutcome.Acknowledged, outcome);
        var (x, y, w, h, _) = LcdPacketBuilder.Parse(dev.LcdPackets);
        Assert.Equal((17, 0, 130, 130), (x, y, w, h));               // tile 0 at (23,6) +/- 6
        await a.ReleaseAsync(default);
    }

    [Fact]
    public async Task Brightness_goes_out_as_hidpp_set_and_oversized_frames_drop_quality()
    {
        var (a, dev, _, jpeg) = Make();
        await a.ClaimAsync(default);
        Assert.Equal(RenderOutcome.Acknowledged, (await a.ExecuteAsync(new BrightnessSet(40), default)).Outcome);
        Assert.Equal(new[] { 40 }, dev.BrightnessSets);
        Assert.Equal(RenderOutcome.Acknowledged, (await a.ExecuteAsync(new BrightnessSet(1), default)).Outcome);
        Assert.Equal(10, dev.BrightnessSets[^1]);                    // clamped to the documented floor

        jpeg.Size = 60_000;
        var (outcome, detail) = await a.ExecuteAsync(new TileRender(0, Pixels.Tile(1, 1, 1)), default);
        Assert.Equal(RenderOutcome.Failed, outcome);
        Assert.Equal(new[] { 70, 60, 50, 40, 30 }, jpeg.Qualities);
        await a.ReleaseAsync(default);
    }

    [Fact]
    public async Task Render_before_claim_or_after_release_is_device_unavailable()
    {
        var (a, _, _, _) = Make();
        Assert.Equal(RenderOutcome.DeviceUnavailable, (await a.ExecuteAsync(new BrightnessSet(50), default)).Outcome);
        await a.ClaimAsync(default);
        await a.ReleaseAsync(default);
        Assert.Equal(RenderOutcome.DeviceUnavailable, (await a.ExecuteAsync(new BrightnessSet(50), default)).Outcome);
    }

    [Fact]
    public async Task Unplugging_raises_lost_once()
    {
        var (a, dev, _, _) = Make();
        var lost = new List<string>();
        a.Lost += lost.Add;
        await a.ClaimAsync(default);
        dev.Unplug();
        await Wait.Until(() => lost.Count > 0);
        await Task.Delay(50);
        Assert.Single(lost);
        await a.ReleaseAsync(default);                               // best-effort release after loss must not throw
    }
}

public class DialpadAdapterTests
{
    private static (DialpadAdapter Adapter, FakeDialpad Device, FakeHidProvider Provider) Make()
    {
        var provider = new FakeHidProvider();
        var device = new FakeDialpad();
        provider.Add(device, FakeDialpad.Infos());
        return (new DialpadAdapter(provider, SystemClock.Instance), device, provider);
    }

    [Fact]
    public async Task Claim_finds_features_by_id_enables_reporting_and_reads_the_battery()
    {
        var (a, dev, provider) = Make();
        await a.ClaimAsync(default);
        Assert.Single(provider.Opened);
        Assert.Equal(2, provider.Opened[0].Info.CollectionNumber);        // FF43:0202 collection, not the generic one
        Assert.Equal(1, dev.EncoderReporting[0]);
        Assert.Equal(1, dev.EncoderReporting[1]);
        Assert.Equal(0x03, dev.Cids[0x0053].Flags);
        Assert.Equal(0x03, dev.Cids[0x005A].Flags);
        Assert.Equal(87, a.BatteryPercent);
        Assert.False(a.Charging);
        Assert.Contains("4 features", a.ClaimNotes);
        await a.ReleaseAsync(default);
    }

    [Fact]
    public async Task Release_disables_encoders_restores_buttons_with_read_back_and_closes()
    {
        var (a, dev, provider) = Make();
        dev.Cids[0x0056] = (0x10, 0x0000, 0x00);
        await a.ClaimAsync(default);
        await a.ReleaseAsync(default);
        Assert.Equal(0, dev.EncoderReporting[0]);
        Assert.Equal(0, dev.EncoderReporting[1]);
        Assert.Equal(0x12, dev.Cids[0x0056].Flags);
        Assert.Equal(0x02, dev.Cids[0x0053].Flags);
        Assert.Contains("read-back matches", a.ReleaseReport);
        Assert.All(provider.Opened, c => Assert.True(c.Disposed));
    }

    [Fact]
    public async Task Input_reports_become_signed_rotates_and_button_transitions()
    {
        var (a, dev, _) = Make();
        var events = new List<RawInputEvent>();
        a.Input += events.Add;
        await a.ClaimAsync(default);
        dev.Encoder(DialpadProtocol.EncoderDial, 5);
        dev.Encoder(DialpadProtocol.EncoderDial, -2);
        dev.Encoder(DialpadProtocol.EncoderRoller, 3);
        dev.HoldButtons(0x0053); dev.HoldButtons(0x0053, 0x005A); dev.HoldButtons();
        await Wait.Until(() => events.Count >= 7);
        Assert.Equal(new[]
        {
            "Dial:0 Rotate 5", "Dial:0 Rotate -2", "Roller:0 Rotate -3",
            "Button:0 Down 0", "Button:3 Down 0", "Button:0 Up 0", "Button:3 Up 0",
        }.Length, events.Count);
        Assert.Equal(new[] { 5, -2, -3 }, events.Where(e => e.Kind == InputKind.Rotate).Select(e => e.Delta));
        Assert.Equal(new[] { 0, 3, 0, 3 }, events.Where(e => e.Kind != InputKind.Rotate).Select(e => e.Control.Index));
        await a.ReleaseAsync(default);
    }

    [Fact]
    public async Task Battery_can_be_refreshed_and_charging_is_reported()
    {
        var (a, dev, _) = Make();
        await a.ClaimAsync(default);
        dev.BatteryPercent = 12; dev.BatteryStatus = 1;
        await a.RefreshBatteryAsync(default);
        Assert.Equal(12, a.BatteryPercent);
        Assert.True(a.Charging);
        await a.ReleaseAsync(default);
    }

    [Fact]
    public async Task Falls_back_to_a_20_byte_vendor_collection_and_reports_not_present_when_paired_device_is_absent()
    {
        var provider = new FakeHidProvider();
        var infos = FakeDialpad.Infos();
        infos[1] = infos[1] with { Usage = 0x0001 };                       // usage differs, still FF43 with 20-byte output
        var dev = new FakeDialpad();
        provider.Add(dev, infos);
        var a = new DialpadAdapter(provider, SystemClock.Instance);
        await a.ClaimAsync(default);
        Assert.Equal(87, a.BatteryPercent);
        await a.ReleaseAsync(default);

        var none = new DialpadAdapter(new FakeHidProvider(), SystemClock.Instance);
        Assert.True((await Assert.ThrowsAsync<HardwareClaimException>(() => none.ClaimAsync(default))).NotPresent);
    }
}

public class AckWaiterTests
{
    [Fact]
    public async Task Wait_completes_on_signal_and_times_out_on_the_injected_clock()
    {
        var clock = new ManualClock();
        var waiter = new CommitAckWaiter();
        waiter.Reset();
        var timedOut = waiter.WaitAsync(TimeSpan.FromMilliseconds(500), clock, default);
        await Task.Delay(20);
        clock.Advance(TimeSpan.FromMilliseconds(499));
        Assert.False(timedOut.IsCompleted);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.False(await timedOut);

        waiter.Reset();
        var acked = waiter.WaitAsync(TimeSpan.FromMilliseconds(500), clock, default);
        waiter.Signal();
        Assert.True(await acked);
    }
}

public class ColdBootClaimTests
{
    [Fact]
    public async Task Page_key_divert_is_applied_on_every_claim_including_a_cold_replug_where_reporting_flags_are_zero()
    {
        // Evidence shape: after a cold replug the page keys report nothing until 0x1B04 divert is applied.
        var provider = new FakeHidProvider();
        var first = new FakeKeypad();
        provider.Add(first, FakeKeypad.Infos("a"));
        var adapter = new KeypadAdapter(provider, SystemClock.Instance, new StubJpeg());
        await adapter.ClaimAsync(default);
        await adapter.ReleaseAsync(default);
        Assert.Equal(0x02, first.Cids[0x01A1].Flags);

        first.Attached = false;
        var cold = new FakeKeypad();                                   // fresh firmware state, flags 0x00
        provider.Add(cold, FakeKeypad.Infos("b"));
        var again = new KeypadAdapter(provider, SystemClock.Instance, new StubJpeg());
        var events = new List<RawInputEvent>();
        again.Input += events.Add;
        await again.ClaimAsync(default);
        Assert.Equal(0x03, cold.Cids[0x01A1].Flags);
        Assert.Equal(0x03, cold.Cids[0x01A2].Flags);
        cold.PressPage(0x01A1);
        await Wait.Until(() => events.Count == 1);
        await again.ReleaseAsync(default);
    }
}
