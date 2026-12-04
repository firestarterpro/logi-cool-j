using LogiCoolJ.Hardware.Adapters;
using Xunit;

namespace LogiCoolJ.Hardware.Tests;

public class ControlReleaseTests
{
    private static (FakeHidProvider P, FakeMouse M, ControlReleaseService S, List<string> Log) Make()
    {
        var p = new FakeHidProvider();
        var m = new FakeMouse();
        m.Cids[0x0053] = (0x01, 0x0053, 0x00); // diverted by "Options+"
        m.Cids[0x0052] = (0x11, 0x0052, 0x00); // diverted + raw XY, not configured
        p.Add(m, FakeMouse.Infos());
        var log = new List<string>();
        var s = new ControlReleaseService(p, new[] { new ReleasedControl(0xB031, 0x0053) }, (_, msg) => { lock (log) log.Add(msg); }, TimeSpan.FromMilliseconds(50));
        return (p, m, s, log);
    }

    [Fact]
    public async Task Releases_only_the_configured_control_and_hands_it_back()
    {
        var (_, m, s, _) = Make();
        await s.SetActiveAsync(true);
        await Wait.Until(() => (m.Cids[0x0053].Flags & 0x01) == 0);
        Assert.Equal(0x11, m.Cids[0x0052].Flags); // untouched
        await s.SetActiveAsync(false);
        Assert.Equal(0x01, m.Cids[0x0053].Flags & 0x01);
    }

    [Fact]
    public async Task Re_releases_when_logitech_diverts_again()
    {
        var (_, m, s, _) = Make();
        await s.SetActiveAsync(true);
        await Wait.Until(() => (m.Cids[0x0053].Flags & 0x01) == 0);
        m.Cids[0x0053] = (0x01, 0x0053, 0x00); // Options+ re-applies
        await Wait.Until(() => (m.Cids[0x0053].Flags & 0x01) == 0);
        await s.DisposeAsync();
    }

    [Fact]
    public async Task Missing_or_unplugged_device_is_tolerated_and_picked_up_on_return()
    {
        var (_, m, s, _) = Make();
        m.Unplug();
        await s.CheckAsync(); // no device: nothing happens, no throw
        m.Attached = true;
        await s.CheckAsync();
        Assert.Equal(0, m.Cids[0x0053].Flags & 0x01);
    }

    [Fact]
    public async Task Nothing_configured_does_nothing()
    {
        var p = new FakeHidProvider();
        var s = new ControlReleaseService(p, Array.Empty<ReleasedControl>(), (_, _) => { });
        await s.SetActiveAsync(true);
        Assert.False(s.Active);
        Assert.Empty(p.Opened);
    }
}
