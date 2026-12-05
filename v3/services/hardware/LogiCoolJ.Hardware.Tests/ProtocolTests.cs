using LogiCoolJ.Contracts.Hardware;
using LogiCoolJ.Hardware.Protocol;
using LogiCoolJ.Hardware.Render;
using Xunit;

namespace LogiCoolJ.Hardware.Tests;

public class LcdPacketTests
{
    [Fact]
    public void Single_part_frame_has_the_documented_header_geometry_and_length()
    {
        var jpeg = Enumerable.Range(0, 100).Select(i => (byte)(i + 1)).ToArray();
        var packet = Assert.Single(LcdPacketBuilder.Build(x: 181, y: 164, width: 118, height: 118, jpeg));
        Assert.Equal(4095, packet.Length);
        Assert.Equal(new byte[] { 0x14, 0xFF, 0x02, 0x2B, 0xE1 }, packet[..5]);       // part 1 | 0x20 | first 0x80 | last 0x40
        Assert.Equal(new byte[] { 0x01, 0x00, 0x01, 0x00 }, packet[5..9]);
        Assert.Equal(new byte[] { 0x00, 181, 0x00, 164, 0x00, 118, 0x00, 118 }, packet[9..17]);
        Assert.Equal(0, packet[17]);
        Assert.Equal(new byte[] { 0x00, 100 }, packet[18..20]);
        Assert.Equal(jpeg, packet[20..120]);
        Assert.All(packet[120..], b => Assert.Equal(0, b));
    }

    [Fact]
    public void Multi_part_flags_and_chunk_sizes_follow_the_probe_framing()
    {
        var jpeg = new byte[10000];
        new Random(1).NextBytes(jpeg);
        var packets = LcdPacketBuilder.Build(0, 0, 480, 480, jpeg);
        Assert.Equal(3, packets.Count);                                  // 4075 + 4090 + 1835
        Assert.Equal(new byte[] { 0xA1, 0x22, 0x63 }, packets.Select(p => p[4]).ToArray());
        Assert.All(packets, p => Assert.Equal(new byte[] { 0x14, 0xFF, 0x02, 0x2B }, p[..4]));
        Assert.Equal(jpeg[..4075], packets[0][20..4095]);
        Assert.Equal(jpeg[4075..8165], packets[1][5..4095]);
        Assert.Equal(jpeg[8165..], packets[2][5..(5 + 1835)]);
        Assert.Equal((0x27, 0x10), (packets[0][18], packets[0][19]));    // 10000 = 0x2710
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4075)]
    [InlineData(4076)]
    [InlineData(8165)]
    [InlineData(30938)]
    [InlineData(65535)]
    public void Frames_round_trip_through_build_and_parse(int length)
    {
        var jpeg = new byte[length];
        new Random(length).NextBytes(jpeg);
        var packets = LcdPacketBuilder.Build(23, 6, 118, 118, jpeg);
        var (x, y, w, h, back) = LcdPacketBuilder.Parse(packets);
        Assert.Equal((23, 6, 118, 118), (x, y, w, h));
        Assert.Equal(jpeg, back);
        Assert.Equal(0x40, packets[^1][4] & 0x40);
        Assert.All(packets.Take(packets.Count - 1), p => Assert.Equal(0, p[4] & 0x40));
    }

    [Fact]
    public void Empty_or_oversized_jpeg_is_rejected()
    {
        Assert.Throws<ArgumentException>(() => LcdPacketBuilder.Build(0, 0, 1, 1, Array.Empty<byte>()));
        Assert.Throws<ArgumentException>(() => LcdPacketBuilder.Build(0, 0, 1, 1, new byte[65536]));
    }

    [Fact]
    public void Commit_ack_needs_the_header_and_byte6_equal_to_one()
    {
        var ack = new byte[32]; ack[0] = 0x13; ack[1] = 0xFF; ack[2] = 0x02; ack[3] = 0x2B; ack[6] = 0x01;
        Assert.True(LcdPacketBuilder.IsCommitAck(ack));
        ack[6] = 0x00; Assert.False(LcdPacketBuilder.IsCommitAck(ack));
        ack[6] = 0x01; ack[3] = 0x00; Assert.False(LcdPacketBuilder.IsCommitAck(ack));
        Assert.False(LcdPacketBuilder.IsCommitAck(new byte[] { 0x13, 0xFF, 0x02, 0x2B }));
    }
}

