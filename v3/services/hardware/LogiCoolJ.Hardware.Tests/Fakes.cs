using System.Threading.Channels;
using LogiCoolJ.Contracts.Hardware;
using LogiCoolJ.Hardware.Hid;
using LogiCoolJ.Hardware.Protocol;
using LogiCoolJ.Hardware.Render;

namespace LogiCoolJ.Hardware.Tests;

internal static class Wait
{
    public static async Task Until(Func<bool> condition, int timeoutMs = 3000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition())
        {
            if (Environment.TickCount64 > deadline) throw new TimeoutException("Condition not met in time.");
            await Task.Delay(5);
        }
    }
}

internal static class Pixels
{
    public static Bitmap32 Solid(int w, int h, byte b, byte g, byte r)
    {
        var data = new byte[w * h * 4];
        for (var i = 0; i < data.Length; i += 4) { data[i] = b; data[i + 1] = g; data[i + 2] = r; data[i + 3] = 255; }
        return new Bitmap32(w, h, data);
    }
    public static Bitmap32 Tile(byte b, byte g, byte r) => Solid(118, 118, b, g, r);
    public static (byte B, byte G, byte R) At(Bitmap32 bmp, int x, int y)
    {
        var o = (y * bmp.Width + x) * 4;
        return (bmp.Bgra[o], bmp.Bgra[o + 1], bmp.Bgra[o + 2]);
    }
}

internal sealed class StubJpeg : IJpegEncoder
{
    public int Size = 5000;
    public readonly List<int> Qualities = new();
    public byte[] Encode(Bitmap32 image, int quality)
    {
        Qualities.Add(quality);
        var data = new byte[Size];
        new Random(7).NextBytes(data);
        data[0] = 0xFF; data[1] = 0xD8;
        return data;
    }
}

/// <summary>Synthetic HID collection: scripted input channel, recorded writes, optional write hook that plays device firmware.</summary>
internal sealed class FakeCollection : IHidCollection
{
    private readonly Channel<byte[]> _input = Channel.CreateUnbounded<byte[]>();
    public HidCollectionInfo Info { get; }
    public readonly List<byte[]> Writes = new();
    public Action<byte[]>? OnWrite;
    public bool Disposed;
    public bool Broken;
    public HidAccess Access;
    public FakeCollection(HidCollectionInfo info) => Info = info;

    public void Push(byte[] report) => _input.Writer.TryWrite(report);
    public void Break() { Broken = true; _input.Writer.TryComplete(new IOException("device removed")); }

    public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct)
    {
        try
        {
            var report = await _input.Reader.ReadAsync(ct).ConfigureAwait(false);
            var n = Math.Min(report.Length, buffer.Length);
            report.AsMemory(0, n).CopyTo(buffer);
            return n;
        }
        catch (ChannelClosedException ex) { throw new IOException("device removed", ex); }
    }

    public ValueTask WriteAsync(ReadOnlyMemory<byte> report, CancellationToken ct)
    {
        if (Broken) throw new IOException("device removed");
        var copy = report.ToArray();
        lock (Writes) Writes.Add(copy);
        OnWrite?.Invoke(copy);
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync() { Disposed = true; _input.Writer.TryComplete(); return ValueTask.CompletedTask; }

    public byte[][] WriteSnapshot() { lock (Writes) return Writes.ToArray(); }
}

internal abstract class FakeDevice
{
    public readonly List<FakeCollection> Collections = new();
    public bool Attached = true;
    public bool Locked;       // simulates another process holding the exclusive collection
    public FakeCollection? Find(int col) => Collections.FirstOrDefault(c => c.Info.CollectionNumber == col && !c.Disposed);
}

internal sealed class FakeHidProvider : IHidProvider
{
    public readonly List<(FakeDevice Device, List<HidCollectionInfo> Infos)> Devices = new();
    public readonly List<FakeCollection> Opened = new();

    public void Add(FakeDevice device, params HidCollectionInfo[] infos) => Devices.Add((device, infos.ToList()));

