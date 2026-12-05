using System.Text.Json;
using LogiCoolJ.Contracts.Hardware;
using LogiCoolJ.Hardware.Time;
using Xunit;

namespace LogiCoolJ.Hardware.Tests;

public class DiscoveryTests
{
    private static (DirectHardwareService Svc, FakeKeypad Keypad, FakeDialpad Dialpad, FakeHidProvider Provider, List<string> Logitech) Make(bool allow = false)
    {
        var provider = new FakeHidProvider();
        var keypad = new FakeKeypad(); var dialpad = new FakeDialpad();
        provider.Add(keypad, FakeKeypad.Infos());
        provider.Add(dialpad, FakeDialpad.Infos());
        provider.Add(new FakeOtherLogitech(), FakeOtherLogitech.Infos());
        var logitech = new List<string> { "logioptionsplus" };
        var svc = new DirectHardwareService(provider, SystemClock.Instance, jpeg: new StubJpeg(),
            discoveryInterval: TimeSpan.FromHours(1), processProbe: () => logitech.ToArray(), allowClaimWhileLogitech: allow);
        return (svc, keypad, dialpad, provider, logitech);
    }

    [Fact]
    public async Task DiscoverNow_claims_when_started_with_zero_claims_after_logitech_went_away()
    {
        var (svc, _, _, _, logitech) = Make();
        await svc.StartAsync(default);
        Assert.All(svc.Devices, d => Assert.NotEqual(ConnectionState.Claimed, d.State)); // "not claiming without take-over"
        logitech.Clear();
        await svc.DiscoverNowAsync(default);
        Assert.Equal(2, svc.Devices.Count(d => d.State == ConnectionState.Claimed));
        await svc.DisposeAsync();
    }

    [Fact]
    public async Task DiscoverNow_starts_the_service_when_it_is_not_started()
    {
        var (svc, _, _, _, logitech) = Make();
        logitech.Clear();
        await svc.DiscoverNowAsync(default);
        Assert.Equal(2, svc.Devices.Count(d => d.State == ConnectionState.Claimed));
        await svc.DisposeAsync();
    }

    [Fact]
    public async Task Report_names_interfaces_matches_and_rejections_without_paths_or_serials()
    {
        var (svc, keypad, _, _, logitech) = Make();
        logitech.Clear();
        keypad.Locked = true; // another process holds the LCD collection
        await svc.StartAsync(default);
        var rep = svc.DescribeDiscovery(logitech);

        Assert.Equal(6, rep.InterfacesDiscovered.Count);
        Assert.Contains(rep.InterfacesMatched, i => i.Role == "keypad.col03-lcd" && i.Pid == "C354" && i.Usage == "FF43:1A10");
        Assert.Contains(rep.InterfacesMatched, i => i.Role == "dialpad.hidpp");
        Assert.Contains(rep.Rejected, r => r.Reason == "not a Creative Console PID" && r.Pid == "C52B");
        Assert.Contains(rep.Rejected, r => r.Adapter == "keypad" && r.Reason.Contains("already open/held") && r.Reason.Contains("sharing violation"));
        Assert.True(rep.OptionsPlusMayHoldDevices);
        Assert.Equal(1, rep.DevicesClaimed);
        Assert.Equal(2, rep.Slots.Count);
        Assert.Contains(rep.Slots, s => s.Id == "keypad-1" && s.State == "faulted");

        var json = JsonSerializer.Serialize(rep);
        Assert.DoesNotContain("fake://", json);
        Assert.DoesNotContain("secret-path", json);
        Assert.DoesNotContain("hid#", json, StringComparison.OrdinalIgnoreCase);
        await svc.DisposeAsync();
    }

    [Fact]
    public async Task Report_lists_absent_slots()
    {
        var (svc, keypad, dialpad, _, logitech) = Make();
        logitech.Clear();
        keypad.Attached = false; dialpad.Attached = false;
        await svc.StartAsync(default);
        var rep = svc.DescribeDiscovery(logitech);
        Assert.Equal(0, rep.DevicesClaimed);
        Assert.All(rep.Slots, s => Assert.Equal("absent", s.State));
        Assert.False(rep.OptionsPlusMayHoldDevices);
        await svc.DisposeAsync();
    }
}
