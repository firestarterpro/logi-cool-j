using LogiCoolJ.Contracts.Devices;
using LogiCoolJ.Hardware.Settings;
using Xunit;

namespace LogiCoolJ.Hardware.Tests;

public sealed class SettingsEngineTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "lcj-settings-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private sealed class FakeSetting(string id, string initial, SettingTier tier = SettingTier.SystemSnapshot) : IReversibleSetting
    {
        public string Value = initial;
        public List<string> Writes = new();
        public Func<string, string?>? Transform;      // value actually stored for a write (null = as written)
        public Func<string, bool>? ThrowOn;           // throw instead of writing
        public SettingDescriptor Descriptor { get; } = new(id, "test", id, tier, "p", "r");
        public Task<string> ReadAsync(CancellationToken ct = default) => Task.FromResult(Value);
        public Task WriteAsync(string v, CancellationToken ct = default)
        {
            Writes.Add(v);
            if (ThrowOn?.Invoke(v) == true) throw new InvalidOperationException("boom");
            Value = Transform?.Invoke(v) ?? v;
            return Task.CompletedTask;
        }
        public bool Validate(string r, string d) => r == d;
    }

    private SettingsEngine Engine(params IReversibleSetting[] s) => new(s, _dir);

    [Fact]
    public async Task Apply_success_writes_and_keeps_snapshot()
    {
        var s = new FakeSetting("a", "1");
        var r = await Engine(s).ApplyAsync("a", "0");
        Assert.Equal(SettingOutcome.Applied, r.Outcome);
        Assert.Equal("0", s.Value);
        Assert.Contains("a", Engine(s).SnapshotIds());
    }

    [Fact]
    public async Task Validation_failure_auto_restores()
    {
        var s = new FakeSetting("a", "1") { Transform = v => v == "0" ? "2" : v };
        var r = await Engine(s).ApplyAsync("a", "0");
        Assert.Equal(SettingOutcome.RolledBack, r.Outcome);
        Assert.Equal("1", s.Value);
        Assert.Equal(new[] { "0", "1" }, s.Writes);
        Assert.Empty(Engine(s).SnapshotIds());
    }

    [Fact]
    public async Task Write_throwing_auto_restores()
    {
        var s = new FakeSetting("a", "1") { ThrowOn = v => v == "0" };
        var r = await Engine(s).ApplyAsync("a", "0");
        Assert.Equal(SettingOutcome.RolledBack, r.Outcome);
        Assert.Contains("boom", r.Message);
        Assert.Equal("1", s.Value);
    }

    [Fact]
    public async Task Rollback_failure_is_reported_and_snapshot_kept()
    {
        var s = new FakeSetting("a", "1") { Transform = v => "9" };
        var r = await Engine(s).ApplyAsync("a", "0");
        Assert.Equal(SettingOutcome.RollbackFailed, r.Outcome);
        Assert.Contains("a", Engine(s).SnapshotIds());
        var t = new FakeSetting("b", "1") { Transform = v => "9", ThrowOn = v => v == "1" };
        var r2 = await Engine(t).ApplyAsync("b", "0");
        Assert.Equal(SettingOutcome.RollbackFailed, r2.Outcome);
    }

    [Fact]
    public async Task Tier4_is_refused_without_any_write()
    {
        var s = new FakeSetting("fw", "x", SettingTier.ResearchOnly);
        var e = Engine(s);
        var r = await e.ApplyAsync("fw", "y");
        Assert.Equal(SettingOutcome.Refused, r.Outcome);
        Assert.Empty(s.Writes);
        Assert.False((await e.ListAsync()).Single().Writable);
        Assert.Empty(e.SnapshotIds());
    }

    [Fact]
    public async Task First_original_survives_two_applies()
    {
        var s = new FakeSetting("a", "1");
        var e = Engine(s);
        await e.ApplyAsync("a", "0");
        await e.ApplyAsync("a", "2");
        var st = (await e.ListAsync()).Single();
        Assert.Equal("1", st.Original);
        Assert.Equal("2", st.Desired);
        await e.RestoreAsync("a");
        Assert.Equal("1", s.Value);
    }

    [Fact]
    public async Task Restore_clears_snapshot_only_on_success()
    {
        var s = new FakeSetting("a", "1");
        var e = Engine(s);
        await e.ApplyAsync("a", "0");
        s.ThrowOn = _ => true;
        var bad = await e.RestoreAsync("a");
        Assert.Equal(SettingOutcome.RestoreFailed, bad.Outcome);
        Assert.Contains("a", e.SnapshotIds());
        s.ThrowOn = null;
        var ok = await e.RestoreAsync("a");
        Assert.Equal(SettingOutcome.Restored, ok.Outcome);
        Assert.Empty(e.SnapshotIds());
        Assert.Equal(SettingOutcome.NothingToRestore, (await e.RestoreAsync("a")).Outcome);
    }

    [Fact]
    public async Task Snapshot_survives_new_engine_instance_and_restore_all()
    {
        var s = new FakeSetting("a", "1");
        await Engine(s).ApplyAsync("a", "0");
        var again = Engine(s);   // simulated process restart
        Assert.Equal("1", (await again.ListAsync()).Single().Original);
        var all = await again.RestoreAllAsync();
        Assert.Equal(SettingOutcome.Restored, all.Single().Outcome);
        Assert.Equal("1", s.Value);
    }

    private sealed class FakeBackend : ISystemPowerBackend
    {
        public string Ac = "1", Dc = "1"; public Dictionary<string, bool> Dev = new() { ["USB\\VID_046D&PID_X\\1"] = true };
        public bool Elevated;
        public Task<string> ReadUsbSelectiveSuspendAsync(bool ac, CancellationToken ct = default) => Task.FromResult(ac ? Ac : Dc);
        public Task WriteUsbSelectiveSuspendAsync(bool ac, string v, CancellationToken ct = default) { if (ac) Ac = v; else Dc = v; return Task.CompletedTask; }
        public Task<IReadOnlyList<LogitechPnpDevice>> ListLogitechDevicesAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<LogitechPnpDevice>>(Dev.Keys.Select(k => new LogitechPnpDevice(k, "Test device")).ToList());
        public Task<string> ReadAllowTurnOffAsync(string id, CancellationToken ct = default) => Task.FromResult(Dev[id] ? "true" : "false");
        public Task WriteAllowTurnOffAsync(string id, bool allow, CancellationToken ct = default)
        {
            if (!Elevated) throw new PowerAccessDeniedException("not elevated");
            Dev[id] = allow; return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Power_fix_rolls_back_cleanly_device_when_not_elevated_and_applies_suspend()
    {
        var b = new FakeBackend();
        var settings = await WindowsPowerSettings.CreateAsync(b);
        var e = Engine(settings.ToArray());
        foreach (var (id, v) in WindowsPowerSettings.FixValues(settings))
        {
            var r = await e.ApplyAsync(id, v);
            Assert.Equal(id.StartsWith(WindowsPowerSettings.DevicePrefix) ? SettingOutcome.RolledBack : SettingOutcome.Applied, r.Outcome);
        }
        Assert.Equal("0", b.Ac); Assert.Equal("0", b.Dc);
        Assert.True(b.Dev.Values.Single());   // unchanged
        b.Elevated = true;
        var dev = WindowsPowerSettings.FixValues(settings).Single(k => k.Key.StartsWith(WindowsPowerSettings.DevicePrefix));
        Assert.Equal(SettingOutcome.Applied, (await e.ApplyAsync(dev.Key, dev.Value)).Outcome);
        Assert.False(b.Dev.Values.Single());
        await e.RestoreAllAsync();
        Assert.Equal("1", b.Ac); Assert.True(b.Dev.Values.Single());
    }
}