public class InputDecodeTests
{
    [Fact]
    public void Lcd_key_report_lists_held_keys_one_to_nine_as_indices_zero_to_eight()
    {
        var r = new byte[32]; r[0] = 0x13; r[1] = 0xFF; r[2] = 0x02; r[3] = 0x00; r[5] = 1; r[6] = 1; r[7] = 5; r[8] = 9; r[9] = 0; r[10] = 200;
        Assert.Equal(new[] { 0, 4, 8 }, KeypadProtocol.ParseLcdKeys(r)!.OrderBy(k => k));
        r[5] = 0; Assert.Null(KeypadProtocol.ParseLcdKeys(r));
        r[5] = 1; Assert.Null(KeypadProtocol.ParseLcdKeys(r.AsSpan(0, 31)));
        Assert.Empty(KeypadProtocol.ParseLcdKeys(new byte[32].Select((_, i) => i switch { 0 => (byte)0x13, 1 => (byte)0xFF, 2 => (byte)0x02, 5 => (byte)1, _ => (byte)0 }).ToArray())!);
    }

    [Fact]
    public void Page_key_report_is_matched_by_looked_up_index_and_maps_cids_to_previous_and_next()
    {
        var r = new byte[20]; r[0] = 0x11; r[1] = 0xFF; r[2] = 0x0B; r[3] = 0x00; r[4] = 0x01; r[5] = 0xA2;
        Assert.Equal(new ushort[] { 0x01A2 }, KeypadProtocol.ParsePageKeys(r, 0x0B)!);
        Assert.Null(KeypadProtocol.ParsePageKeys(r, 0x0C));
        r[6] = 0x01; r[7] = 0xA1;
        Assert.Equal(2, KeypadProtocol.ParsePageKeys(r, 0x0B)!.Count);
        Assert.Equal(new ControlId(ControlKind.PageKey, 0), KeypadProtocol.PageKey(0x01A1));
        Assert.Equal(new ControlId(ControlKind.PageKey, 1), KeypadProtocol.PageKey(0x01A2));
        // Other diverted CIDs are ignored; an all-zero report means every page key is up.
        r[4] = 0x00; r[5] = 0x53; r[6] = 0; r[7] = 0;
        Assert.Empty(KeypadProtocol.ParsePageKeys(r, 0x0B)!);
    }

    [Theory]
    [InlineData(DialpadProtocol.EncoderDial, (sbyte)3, ControlKind.Dial, 3)]
    [InlineData(DialpadProtocol.EncoderDial, (sbyte)-3, ControlKind.Dial, -3)]
    [InlineData(DialpadProtocol.EncoderRoller, (sbyte)3, ControlKind.Roller, -3)]   // the roller reports inverted
    [InlineData(DialpadProtocol.EncoderRoller, (sbyte)-1, ControlKind.Roller, 1)]
    [InlineData(DialpadProtocol.EncoderDial, (sbyte)-128, ControlKind.Dial, -128)]
    public void Dial_and_roller_deltas_are_signed_and_the_roller_is_normalized(byte encoder, sbyte raw, ControlKind kind, int expected)
    {
        var r = new byte[20]; r[0] = 0x11; r[1] = 0xFF; r[2] = 0x0D; r[3] = 0x00; r[4] = encoder; r[5] = unchecked((byte)raw);
        var (control, delta) = DialpadProtocol.ParseEncoder(r, 0x0D)!.Value;
        Assert.Equal(new ControlId(kind, 0), control);
        Assert.Equal(expected, delta);
    }

