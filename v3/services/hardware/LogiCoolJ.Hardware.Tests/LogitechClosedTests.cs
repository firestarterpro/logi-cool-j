using LogiCoolJ.Hardware.Adapters;
using Xunit;

namespace LogiCoolJ.Hardware.Tests;

public class LogitechClosedTests
{
    private sealed class FakeProcesses : IProcessControl
    {
        public readonly Dictionary<string, List<int>> Running = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<string> Started = new();
        public readonly HashSet<string> Protected = new(StringComparer.OrdinalIgnoreCase);
        private int _next = 100;
        public void Run(string name) { lock (Running) { if (!Running.TryGetValue(name, out var l)) Running[name] = l = new(); l.Add(_next++); } }
        public IReadOnlyList<(int Pid, string? Path)> Find(string name)
        { lock (Running) return Running.TryGetValue(name, out var l) ? l.Select(p => (p, name == "logioptionsplus_agent" ? (string?)@"C:\Fake\agent.exe" : null)).ToList() : new(); }
        public bool Kill(int pid, out string? error)
        {
            lock (Running)
                foreach (var (name, l) in Running)
                    if (l.Contains(pid))
                    {
                        if (Protected.Contains(name)) { error = "Access is denied"; return false; }
                        l.Remove(pid); error = null; return true;
                    }
            error = null; return true;
        }
        public void Start(string path) { lock (Started) Started.Add(path); Run("logioptionsplus_agent"); }
    }

    private static string TempDir() { var d = Path.Combine(Path.GetTempPath(), "lcj-closed-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(d); return d; }

    [Fact]
    public async Task Keeps_all_six_closed_and_hand_back_starts_the_agent_again()
    {
        var p = new FakeProcesses();
        foreach (var n in LogitechQuietMode.Names) p.Run(n);
        var m = new LogitechQuietMode(p, TempDir(), (_, _) => { }, TimeSpan.FromMilliseconds(30));
        m.Start();
        await Wait.Until(() => LogitechQuietMode.Names.All(n => p.Find(n).Count == 0));
        p.Run("LogiPluginService"); // something restarts it
        await Wait.Until(() => p.Find("LogiPluginService").Count == 0);
        m.Stop();
        Assert.Equal(@"C:\Fake\agent.exe", Assert.Single(p.Started));
        p.Run("LogiPluginService");
        await Task.Delay(100);
        Assert.Single(p.Find("LogiPluginService")); // no longer swept after Hand Back
    }

    [Fact]
    public void Never_touches_anything_until_started()
    {
        var p = new FakeProcesses();
        p.Run("logioptionsplus_agent");
        _ = new LogitechQuietMode(p, TempDir(), (_, _) => { });
        Assert.Single(p.Find("logioptionsplus_agent"));
    }

    [Fact]
    public void A_crash_while_closed_is_recovered_on_next_start()
    {
        var dir = TempDir();
        var p = new FakeProcesses();
        var m = new LogitechQuietMode(p, dir, (_, _) => { }, TimeSpan.FromHours(1));
        m.Start(); // marker says active; the process "crashes" here (no Stop)
        var after = new LogitechQuietMode(p, dir, (_, _) => { });
        after.RecoverAfterCrash();
        Assert.Equal(LogitechQuietMode.DefaultAgentPath, Assert.Single(p.Started));
        var again = new LogitechQuietMode(p, dir, (_, _) => { });
        again.RecoverAfterCrash(); // marker now inactive: nothing more
        Assert.Single(p.Started);
    }

    [Fact]
    public void A_process_windows_will_not_close_is_reported_not_fatal()
    {
        var p = new FakeProcesses();
        p.Run("logioptionsplus_appbroker"); p.Run("LogiPluginService");
        p.Protected.Add("logioptionsplus_appbroker");
        var m = new LogitechQuietMode(p, TempDir(), (_, _) => { }, TimeSpan.FromHours(1));
        m.Start();
        m.Sweep();
        Assert.Contains("logioptionsplus_appbroker", m.LastProblem);
        Assert.Empty(p.Find("LogiPluginService"));
        m.Stop();
    }

    [Fact]
    public async Task Release_everything_except_routed_controls_and_put_back_after()
    {
        var hid = new FakeHidProvider();
        var mouse = new FakeMouse();
        mouse.Cids[0x0052] = (0x11, 0x52, 0); // Options+ middle gesture
        mouse.Cids[0x0053] = (0x11, 0x53, 0); // Back: routed by Logi Cool J, must stay
        mouse.Cids[0x0056] = (0x01, 0x56, 0); // Forward = F9 in Options+
        mouse.Cids[0x0050] = (0x00, 0x50, 0); // left button, native
        hid.Add(mouse, FakeMouse.Infos());
        var r = new ControlReleaseService(hid, new ushort[] { 0xB031 }, new[] { new ReleasedControl(0xB031, 0x0053) }, (_, _) => { }, TimeSpan.FromHours(1));
        await r.CheckAsync();
        Assert.Equal(0, mouse.Cids[0x0052].Flags & 0x01);
        Assert.Equal(0, mouse.Cids[0x0056].Flags & 0x01);
        Assert.Equal(0x11, mouse.Cids[0x0053].Flags & 0x11);
        Assert.DoesNotContain(mouse.Log, l => l.Contains("cid 0050"));
        await r.SetActiveAsync(true);
        await r.SetActiveAsync(false);
        Assert.Equal(0x01, mouse.Cids[0x0052].Flags & 0x01);
        Assert.Equal(0x01, mouse.Cids[0x0056].Flags & 0x01);
    }

    [Fact]
    public async Task Closing_logitech_sends_a_diverted_wheel_back_to_windows_and_hand_back_restores_it()
    {
        var hid = new FakeHidProvider();
        var mouse = new FakeMouse { Wheel = 0x01 }; // Options+ smooth scrolling: wheel diverted to HID++
        mouse.Cids[0x0053] = (0x11, 0x53, 0);
        hid.Add(mouse, FakeMouse.Infos());
        var r = new ControlReleaseService(hid, new ushort[] { 0xB031 }, new[] { new ReleasedControl(0xB031, 0x0053) }, (_, _) => { }, TimeSpan.FromHours(1));
        await r.CheckAsync();
        Assert.Equal(0x00, mouse.Wheel & 0x01);
        await r.SetActiveAsync(true);
        await r.SetActiveAsync(false);
        Assert.Equal(0x01, mouse.Wheel & 0x01);
    }

    [Fact]
    public async Task Layer_release_form_never_touches_the_wheel()
    {
        var hid = new FakeHidProvider();
        var mouse = new FakeMouse { Wheel = 0x01 };
        mouse.Cids[0x0053] = (0x01, 0x53, 0);
        hid.Add(mouse, FakeMouse.Infos());
        var r = new ControlReleaseService(hid, new[] { new ReleasedControl(0xB031, 0x0053) }, (_, _) => { }, TimeSpan.FromHours(1));
        await r.CheckAsync();
        Assert.Equal(0x01, mouse.Wheel);
        Assert.DoesNotContain(mouse.Log, l => l.StartsWith("set wheel"));
    }
}
