using LogiCoolJ.Hardware.Adapters;
using Xunit;

namespace LogiCoolJ.Hardware.Tests;

public class DivertedListenerTests
{
    private static byte[] Event(byte featureIndex, int ev, params byte[] data)
    {
        var r = new byte[20]; r[0] = 0x11; r[1] = 0xFF; r[2] = featureIndex; r[3] = (byte)(ev << 4); data.CopyTo(r, 4); return r;
    }

    [Fact]
    public async Task Reads_held_and_raw_xy_without_writing_settings()
    {
        var p = new FakeHidProvider();
        var m = new FakeMouse();
        m.Cids[0x0053] = (0x11, 0x0053, 0);
        p.Add(m, FakeMouse.Infos());
        var held = new List<HashSet<ushort>>(); var xy = new List<(int, int)>();
        var l = new HidppDivertedListener(p, new ushort[] { 0xB031 }, (_, _) => { }, TimeSpan.FromMilliseconds(50));
        l.Held += (_, h) => { lock (held) held.Add(h.ToHashSet()); };
        l.RawXY += (_, dx, dy) => { lock (xy) xy.Add((dx, dy)); };
        l.Start();
        await Wait.Until(() => m.Collections.Any(c => !c.Disposed) && m.Collections.First(c => !c.Disposed).WriteSnapshot().Length >= 3);
        await Task.Delay(100);
        var col = m.Collections.First(c => !c.Disposed && c.Info.CollectionNumber == 2);
        const byte reprogIndex = 2; // FeatureIds { 0x0001, 0x1B04 } -> 0x1B04 at index 2
        col.Push(Event(reprogIndex, 0, 0x00, 0x53));
        col.Push(Event(reprogIndex, 1, 0x01, 0x90, 0xFF, 0xF6)); // dx +400, dy -10
        col.Push(Event(reprogIndex, 0));
        await Wait.Until(() => { lock (held) return held.Count >= 2; });
        Assert.Contains((ushort)0x0053, held[0]);
        Assert.Empty(held[1]);
        Assert.Equal((400, -10), xy.Single());
        Assert.DoesNotContain(m.Log, s => s.StartsWith("set cid")); // listen-only: no setCidReporting
        Assert.Equal(0x11, m.Cids[0x0053].Flags);
        await l.StopAsync();
    }
}