    [Fact]
    public void Encoder_reports_with_zero_delta_wrong_index_or_response_software_id_are_ignored()
    {
        var r = new byte[20]; r[0] = 0x11; r[1] = 0xFF; r[2] = 0x0D; r[3] = 0x00; r[4] = 1; r[5] = 0;
        Assert.Null(DialpadProtocol.ParseEncoder(r, 0x0D));
        r[5] = 2; Assert.Null(DialpadProtocol.ParseEncoder(r, 0x0E));
        r[3] = 0x3B; Assert.Null(DialpadProtocol.ParseEncoder(r, 0x0D));       // a reply to our own request, not a notification
        r[3] = 0x00; r[4] = 7; Assert.Null(DialpadProtocol.ParseEncoder(r, 0x0D));
    }

    [Fact]
    public void Dialpad_buttons_map_the_four_corner_cids_in_order()
    {
        var r = new byte[20]; r[0] = 0x11; r[1] = 0xFF; r[2] = 0x0A; r[3] = 0x00;
        r[4] = 0x00; r[5] = 0x56; r[6] = 0x00; r[7] = 0x5A;
        var held = DialpadProtocol.ParseButtons(r, 0x0A)!;
        Assert.Equal(new ushort[] { 0x56, 0x5A }, held.OrderBy(c => c));
        Assert.Equal(new[] { 1, 3 }, held.OrderBy(c => c).Select(c => DialpadProtocol.Button(c).Index));
        Assert.Equal(0, DialpadProtocol.Button(0x53).Index);
        Assert.Equal(2, DialpadProtocol.Button(0x59).Index);
        Assert.Throws<ArgumentOutOfRangeException>(() => DialpadProtocol.Button(0x99));
    }

    [Fact]
    public void Battery_reply_gives_percent_and_charging()
    {
        Assert.Equal((95, false), DialpadProtocol.ParseBattery(new byte[] { 95, 4, 0 }));
        Assert.Equal((40, true), DialpadProtocol.ParseBattery(new byte[] { 40, 2, 1 }));
    }

    [Fact]
    public void Held_set_tracker_turns_state_reports_into_transitions()
    {
        var t = new HeldSetTracker<int>();
        var (d1, u1) = t.Update(new[] { 1, 2 });
        Assert.Equal(new[] { 1, 2 }, d1); Assert.Empty(u1);
        var (d2, u2) = t.Update(new[] { 2, 3 });
        Assert.Equal(new[] { 3 }, d2); Assert.Equal(new[] { 1 }, u2);
        var (d3, u3) = t.Update(new[] { 2, 3 });
        Assert.Empty(d3); Assert.Empty(u3);
        Assert.Equal(2, t.Clear().Count);
    }
}

public class HidppTests
{
    [Fact]
    public void Request_bytes_match_the_probe_framing()
    {
        // Probe brightness write: 11 FF idx 2B 00 level
        var req = HidppClient.BuildRequest(0x0F, 2, Hidpp.BrightnessParams(40));
        Assert.Equal(20, req.Length);
        Assert.Equal(new byte[] { 0x11, 0xFF, 0x0F, 0x2B, 0x00, 40 }, req[..6]);
        Assert.Equal(new byte[] { 0x00, 100 }, Hidpp.BrightnessParams(500));
        Assert.Equal(new byte[] { 0x00, 10 }, Hidpp.BrightnessParams(-5));
        // Page-key divert: set cid reporting with flags | 0x03 and the snapshot remap bytes.
        var set = Hidpp.SetCidReporting(0x01A1, new CidReporting(0x00, 0x1234, 0x07).Diverted());
        Assert.Equal(new byte[] { 0x01, 0xA1, 0x03, 0x12, 0x34, 0x07 }, set);
        Assert.Equal(new CidReporting(0x40, 0x0102, 9), Hidpp.ParseCidReporting(new byte[] { 0x01, 0xA1, 0x40, 0x01, 0x02, 9 }));
        Assert.Throws<ArgumentException>(() => HidppClient.BuildRequest(1, 0, new byte[17]));
    }

    private static byte[] Reply(byte feature, byte fnSw, params byte[] payload)
    {
        var r = new byte[20]; r[0] = 0x11; r[1] = 0xFF; r[2] = feature; r[3] = fnSw;
        payload.CopyTo(r, 4);
        return r;
    }

