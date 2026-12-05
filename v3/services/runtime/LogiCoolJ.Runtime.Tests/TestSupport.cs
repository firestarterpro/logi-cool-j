using LogiCoolJ.Contracts.Runtime;
using LogiCoolJ.Runtime;
using LogiCoolJ.Runtime.Context;
using LogiCoolJ.Runtime.Staging;
using LogiCoolJ.Runtime.Storage;

namespace LogiCoolJ.Runtime.Tests;

/// <summary>One stable test root per run: %TEMP%\logicoolj-tests\run. It is emptied once at the start of each run (it is ours); nothing outside it is touched.</summary>
public static class TestRoot
{
    private static readonly Lazy<string> Root = new(() =>
    {
        var r = Path.Combine(Path.GetTempPath(), "logicoolj-tests", "run");
        if (Directory.Exists(r)) { try { Directory.Delete(r, true); } catch (IOException) { } }
        Directory.CreateDirectory(r);
        return r;
    });
    public static string Sub(params string[] parts) => Path.Combine(new[] { Root.Value }.Concat(parts).ToArray());
}

public sealed class FakeClock : TimeProvider
{
    private DateTimeOffset _now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(TimeSpan t) => _now += t;
}

public sealed class FakeClipboard : IClipboardAccess
{
    public string? Text { get; set; }
    public List<string> Written { get; } = new();
    public string? GetText() => Text;
    public IReadOnlyList<string> GetFormats() => new[] { "unicode-text" };
    public long? OwnerHwnd() => null;
    public void SetText(string text) { Text = text; Written.Add(text); }
}

public sealed class FakeWindowApi : IWindowApi
{
    public Dictionary<long, WindowRef> Windows { get; } = new();
    public HashSet<long> Alive { get; } = new();
    public WindowRef? Foreground { get; set; }
    public List<long> Activated { get; } = new();
    public int OwnProcessId => 999_999;
    public WindowRef? GetForeground() => Foreground;
    public WindowRef? Get(long hwnd) => Windows.GetValueOrDefault(hwnd);
    public bool IsAlive(long hwnd, int processId) => Alive.Contains(hwnd) && Windows.TryGetValue(hwnd, out var w) && w.ProcessId == processId;
    public bool Activate(long hwnd) { Activated.Add(hwnd); return true; }
    public int ListCalls;
    public IReadOnlyList<WindowRef> ListTopLevel() { Interlocked.Increment(ref ListCalls); return Windows.Values.ToList(); }
    public WindowRef Add(long hwnd, int pid, string process, string title, bool alive = true)
    {
        var w = new WindowRef(hwnd, pid, process, title, DateTimeOffset.UtcNow);
        Windows[hwnd] = w; if (alive) Alive.Add(hwnd);
        return w;
    }
}

public sealed class FakeLauncher : ISystemLauncher
{
    public List<string> Launched { get; } = new();
    public List<string> Urls { get; } = new();
    public List<string> Terminals { get; } = new();
    public Func<string, bool>? FailLaunch { get; set; }
    public bool FailTerminal { get; set; }
    public void Launch(string path, string? args, string? workingDirectory) { if (FailLaunch?.Invoke(path) == true) throw new IOException("fail"); Launched.Add(path); }
    public void OpenUrl(string url) => Urls.Add(url);
    public void OpenTerminal(string workingDirectory) { if (FailTerminal) throw new IOException("fail"); Terminals.Add(workingDirectory); }
}

public sealed class CountingRunner : IProcessRunner
{
    private readonly ProcessRunner _inner = new();
    public int Count;
    public List<ProcessSpec> Specs { get; } = new();
    public Task<ProcessOutcome> RunAsync(ProcessSpec spec, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref Count); lock (Specs) Specs.Add(spec);
        return _inner.RunAsync(spec, cancellationToken);
    }
}

