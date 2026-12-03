using LogiCoolJ.Contracts.Hardware;
using LogiCoolJ.Hardware.Adapters;
using LogiCoolJ.Hardware.Protocol;
using LogiCoolJ.Hardware.Render;
using LogiCoolJ.Hardware.Time;
using Xunit;

namespace LogiCoolJ.Hardware.Tests;

public class ClaimRollbackTests
{
    [Fact]
    public async Task Keypad_claim_that_fails_halfway_gives_the_first_cid_back_and_a_retry_does_not_adopt_diverted_flags()
    {
        var provider = new FakeHidProvider();
        var dev = new FakeKeypad();
        provider.Add(dev, FakeKeypad.Infos());
        dev.Cids[0x01A1] = (0x20, 0, 0);
        var fail = true;
        dev.Intercept = req =>
        {
            if (fail && req[2] == 2 && (req[3] >> 4) == Hidpp.ReprogSetCidReporting && req[5] == 0xA2) throw new IOException("gone");
            return false;
        };
        var a = new KeypadAdapter(provider, SystemClock.Instance, new StubJpeg());
        await Assert.ThrowsAsync<IOException>(() => a.ClaimAsync(default));
        Assert.Equal(0, dev.Cids[0x01A1].Flags & 0x01);              // diverted CID handed back, not left on a closed handle
        Assert.All(provider.Opened, c => Assert.True(c.Disposed));

        fail = false;
        dev.Cids[0x01A1] = (0x21, 0, 0);                              // leftover divert bit from a failed claim elsewhere
        var b = new KeypadAdapter(provider, SystemClock.Instance, new StubJpeg());
        await b.ClaimAsync(default);
        await b.ReleaseAsync(default);
        Assert.Equal(0x22, dev.Cids[0x01A1].Flags);                  // divert bit not adopted as "original"
    }

    [Fact]
    public async Task Dialpad_claim_that_fails_on_the_second_encoder_switches_both_off_and_restores_buttons()
    {
        var provider = new FakeHidProvider();
        var dev = new FakeDialpad();
        provider.Add(dev, FakeDialpad.Infos());
        dev.Intercept = req =>
            req[2] == (byte)(Array.IndexOf(dev.FeatureIds, Hidpp.FeatureDialpadEncoder) + 1) && req[4] == DialpadProtocol.EncoderDial && req[5] == 1
                ? throw new IOException("gone") : false;
        var a = new DialpadAdapter(provider, SystemClock.Instance);
        await Assert.ThrowsAsync<IOException>(() => a.ClaimAsync(default));
        Assert.Equal(0, dev.EncoderReporting[DialpadProtocol.EncoderRoller]);
        Assert.All(DialpadProtocol.ButtonCids, cid => Assert.Equal(0, dev.Cids[cid].Flags & 0x01));
        Assert.All(provider.Opened, c => Assert.True(c.Disposed));
    }

    [Fact]
    public void Restore_flags_clear_divert_and_set_the_valid_bits()
    {
        Assert.Equal(0x02, Hidpp.RestoreFlags(0x00));
        Assert.Equal(0x22, Hidpp.RestoreFlags(0x21));
        Assert.Equal(0x0E, Hidpp.RestoreFlags(0x05));               // persist original -> pvalid too
    }

    [Fact]
    public async Task Lost_is_visible_through_IsLost_even_with_no_subscriber()
    {
        var provider = new FakeHidProvider();
        var dev = new FakeKeypad();
        provider.Add(dev, FakeKeypad.Infos());
        var a = new KeypadAdapter(provider, SystemClock.Instance, new StubJpeg());
        await a.ClaimAsync(default);
        Assert.False(a.IsLost);
        dev.Unplug();
        await Wait.Until(() => a.IsLost);
        await a.ReleaseAsync(default);
    }
}