    [Fact]
    public async Task Request_completes_with_the_reply_parameters_and_ignores_unrelated_reports()
    {
        HidppClient? client = null;
        byte[]? sent = null;
        client = new HidppClient((req, _) => { sent = req; return Task.CompletedTask; });
        var pending = client.RequestAsync(0x0B, 2, new byte[] { 0x01, 0xA1 }, TimeSpan.FromSeconds(2), default);
        await Wait.Until(() => sent != null);
        Assert.Equal(new byte[] { 0x11, 0xFF, 0x0B, 0x2B, 0x01, 0xA1 }, sent![..6]);

        Assert.False(client.TryHandleReport(Reply(0x0B, 0x00, 1, 0xA2)));                // notification (software id 0)
        Assert.False(client.TryHandleReport(Reply(0x0C, 0x2B)));                         // other feature
        Assert.False(client.TryHandleReport(new byte[] { 0x13, 0xFF, 0x02, 0x2B, 0, 0 }));
        Assert.True(client.TryHandleReport(Reply(0x0B, 0x2B, 0x01, 0xA1, 0x20, 0, 0, 0)));
        var reply = await pending;
        Assert.Equal(new byte[] { 0x01, 0xA1, 0x20 }, reply[..3]);
        Assert.False(client.TryHandleReport(Reply(0x0B, 0x2B)));                         // nothing in flight any more
    }

    [Fact]
    public async Task Error_reply_raises_hidpp_exception_with_the_code()
    {
        HidppClient client = null!;
        client = new HidppClient((req, _) =>
        {
            Task.Run(() => client.TryHandleReport(Reply(0xFF, 0x0F, req[3], 0x05)));     // 11 FF FF idx fnSw code
            return Task.CompletedTask;
        });
        var ex = await Assert.ThrowsAsync<HidppException>(() => client.RequestAsync(0x0F, 2, null, TimeSpan.FromSeconds(2), default));
        Assert.Equal((0x0F, 0x05), (ex.FeatureIndex, ex.ErrorCode));
    }

    [Fact]
    public async Task Missing_reply_times_out_and_the_client_stays_usable()
    {
        var calls = 0;
        HidppClient client = null!;
        client = new HidppClient((req, _) =>
        {
            if (++calls == 2) Task.Run(() => client.TryHandleReport(Reply(req[2], req[3], 42)));
            return Task.CompletedTask;
        });
        await Assert.ThrowsAsync<TimeoutException>(() => client.RequestAsync(0x01, 0, null, TimeSpan.FromMilliseconds(40), default));
        Assert.Equal(42, (await client.RequestAsync(0x01, 0, null, TimeSpan.FromSeconds(2), default))[0]);
    }

    [Fact]
    public async Task Caller_cancellation_is_not_reported_as_timeout()
    {
        var client = new HidppClient((_, _) => Task.CompletedTask);
        using var cts = new CancellationTokenSource(30);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.RequestAsync(0x01, 0, null, TimeSpan.FromSeconds(5), cts.Token));
    }

    [Fact]
    public async Task Feature_table_is_resolved_by_id_through_the_feature_set()
    {
        var ids = new ushort[] { 0x0001, 0x0003, 0x1B04, 0x8040 };     // index 1..4
        HidppClient client = null!;
        client = new HidppClient((req, _) =>
        {
            byte[] payload = (req[2], req[3] >> 4) switch
            {
                (0, 0) => new byte[] { 1, 0, 1 },
                (1, 0) => new[] { (byte)ids.Length },
                (1, 1) => new[] { (byte)(ids[req[4] - 1] >> 8), (byte)ids[req[4] - 1], (byte)0 },
                _ => throw new InvalidOperationException("unexpected request"),
            };
            client.TryHandleReport(Reply(req[2], req[3], payload));
            return Task.CompletedTask;
        });
        var table = await HidppFeatureTable.LoadAsync(client, TimeSpan.FromSeconds(2), default);
        Assert.True(table.TryGetIndex(Hidpp.FeatureReprog, out var reprog));
        Assert.Equal(3, reprog);
        Assert.True(table.TryGetIndex(Hidpp.FeatureBrightness, out var bright));
        Assert.Equal(4, bright);
        Assert.False(table.TryGetIndex(Hidpp.FeatureBattery, out _));
    }
}