/// <summary>Full runtime over a temp data root with the example profile (project roots rewritten to real temp folders).</summary>
public sealed class Rig : IAsyncDisposable
{
    public string Dir { get; }
    public string ProfileDir => Path.Combine(Dir, "profile");
    public string AlphaDir { get; }
    public string BetaDir { get; }
    public FakeClock Clock { get; } = new();
    public FakeClipboard Clip { get; } = new();
    public FakeWindowApi Windows { get; } = new();
    public FakeLauncher Launcher { get; } = new();
    public CountingRunner Runner { get; } = new();
    public MinimalSimulator Sim { get; } = new();
    public LogiRuntime Rt { get; }

    private Rig(string dir, Action<string>? tweakProfile, bool startHardware, LogiCoolJ.Contracts.Runtime.IHighTemplarTransport? highTemplar = null)
    {
        Dir = dir;
        AlphaDir = Path.Combine(dir, "work", "alpha");
        BetaDir = Path.Combine(dir, "work", "beta");
        Directory.CreateDirectory(AlphaDir); Directory.CreateDirectory(BetaDir);
        var src = FindExampleProfile();
        Directory.CreateDirectory(ProfileDir);
        foreach (var f in Directory.GetFiles(src, "*.json")) File.Copy(f, Path.Combine(ProfileDir, Path.GetFileName(f)));
        File.WriteAllText(Path.Combine(ProfileDir, "projects.json"), System.Text.Json.JsonSerializer.Serialize(new
        {
            projects = new object[]
            {
                new { id = "example-alpha", name = "Alpha", rootPath = AlphaDir, defaultShell = "powershell-5.1", aliases = new[] { "alpha-app" }, titleHints = new[] { "alpha" } },
                new { id = "example-beta", name = "Beta Tools", rootPath = BetaDir, defaultShell = "pwsh-7", aliases = Array.Empty<string>(), titleHints = new[] { "beta" } },
            },
        }));
        tweakProfile?.Invoke(ProfileDir);
        Rt = new LogiRuntime(new RuntimeOptions
        {
            DataRoot = new DataRoot(dir), Hardware = Sim, Clipboard = Clip, Windows = Windows, Launcher = Launcher,
            ProcessRunner = Runner, Time = Clock, StartHardware = startHardware, HighTemplarTransport = highTemplar,
        });
    }

    public static async Task<Rig> CreateAsync(Action<string>? tweakProfile = null, bool startHardware = true, LogiCoolJ.Contracts.Runtime.IHighTemplarTransport? highTemplar = null)
    {
        var dir = TestRoot.Sub(Guid.NewGuid().ToString("N")[..10]);
        var rig = new Rig(dir, tweakProfile, startHardware, highTemplar);
        await rig.Rt.StartAsync();
        return rig;
    }

    public static string FindExampleProfile()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null)
        {
            var p = Path.Combine(d.FullName, "local.example", "profile");
            if (Directory.Exists(p)) return p;
            d = d.Parent;
        }
        throw new DirectoryNotFoundException("local.example/profile not found above " + AppContext.BaseDirectory);
    }

    public StagedCommand Cmd(string text, string? dir = null, string? project = "example-alpha", string shell = Shells.WindowsPowerShell, ReturnTarget? rt = null) =>
        new(text, shell, null, dir ?? AlphaDir, project, rt ?? new ReturnTarget(null, "unknown", null, Confidence.Unknown));

    public async Task<(StagingTransaction Tx, ApprovalGrant Grant)> StageApproveAsync(string text, string? dir = null)
    {
        var tx = await Rt.Staging.StageAsync(StagingOrigin.Manual, Cmd(text, dir), null, default);
        var g = await Rt.Staging.ApproveAsync(tx.TransactionId, tx.Fingerprint, "dashboard-run", default);
        return (tx, g);
    }

    public Task<ResultCapture> RunAsync(string txId, ApprovalGrant g, int timeoutSeconds = 30, int maxBytes = 65536) =>
        Rt.Staging.RunAsync(new ExecutionRequest(txId, g, TimeSpan.FromSeconds(timeoutSeconds), maxBytes), default);

    public async ValueTask DisposeAsync()
    {
        await Rt.DisposeAsync();
        // Test roots live under the temp logicoolj-tests/run folder, which is emptied once per run.
    }
}