    public IReadOnlyList<HidCollectionInfo> Enumerate() =>
        Devices.Where(d => d.Device.Attached).SelectMany(d => d.Infos).ToList();

    public IHidCollection Open(HidCollectionInfo info, HidAccess access)
    {
        var (device, _) = Devices.First(d => d.Infos.Contains(info));
        if (!device.Attached) throw new IOException("not attached");
        if (access == HidAccess.WriteExclusive && device.Locked) throw new IOException("sharing violation");
        var c = new FakeCollection(info) { Access = access };
        device.Collections.Add(c);
        Opened.Add(c);
        WireUp(device, c);
        return c;
    }

    private static void WireUp(FakeDevice device, FakeCollection c)
    {
        if (device is FakeKeypad k) k.Wire(c);
        else if (device is FakeDialpad d) d.Wire(c);
        else if (device is FakeMouse m) m.Wire(c);
    }
}

/// <summary>Answers HID++ 2.0 traffic from a table of features and records state, like firmware would.</summary>
internal abstract class HidppFake : FakeDevice
{
    public abstract ushort[] FeatureIds { get; }          // index i+1 -> id
    public readonly Dictionary<ushort, (byte Flags, ushort Remap, byte Flags2)> Cids = new();
    public readonly List<string> Log = new();
    public bool Silent;                                   // never answer HID++
    public Func<byte[], bool>? Intercept;                 // runs first on every HID++ request; may throw IOException (device vanished)

    protected byte IndexOf(ushort id) => (byte)(Array.IndexOf(FeatureIds, id) + 1);

    protected void Answer(FakeCollection c, byte[] request, byte[] reply)
    {
        var report = new byte[request.Length];
        report[0] = 0x11; report[1] = 0xFF; report[2] = request[2]; report[3] = request[3];
        reply.CopyTo(report, 4);
        c.Push(report);
    }

    protected bool HandleCommon(FakeCollection c, byte[] req)
    {
        if (req[0] != 0x11 || Silent) return false;
        if (Intercept?.Invoke(req) == true) return true;
        var feature = req[2];
        var fn = req[3] >> 4;
        if (feature == 0 && fn == 0) { Answer(c, req, new byte[] { 1, 0, 1 }); return true; }          // IRoot: FeatureSet at index 1
        if (feature == 1 && fn == 0) { Answer(c, req, new[] { (byte)FeatureIds.Length }); return true; } // FeatureSet.getCount
        if (feature == 1 && fn == 1)
        {
            var id = FeatureIds[req[4] - 1];
            Answer(c, req, new byte[] { (byte)(id >> 8), (byte)id, 0 });
            return true;
        }
        if (feature == IndexOf(Hidpp.FeatureReprog))
        {
            var cid = (ushort)((req[4] << 8) | req[5]);
            if (fn == Hidpp.ReprogGetCidReporting)
            {
                var s = Cids.TryGetValue(cid, out var v) ? v : (Flags: (byte)0x00, Remap: (ushort)0, Flags2: (byte)0);
                Answer(c, req, new[] { req[4], req[5], s.Flags, (byte)(s.Remap >> 8), (byte)s.Remap, s.Flags2 });
                return true;
            }
            if (fn == Hidpp.ReprogSetCidReporting)
            {
                Cids[cid] = (req[6], (ushort)((req[7] << 8) | req[8]), req[9]);
                Log.Add($"set cid {cid:X4} flags {req[6]:X2}");
                Answer(c, req, req.AsSpan(4, 6).ToArray());
                return true;
            }
        }
        return false;
    }
}

internal sealed class FakeKeypad : HidppFake
{
    public override ushort[] FeatureIds { get; } = { 0x0001, 0x1B04, 0x8040 };
    public int Brightness = 75;
    public readonly List<int> BrightnessSets = new();
    public readonly List<byte[]> LcdPackets = new();
    public bool AckLcd = true;
    public int Commits;

