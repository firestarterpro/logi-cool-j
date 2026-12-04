using LogiCoolJ.Hardware.Adapters;
using Xunit;

namespace LogiCoolJ.Hardware.Tests;

public class ControlClaimTests
{
    private static (FakeMouse M, ControlClaimService S) Make(byte initialFlags)
    {
        var p = new FakeHidProvider();
        var m = new FakeMouse();
        m.Cids[0x0053] = (initialFlags, 0x0053, 0);
        m.Cids[0x0056] = (0x01, 0x0056, 0);
        p.Add(m, FakeMouse.Infos());
        return (m, new ControlClaimService(p, new[] { new ReleasedControl(0xB031, 0x0053) }, (_, _) => { }, TimeSpan.FromMilliseconds(50)));
    }

    [Fact]
    public async Task Native_control_is_routed_then_returned_to_native()
    {
        var (m, s) = Make(0x00); // Options+ stopped: Back is native
        await s.SetActiveAsync(true);
        await Wait.Until(() => (m.Cids[0x0053].Flags & 0x11) == 0x11);
        Assert.Equal(0x01, m.Cids[0x0056].Flags); // other controls untouched
        await s.SetActiveAsync(false);
        Assert.Equal(0x00, m.Cids[0x0053].Flags & 0x11);
    }

    [Fact]
    public async Task Already_routed_by_options_plus_is_left_alone()
    {
        var (m, s) = Make(0x11); // Options+ "Gestures": divert + raw XY
        await s.CheckAsync();
        Assert.DoesNotContain(m.Log, l => l.StartsWith("set cid"));
        Assert.Equal(0, s.ClaimedCount);
        await s.SetActiveAsync(false);
        Assert.Equal(0x11, m.Cids[0x0053].Flags & 0x11);
    }

    [Fact]
    public async Task Reconnect_resets_are_routed_again_and_the_first_original_is_restored()
    {
        var (m, s) = Make(0x00);
        await s.SetActiveAsync(true);
        await Wait.Until(() => (m.Cids[0x0053].Flags & 0x11) == 0x11);
        m.Unplug();
        await Task.Delay(120);
        m.Attached = true;
        m.Cids[0x0053] = (0x00, 0x0053, 0); // non-persistent setting lost on reconnect
        await Wait.Until(() => (m.Cids[0x0053].Flags & 0x11) == 0x11, 5000);
        await s.SetActiveAsync(false);
        Assert.Equal(0x00, m.Cids[0x0053].Flags & 0x11);
    }

    [Fact]
    public async Task Diverted_without_raw_xy_gets_raw_xy_and_is_put_back_exactly()
    {
        var (m, s) = Make(0x01); // Options+ plain assignment: diverted, no raw XY
        await s.CheckAsync();
        Assert.Equal(0x11, m.Cids[0x0053].Flags & 0x11);
        await s.SetActiveAsync(true);
        await s.SetActiveAsync(false);
        Assert.Equal(0x01, m.Cids[0x0053].Flags & 0x11);
    }
}
