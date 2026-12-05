using System.Text.Json;
using LogiCoolJ.Contracts.Hardware;
using LogiCoolJ.Contracts.Runtime;
using LogiCoolJ.Runtime.Hardware;
using LogiCoolJ.Hardware.Simulator;
using Xunit;

namespace LogiCoolJ.Runtime.Tests;

public class TakeoverTests
{
    /// <summary>Direct-like service: starts with nothing claimed; a discovery pass claims when <see cref="CanClaim"/> is set.</summary>
    private sealed class FakeDirect : IHardwareService, IDiscoverableHardware
    {
        public bool CanClaim;
        public int Passes, Starts;
        private DeviceStatus? _keypad;
        public IReadOnlyList<DeviceStatus> Devices => _keypad is null ? Array.Empty<DeviceStatus>() : new[] { _keypad };
        public DeviceCapabilities? GetCapabilities(string deviceId) => null;
        public event EventHandler<DeviceStatus>? DeviceStatusChanged;
        public event EventHandler<RawInputEvent>? RawInput { add { } remove { } }
        public event EventHandler<GestureEvent>? Gesture { add { } remove { } }
        private void Pass() { Passes++; if (CanClaim) { _keypad = new DeviceStatus(new DeviceIdentity("keypad-1", DeviceKind.Keypad, "USB HID", "Keypad"), ConnectionState.Claimed, null, null, DateTimeOffset.UtcNow, null); DeviceStatusChanged?.Invoke(this, _keypad); } }
        public Task StartAsync(CancellationToken ct) { Starts++; Pass(); return Task.CompletedTask; }
        public Task StopAsync(CancellationToken ct) { _keypad = null; return Task.CompletedTask; }
        public Task DiscoverNowAsync(CancellationToken ct) { Pass(); return Task.CompletedTask; }
        public HardwareDiscoveryReport DescribeDiscovery(IReadOnlyList<string> p) =>
            new(p, new[] { new HidInterfaceReport("C354", "FF43:1A02", 1, "keypad.col01-hidpp") }, Array.Empty<HidInterfaceReport>(),
                Array.Empty<HidRejectionReport>(), Array.Empty<SlotReport>(), Devices.Count(d => d.State == ConnectionState.Claimed), p.Count > 0);
        public Task<RenderResult> RenderAsync(RenderBatch batch, CancellationToken ct) => throw new NotSupportedException();
        public Task<RenderResult?> RepaintAsync(string deviceId, CancellationToken ct) => Task.FromResult<RenderResult?>(null);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static (TakeoverCoordinator Co, SwitchableHardware Hw, FakeDirect Direct, List<string> Procs, List<string> Log) Make(bool started = true, bool canClaim = true)
    {
        var direct = new FakeDirect { CanClaim = canClaim };
        var hw = new SwitchableHardware(direct, "direct");
        var procs = new List<string>();
        var log = new List<string>();
        var co = new TakeoverCoordinator(hw, () => procs.ToArray(), () => new FakeDirect(), () => false, (_, _) => Task.CompletedTask)
        { Record = (l, c, k, m) => log.Add(l + "|" + c + "|" + k + "|" + m) };
        return (co, hw, direct, procs, log);
    }

    [Fact]
    public async Task Direct_with_zero_claims_runs_a_claim_pass_instead_of_reporting_already()
    {
        var (co, hw, direct, _, log) = Make();
        Assert.Empty(hw.Devices);
        var r = await co.TakeOverAsync();
        Assert.True(r.Ok);
        Assert.Equal(1, direct.Passes);
        Assert.DoesNotContain("Already", r.Message);
        Assert.Equal(1, r.Discovery.DevicesClaimed);
        Assert.Contains(log, l => l.StartsWith("Info|hardware|hardware.takeover|"));
    }

    [Fact]
    public async Task Zero_claims_after_the_pass_gives_ok_false_with_a_message_and_a_warning_entry()
    {
        var (co, _, direct, _, log) = Make(canClaim: false);
        var r = await co.TakeOverAsync();
        Assert.False(r.Ok);
        Assert.Equal(1, direct.Passes);
        Assert.Contains("no device was claimed", r.Message);
        Assert.Contains(log, l => l.StartsWith("Warning|hardware|hardware.takeover|") && l.Contains("claimed=0"));
    }

    [Fact]
    public async Task Already_in_direct_mode_only_when_something_is_claimed()
    {
        var (co, _, direct, _, _) = Make();
        await co.TakeOverAsync();               // claims
        var r = await co.TakeOverAsync();
        Assert.True(r.Ok);
        Assert.Equal("Already in direct mode.", r.Message);
        Assert.Equal(1, direct.Passes);          // no second pass
    }

    [Fact]
    public async Task Bounded_wait_gives_up_and_reports_the_processes_without_claiming()
    {
        var (co, _, direct, procs, log) = Make();
        procs.Add("logioptionsplus");
        var delays = 0;
        var co2 = new TakeoverCoordinator(new SwitchableHardware(direct, "direct"), () => procs.ToArray(), () => new FakeDirect(), () => false,
            (t, _) => { delays++; return Task.CompletedTask; }) { Record = (l, c, k, m) => log.Add(m) };
        var r = await co2.TakeOverAsync();
        Assert.False(r.Ok);
        Assert.Contains("logioptionsplus", r.Message);
        Assert.Equal(0, direct.Passes);
        Assert.True(delays is >= 20 and <= 30);   // 6 s at 250 ms, then stop
        Assert.True(r.Discovery.OptionsPlusMayHoldDevices);
        Assert.Equal(new[] { "logioptionsplus" }, r.Discovery.LogitechProcesses);
    }

    [Fact]
    public async Task Wait_ends_early_when_the_processes_exit_then_claims_once()
    {
        var (_, _, direct, procs, _) = Make();
        procs.Add("logioptionsplus");
        var n = 0;
        var co = new TakeoverCoordinator(new SwitchableHardware(direct, "direct"), () => procs.ToArray(), () => new FakeDirect(), () => false,
            (_, _) => { if (++n == 3) procs.Clear(); return Task.CompletedTask; });
        var r = await co.TakeOverAsync();
        Assert.True(r.Ok);
        Assert.Equal(3, n);
        Assert.Equal(1, direct.Passes);
    }

    [Fact]
    public async Task Simulator_mode_switches_to_a_new_direct_service()
    {
        var hw = new SwitchableHardware(new SimulatedHardwareService(), "simulator");
        var fresh = new FakeDirect { CanClaim = true };
        var co = new TakeoverCoordinator(hw, () => Array.Empty<string>(), () => fresh, () => false, (_, _) => Task.CompletedTask);
        var r = await co.TakeOverAsync();
        Assert.True(r.Ok);
        Assert.Equal("direct", hw.Mode);
        Assert.Equal(1, fresh.Starts);
    }

    [Fact]
    public void Discovery_report_serializes_without_path_or_serial_fields()
    {
        var json = JsonSerializer.Serialize(new FakeDirect().DescribeDiscovery(new[] { "logioptionsplus" }), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.DoesNotContain("path", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("serial", json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("optionsPlusMayHoldDevices", json);
    }
}