    public static HidCollectionInfo[] Infos(string tag = "k") => new[]
    {
        new HidCollectionInfo("fake://" + tag + "/col01", 0x046D, 0xC354, 1, 0xFF43, 0x1A02, 20, 20),
        new HidCollectionInfo("fake://" + tag + "/col02", 0x046D, 0xC354, 2, 0xFF43, 0x1A08, 32, 0),
        new HidCollectionInfo("fake://" + tag + "/col03", 0x046D, 0xC354, 3, 0xFF43, 0x1A10, 0, 4095),
    };

    public void Wire(FakeCollection c)
    {
        switch (c.Info.CollectionNumber)
        {
            case 1:
                c.OnWrite = req =>
                {
                    if (HandleCommon(c, req) || Silent) return;
                    if (req[2] == IndexOf(Hidpp.FeatureBrightness))
                    {
                        var fn = req[3] >> 4;
                        if (fn == Hidpp.BrightnessGet) Answer(c, req, new[] { (byte)Brightness });
                        if (fn == Hidpp.BrightnessSet) { Brightness = req[5]; BrightnessSets.Add(req[5]); Answer(c, req, new[] { (byte)0, (byte)Brightness }); }
                    }
                };
                break;
            case 3:
                c.OnWrite = packet =>
                {
                    lock (LcdPackets) LcdPackets.Add(packet);
                    if ((packet[4] & 0x40) != 0)
                    {
                        Commits++;
                        if (AckLcd) Find(2)?.Push(Ack());
                    }
                };
                break;
        }
    }

    public static byte[] Ack() { var r = new byte[32]; r[0] = 0x13; r[1] = 0xFF; r[2] = 0x02; r[3] = 0x2B; r[6] = 0x01; return r; }

    public void PressPage(params ushort[] cids)
    {
        var r = new byte[20]; r[0] = 0x11; r[1] = 0xFF; r[2] = IndexOf(Hidpp.FeatureReprog); r[3] = 0x00;
        var o = 4; foreach (var cid in cids) { r[o++] = (byte)(cid >> 8); r[o++] = (byte)cid; }
        Find(1)!.Push(r);
    }

    public void HoldKeys(params int[] keys)
    {
        var r = new byte[32]; r[0] = 0x13; r[1] = 0xFF; r[2] = 0x02; r[3] = 0x00; r[5] = 1;
        var o = 6; foreach (var k in keys) r[o++] = (byte)(k + 1);
        Find(2)!.Push(r);
    }

    public void Unplug() { Attached = false; foreach (var c in Collections.ToList()) c.Break(); }
}

internal sealed class FakeDialpad : HidppFake
{
    public override ushort[] FeatureIds { get; } = { 0x0001, 0x1004, 0x1B04, 0x4610 };
    public readonly Dictionary<byte, byte> EncoderReporting = new();
    public byte BatteryPercent = 87, BatteryStatus;

    public static HidCollectionInfo[] Infos(string tag = "d") => new[]
    {
        new HidCollectionInfo("fake://" + tag + "/col01", 0x046D, 0xBC00, 1, 0x0001, 0x0002, 8, 0),
        new HidCollectionInfo("fake://" + tag + "/col02", 0x046D, 0xBC00, 2, 0xFF43, 0x0202, 20, 20),
    };

    public void Wire(FakeCollection c)
    {
        if (c.Info.CollectionNumber != 2) return;
        c.OnWrite = req =>
        {
            if (HandleCommon(c, req) || Silent) return;
            var feature = req[2];
            var fn = req[3] >> 4;
            if (feature == IndexOf(Hidpp.FeatureBattery) && fn == Hidpp.BatteryGetStatus) Answer(c, req, new[] { BatteryPercent, (byte)4, BatteryStatus });
            else if (feature == IndexOf(Hidpp.FeatureDialpadEncoder) && fn == Hidpp.EncoderSetReporting)
            {
                EncoderReporting[req[4]] = req[5];
                Log.Add($"encoder {req[4]} -> {req[5]}");
                Answer(c, req, new[] { req[4], req[5] });
            }
        };
    }