public class HidppClientFixTests
{
    [Fact]
    public async Task A_write_that_stalls_past_the_timeout_surfaces_as_TimeoutException()
    {
        var c = new HidppClient(async (_, t) => await Task.Delay(Timeout.Infinite, t));
        await Assert.ThrowsAsync<TimeoutException>(() => c.RequestAsync(2, 0, null, TimeSpan.FromMilliseconds(50), default));
    }

    [Fact]
    public async Task A_late_reply_for_another_cid_does_not_complete_the_request()
    {
        var c = new HidppClient((_, _) => Task.CompletedTask);
        var task = c.RequestAsync(2, Hidpp.ReprogGetCidReporting, Hidpp.GetCidParams(0x0056), TimeSpan.FromSeconds(2), default, echoBytes: 2);
        await Task.Delay(30);
        byte[] Reply(ushort cid) { var r = new byte[20]; r[0] = 0x11; r[1] = 0xFF; r[2] = 2; r[3] = (byte)((Hidpp.ReprogGetCidReporting << 4) | 0x0B); r[4] = (byte)(cid >> 8); r[5] = (byte)cid; r[6] = 0x20; return r; }
        Assert.True(c.TryHandleReport(Reply(0x0053)));              // stale: consumed
        await Task.Delay(30);
        Assert.False(task.IsCompleted);
        Assert.True(c.TryHandleReport(Reply(0x0056)));
        Assert.Equal(0x20, Hidpp.ParseCidReporting(await task).Flags);
    }
}

public class ServiceTakeOverTests
{
    [Fact]
    public async Task Discovery_never_claims_while_logitech_runs_unless_take_over_is_set()
    {
        var provider = new FakeHidProvider();
        provider.Add(new FakeKeypad(), FakeKeypad.Infos());
        var svc = new DirectHardwareService(provider, SystemClock.Instance, jpeg: new StubJpeg(),
            discoveryInterval: TimeSpan.FromMilliseconds(20), processProbe: () => new[] { "logioptionsplus" });
        await svc.StartAsync(default);
        await Task.Delay(150);
        Assert.Empty(provider.Opened);
        Assert.DoesNotContain(svc.Devices, d => d.State == ConnectionState.Claimed);

        svc.AllowClaimWhileLogitech = true;
        await Wait.Until(() => svc.Devices.Any(d => d.State == ConnectionState.Claimed));
        await svc.DisposeAsync();
    }
}

public class RenderFixTests
{
    private sealed class Sink : IRenderSink
    {
        public bool IsAvailable => true;
        public readonly List<RenderCommand> Executed = new();
        public Func<RenderCommand, (RenderOutcome, string?)> Handler = _ => (RenderOutcome.Acknowledged, null);
        public Task<(RenderOutcome Outcome, string? Detail)> ExecuteAsync(RenderCommand c, CancellationToken ct) { Executed.Add(c); return Task.FromResult(Handler(c)); }
    }
    private static RenderBatch Batch(long gen, params RenderCommand[] cmds) => new("dev", gen, cmds, false);
    private static RegionRender Region(int x, int y, int w, int h) => new(x, y, Pixels.Solid(w, h, 1, 1, 1));

    [Fact]
    public async Task A_covering_region_replaces_the_remembered_regions_and_tile_it_covers_but_keeps_partial_overlaps()
    {
        var q = new RenderQueue("dev", new Sink());
        await q.EnqueueAsync(Batch(1, Region(10, 10, 20, 20), Region(300, 300, 50, 50), new TileRender(0, Pixels.Tile(2, 2, 2))), default);
        await q.EnqueueAsync(Batch(2, Region(0, 0, 160, 140)), default);          // covers the small region and tile 0 (23,6,118,118)
        Assert.Equal(2, q.LastFrame.Count);
        Assert.Contains(q.LastFrame, c => c is RegionRender { X: 300 });
        await q.EnqueueAsync(Batch(3, Region(320, 320, 60, 60)), default);        // partial overlap with the 300,300 region: both kept, in order
        Assert.Equal(3, q.LastFrame.Count);
        Assert.IsType<RegionRender>(q.LastFrame[^1]);
    }