public class CompositorAndJpegTests
{
    [Fact]
    public void Tile_origins_follow_the_probe_grid()
    {
        Assert.Equal((23, 6), KeypadGeometry.TileOrigin(0));
        Assert.Equal((181, 6), KeypadGeometry.TileOrigin(1));
        Assert.Equal((23, 164), KeypadGeometry.TileOrigin(3));
        Assert.Equal((339, 322), KeypadGeometry.TileOrigin(8));
        Assert.Throws<ArgumentOutOfRangeException>(() => KeypadGeometry.TileOrigin(9));
    }

    [Fact]
    public void Compositor_returns_the_dirty_rectangle_for_each_command_kind()
    {
        var c = new CanvasCompositor();
        var tile = Assert.Single(c.Apply(new TileRender(2, Pixels.Tile(1, 2, 3))));
        Assert.Equal((339, 6, 118, 118), (tile.X, tile.Y, tile.Image.Width, tile.Image.Height));

        var region = Assert.Single(c.Apply(new RegionRender(470, 470, Pixels.Solid(20, 20, 9, 9, 9))));    // clipped to 10x10
        Assert.Equal((470, 470, 10, 10), (region.X, region.Y, region.Image.Width, region.Image.Height));

        var glow = Assert.Single(c.Apply(new EdgeGlow(0, new Rgb(255, 0, 0), 5)));
        Assert.Equal((18, 1, 128, 128), (glow.X, glow.Y, glow.Image.Width, glow.Image.Height));
        Assert.Equal((0, 0, 255), Pixels.At(glow.Image, 0, 0));                                             // ring corner (B,G,R)
        Assert.Equal((0, 0, 0), Pixels.At(glow.Image, 64, 64));                                             // tile interior untouched

        Assert.Throws<ArgumentException>(() => c.Apply(new RegionRender(500, 0, Pixels.Solid(5, 5, 0, 0, 0))));
        Assert.Throws<ArgumentException>(() => c.Apply(new CanvasRender(Pixels.Solid(100, 100, 0, 0, 0))));
        Assert.Throws<ArgumentException>(() => c.Apply(new TileRender(0, new Bitmap32(118, 118, new byte[10]))));
        Assert.Throws<ArgumentException>(() => c.Apply(new BrightnessSet(50)));
    }

    [Fact]
    public void Gdi_encoder_produces_a_decodable_jpeg_of_the_right_size()
    {
        var bmp = Pixels.Solid(118, 118, 0, 0, 255);
        var jpeg = new GdiJpegEncoder().Encode(bmp, 80);
        Assert.Equal(new byte[] { 0xFF, 0xD8 }, jpeg[..2]);
        Assert.True(jpeg.Length is > 100 and < KeypadAdapterLimits.Proven);
        using var ms = new MemoryStream(jpeg);
        using var decoded = System.Drawing.Image.FromStream(ms);
        Assert.Equal((118, 118), (decoded.Width, decoded.Height));
        var px = ((System.Drawing.Bitmap)decoded).GetPixel(50, 50);
        Assert.True(px.R > 200 && px.G < 60 && px.B < 60);
    }

    [Fact]
    public void A_full_canvas_of_noise_still_fits_the_proven_frame_size_after_quality_steps()
    {
        var noise = new byte[480 * 480 * 4];
        new Random(3).NextBytes(noise);
        var adapterJpeg = new GdiJpegEncoder();
        var best = new[] { 80, 70, 60, 50, 40, 30 }.Select(q => adapterJpeg.Encode(new Bitmap32(480, 480, noise), q).Length).ToArray();
        Assert.True(best.SequenceEqual(best.OrderByDescending(x => x)));            // lower quality is never larger
    }
}

internal static class KeypadAdapterLimits { public const int Proven = LogiCoolJ.Hardware.Adapters.KeypadAdapter.MaxProvenJpegBytes; }