    public void Encoder(byte encoder, sbyte raw)
    {
        var r = new byte[20]; r[0] = 0x11; r[1] = 0xFF; r[2] = IndexOf(Hidpp.FeatureDialpadEncoder); r[4] = encoder; r[5] = unchecked((byte)raw);
        Find(2)!.Push(r);
    }

    public void HoldButtons(params ushort[] cids)
    {
        var r = new byte[20]; r[0] = 0x11; r[1] = 0xFF; r[2] = IndexOf(Hidpp.FeatureReprog);
        var o = 4; foreach (var cid in cids) { r[o++] = (byte)(cid >> 8); r[o++] = (byte)cid; }
        Find(2)!.Push(r);
    }
}

/// <summary>A Bluetooth mouse with REPROG_CONTROLS_V4 only (Lift-like), for the control release service.</summary>
internal sealed class FakeMouse : HidppFake
{
    public override ushort[] FeatureIds { get; } = { 0x0001, 0x1B04, 0x2130 };
    /// <summary>LOWRES_WHEEL reporting byte (bit0 = diverted to HID++).</summary>
    public byte Wheel;
    /// <summary>getCidInfo additional flags per control (bit0 = raw XY capable).</summary>
    public readonly Dictionary<ushort, byte> Addl = new();
    public static HidCollectionInfo[] Infos(string tag = "m", ushort pid = 0xB031) => new[]
    {
        new HidCollectionInfo("fake://" + tag + "/col01", 0x046D, pid, 1, 0x0001, 0x0002, 8, 0),
        new HidCollectionInfo("fake://" + tag + "/col02", 0x046D, pid, 2, 0xFF43, 0x0202, 20, 20),
    };
    /// <summary>A diverted-buttons notification: these controls are now held (none = all released).</summary>
    public void Hold(params ushort[] cids)
    {
        var r = new byte[20]; r[0] = 0x11; r[1] = 0xFF; r[2] = IndexOf(Hidpp.FeatureReprog); r[3] = 0x00;
        var o = 4; foreach (var cid in cids) { r[o++] = (byte)(cid >> 8); r[o++] = (byte)cid; }
        foreach (var c in Collections.Where(c => !c.Disposed && c.Info.CollectionNumber == 2).ToList()) c.Push((byte[])r.Clone()); // every reader gets the notification
    }
    public void Wire(FakeCollection c)
    {
        if (c.Info.CollectionNumber != 2) return;
        c.OnWrite = req =>
        {
            if (HandleCommon(c, req) || Silent) return;
            if (req[2] == IndexOf(Hidpp.FeatureLowResWheel))
            {
                var wf = req[3] >> 4;
                if (wf == 1) { Wheel = req[4]; Log.Add($"set wheel {Wheel:X2}"); }
                Answer(c, req, new[] { Wheel });
                return;
            }
            // REPROG_CONTROLS_V4 getCount (fn 0) / getCidInfo (fn 1): every control in Cids is divertable (flags 0x20).
            if (req[2] == IndexOf(Hidpp.FeatureReprog))
            {
                var fn = req[3] >> 4;
                var list = Cids.Keys.OrderBy(k => k).ToList();
                if (fn == 0) Answer(c, req, new[] { (byte)list.Count });
                else if (fn == 1) { var cid = list[req[4]]; Answer(c, req, new byte[] { (byte)(cid >> 8), (byte)cid, 0, 0, 0x20, 0, 0, 0, Addl.TryGetValue(cid, out var ad) ? ad : (byte)0 }); }
            }
        };
    }
    public void Unplug() { Attached = false; foreach (var col in Collections.ToList()) col.Break(); }
}

/// <summary>A Logitech receiver-style interface that is not a Creative Console device.</summary>
internal sealed class FakeOtherLogitech : FakeDevice
{
    public static HidCollectionInfo[] Infos() => new[] { new HidCollectionInfo(@"\?\hid#secret-path-1234", 0x046D, 0xC52B, 1, 0xFF00, 0x0001, 20, 20) };
}