    [Fact]
    public async Task Remembered_regions_are_capped()
    {
        var q = new RenderQueue("dev", new Sink());
        for (var i = 0; i < 60; i++) await q.EnqueueAsync(Batch(i + 1, Region(i * 3 % 400, (i * 7) % 400, 2, 2)), default);
        Assert.True(q.LastFrame.Count(c => c is RegionRender) <= 32);
    }

    [Fact]
    public async Task Glow_off_is_not_remembered_for_replay()
    {
        var q = new RenderQueue("dev", new Sink());
        await q.EnqueueAsync(Batch(1, new EdgeGlow(1, new Rgb(1, 2, 3), 4)), default);
        Assert.Single(q.LastFrame);
        await q.EnqueueAsync(Batch(2, new EdgeGlow(1, new Rgb(0, 0, 0), 0)), default);
        Assert.Empty(q.LastFrame);
    }

    [Fact]
    public async Task A_refused_brightness_does_not_block_the_tiles_after_it()
    {
        var sink = new Sink { Handler = c => c is BrightnessSet ? (RenderOutcome.Failed, "no feature") : (RenderOutcome.Acknowledged, null) };
        var q = new RenderQueue("dev", sink);
        var r = await q.EnqueueAsync(new RenderBatch("dev", 1, new RenderCommand[] { new BrightnessSet(50), new TileRender(0, Pixels.Tile(1, 1, 1)) }, true), default);
        Assert.Equal(RenderOutcome.Acknowledged, r.Outcome);
        Assert.Contains("Brightness not applied", r.Detail);
        Assert.Equal(2, sink.Executed.Count);
    }

    [Fact]
    public void Glow_off_with_nothing_lit_sends_nothing_and_a_thinner_or_off_glow_clears_the_old_ring()
    {
        var c = new CanvasCompositor();
        Assert.Empty(c.Apply(new EdgeGlow(0, new Rgb(0, 0, 0), 0)));
        c.Apply(new EdgeGlow(0, new Rgb(255, 0, 0), 6));
        var thin = Assert.Single(c.Apply(new EdgeGlow(0, new Rgb(255, 0, 0), 2)));
        Assert.Equal((0, 0, 0), Pixels.At(thin.Image, 0, 0));                    // outer 4 px cleared (region sized for the old ring)
        Assert.Equal((0, 0, 255), Pixels.At(thin.Image, 4, 4));                  // 2 px ring still lit
        var off = Assert.Single(c.Apply(new EdgeGlow(0, new Rgb(0, 0, 0), 0)));
        Assert.Equal((0, 0, 0), Pixels.At(off.Image, 4, 4));
        Assert.Empty(c.Apply(new EdgeGlow(0, new Rgb(0, 0, 0), 0)));
    }
}

public class JpegQualityMemoryTests
{
    private sealed class SizeByQuality : IJpegEncoder
    {
        public int Calls;
        public byte[] Encode(Bitmap32 image, int quality) { Calls++; return new byte[quality * 1000]; }
    }

    [Fact]
    public void Encode_starts_at_the_last_accepted_quality_for_that_image_size()
    {
        var jpeg = new SizeByQuality();
        var a = new KeypadAdapter(new FakeHidProvider(), SystemClock.Instance, jpeg);
        var tile = Pixels.Tile(1, 1, 1);
        a.EncodeFit(tile);
        Assert.Equal(5, jpeg.Calls);                                              // 70,60,50,40,30 -> 30 fits
        jpeg.Calls = 0;
        a.EncodeFit(tile);
        Assert.Equal(1, jpeg.Calls);
        jpeg.Calls = 0;
        a.EncodeFit(Pixels.Solid(20, 20, 1, 1, 1));                                // other size starts at 70 again
        Assert.Equal(5, jpeg.Calls);
    }
}
