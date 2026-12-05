using LogiCoolJ.Contracts.Input;
using LogiCoolJ.Hardware.Adapters;
using LogiCoolJ.Input;
using Xunit;

namespace LogiCoolJ.Hardware.Tests;

public class KeysEditorTests
{
    private static (FakeHidProvider P, FakeMouse Keys, FakeMouse Lift) Devices()
    {
        var p = new FakeHidProvider();
        var keys = new FakeMouse();
        keys.Cids[0x00C7] = (0x00, 0, 0); keys.Cids[0x00C8] = (0x00, 0, 0); keys.Cids[0x1234] = (0x00, 0, 0);
        p.Add(keys, FakeMouse.Infos("k", 0xB35B));
        var lift = new FakeMouse();
        lift.Cids[0x0053] = (0x00, 0, 0); lift.Cids[0x0056] = (0x00, 0, 0);
        lift.Addl[0x0053] = 0x01;
        p.Add(lift, FakeMouse.Infos("m", 0xB031));
        return (p, keys, lift);
    }

    [Fact]
    public async Task Inventory_reads_names_and_capabilities_and_writes_nothing()
    {
        var (p, keys, lift) = Devices();
        var r = await new HidppControlInventory(p).ReadAsync(new ushort[] { 0xB35B, 0xB031 }, default);
        var k = r.Single(d => d.ProductId == 0xB35B);
        Assert.True(k.Connected);
        Assert.Equal("Brightness down", k.Controls.Single(c => c.Cid == 0x00C7).Name);
        Assert.Equal("Control 0x1234", k.Controls.Single(c => c.Cid == 0x1234).Name);
        Assert.All(k.Controls, c => Assert.True(c.Divertable));
        var l = r.Single(d => d.ProductId == 0xB031);
        Assert.True(l.Controls.Single(c => c.Cid == 0x0053).RawXyCapable);
        Assert.False(l.Controls.Single(c => c.Cid == 0x0056).RawXyCapable);
        Assert.Empty(keys.Log); Assert.Empty(lift.Log); // no setCidReporting or any other write was logged
    }

    [Fact]
    public async Task Absent_device_is_reported_not_connected()
    {
        var r = await new HidppControlInventory(new FakeHidProvider()).ReadAsync(new ushort[] { 0xB35B }, default);
        Assert.False(r.Single().Connected);
        Assert.Empty(r.Single().Controls);
    }

    [Fact]
    public async Task Live_controls_merge_with_profile_and_absent_device_keeps_profile_controls()
    {
        var (p, _, _) = Devices();
        var profile = new InputProfile
        {
            DeviceGestures = new[]
            {
                new DeviceGestureDefinition { Id = "bright", ProductId = "B35B", Control = "00C8", Click = new GestureSlot("input.keys", new Dictionary<string, string> { ["keys"] = "Ctrl+B" }) },
                new DeviceGestureDefinition { Id = "gone", ProductId = "B031", Control = "00AA", Click = new GestureSlot("x") },
            },
        };
        var views = await new InputControlsService(new HidppControlInventory(p)).GetAsync(profile);
        var kb = views.Single(v => v.Kind == "keyboard");
        Assert.True(kb.Connected);
        Assert.Equal("bright", kb.Controls.Single(c => c.Cid == "00C8").Assignment!.Id);
        Assert.Null(kb.Controls.Single(c => c.Cid == "00C7").Assignment);
        var mouse = views.Single(v => v.Kind == "mouse");
        Assert.Contains(mouse.Controls, c => c.Cid == "00AA" && !c.Live && c.Assignment != null); // in input.json, not reported by the device

        var offline = InputControlsService.Merge(Array.Empty<DeviceControls>(), profile);
        Assert.All(offline, v => Assert.False(v.Connected));
        Assert.Single(offline.Single(v => v.Kind == "keyboard").Controls);
    }

    private static InputProfile KeyProfile(string cid, string keys) => new()
    {
        DeviceGestures = new[]
        {
            new DeviceGestureDefinition { Id = "k-" + cid, ProductId = "B35B", Control = cid, OnlyWhenLogitechClosed = false,
                Click = new GestureSlot("input.keys", new Dictionary<string, string> { ["keys"] = keys }) },
        },
    };

    [Fact]
    public async Task Keyboard_cid_goes_listener_to_recognizer_to_action_and_is_claimed_without_raw_xy()
    {
        var (p, keys, _) = Devices();
        keys.Cids[0x00C8] = (0x00, 0, 0);
        var profile = KeyProfile("00C8", "Ctrl+B");
        var fired = new List<TriggeredAction>();
        await using var rt = new DeviceGestureRuntime(p, () => profile, a => { lock (fired) fired.Add(a); return Task.CompletedTask; }, (_, _) => { }, () => false,
            TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(50));
        await rt.RebuildAsync();
        await rt.SetActiveAsync(true);
        await Wait.Until(() => (keys.Cids[0x00C8].Flags & 0x11) == 0x01); // diverted, no raw XY
        await Wait.Until(() => keys.Find(2) != null && rt.Listener!.Running);
        await Task.Delay(300); // listener finishes its feature lookup
        keys.Hold(0x00C8);
        keys.Hold();
        await Wait.Until(() => { lock (fired) return fired.Count == 1; });
        Assert.Equal("input.keys", fired[0].ActionId);
        Assert.Equal("Ctrl+B", fired[0].Arguments!["keys"]);
        await rt.SetActiveAsync(false);
        Assert.Equal(0x00, keys.Cids[0x00C8].Flags & 0x11); // put back
    }

    [Fact]
    public async Task Rebuild_replaces_the_claim_service_and_routes_the_new_control()
    {
        var (p, keys, _) = Devices();
        var profile = KeyProfile("00C8", "Ctrl+B");
        await using var rt = new DeviceGestureRuntime(p, () => profile, _ => Task.CompletedTask, (_, _) => { }, () => false, TimeSpan.FromMilliseconds(50));
        await rt.RebuildAsync();
        await rt.SetActiveAsync(true);
        var first = rt.Claim;
        await Wait.Until(() => (keys.Cids[0x00C8].Flags & 0x01) != 0);
        profile = KeyProfile("00C7", "Ctrl+C"); // as if the editor saved a different key
        await rt.RebuildAsync();
        Assert.NotSame(first, rt.Claim);
        Assert.Equal(0x00, keys.Cids[0x00C8].Flags & 0x01); // old control handed back
        await Wait.Until(() => (keys.Cids[0x00C7].Flags & 0x01) != 0);
        profile = new InputProfile();
        await rt.RebuildAsync();
        Assert.Null(rt.Claim);
        Assert.Equal(0x00, keys.Cids[0x00C7].Flags & 0x01);
    }

    [Fact]
    public async Task Control_owned_by_logitech_is_not_acted_on_while_options_runs()
    {
        var (p, keys, _) = Devices();
        var profile = KeyProfile("00C8", "Ctrl+B");
        profile = profile with { DeviceGestures = profile.DeviceGestures.Select(d => d with { OnlyWhenLogitechClosed = true }).ToList() };
        var fired = 0;
        await using var rt = new DeviceGestureRuntime(p, () => profile, _ => { Interlocked.Increment(ref fired); return Task.CompletedTask; }, (_, _) => { }, () => true,
            TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(50));
        await rt.RebuildAsync();
        await rt.SetActiveAsync(true);
        await Task.Delay(400);
        Assert.Equal(0x00, keys.Cids[0x00C8].Flags & 0x01); // not claimed while Options+ runs
        keys.Hold(0x00C8); keys.Hold();
        await Task.Delay(200);
        Assert.Equal(0, fired);
    }
}
