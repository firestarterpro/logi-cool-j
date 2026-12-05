using System.Diagnostics;
using LogiCoolJ.Hardware.Protocol;

namespace LogiCoolJ.Hardware.Adapters;

/// <summary>Process operations the quiet mode needs (fake in tests).</summary>
public interface IProcessControl
{
    /// <summary>Running processes by name: (pid, executable path or null when not readable).</summary>
    IReadOnlyList<(int Pid, string? Path)> Find(string name);
    /// <summary>Ends one process. Returns false (with a reason) when Windows refuses, e.g. a process of another user or elevation.</summary>
    bool Kill(int pid, out string? error);
    void Start(string path);
}

public sealed class WindowsProcessControl : IProcessControl
{
    public IReadOnlyList<(int Pid, string? Path)> Find(string name)
    {
        var list = new List<(int, string?)>();
        Process[] ps;
        try { ps = Process.GetProcessesByName(name); } catch { return list; }
        foreach (var p in ps)
        {
            string? path = null;
            try { path = p.MainModule?.FileName; } catch { }
            list.Add((p.Id, path));
            p.Dispose();
        }
        return list;
    }

    public bool Kill(int pid, out string? error)
    {
        try { using var p = Process.GetProcessById(pid); p.Kill(); error = null; return true; }
        catch (ArgumentException) { error = null; return true; } // already gone
        catch (Exception ex) { error = ex.Message; return false; }
    }

    public void Start(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = System.IO.Path.GetDirectoryName(path) });
}

/// <summary>
/// Owner-started "Logitech closed" mode (queued owner request 2026-12-04; overrides the never-stop rule only through an explicit
/// owner confirmation). While active it ends the Options+ and Logi Plugin Service user processes and keeps ending them if they come
/// back (the agent restarts the plugin service within ~30 s, the updater service may restart the agent). It never touches Windows
/// services, startup settings, files or Options+ settings. Restore (Hand Back, turning it off, quitting, or the next start after a
/// crash) launches the Options+ agent again, which brings the rest back.
/// </summary>
public sealed class LogitechQuietMode : IAsyncDisposable
{
    public const string DefaultAgentPath = @"C:\Program Files\LogiOptionsPlus\logioptionsplus_agent.exe";
    private readonly IProcessControl _processes;
    private readonly Action<string, string> _diag;
    private readonly string _markerPath;
    private readonly TimeSpan _interval;
    private readonly object _gate = new();
    private CancellationTokenSource? _loop;
    private string? _agentPath;

    public LogitechQuietMode(IProcessControl processes, string stateDir, Action<string, string> diag, TimeSpan? interval = null)
    {
        _processes = processes; _diag = diag; _interval = interval ?? TimeSpan.FromSeconds(1);
        _markerPath = Path.Combine(stateDir, "logitech-closed.flag");
    }

    /// <summary>Processes kept closed. Order matters: the agent first, so it cannot restart the others.</summary>
    public static IReadOnlyList<string> Names { get; } =
        new[] { "logioptionsplus_agent", "logioptionsplus_appbroker", "logioptionsplus", "LogiPluginService", "LogiPluginServiceExt", "LogiPluginServiceTool" };

    public bool Active { get; private set; }
    public string? LastProblem { get; private set; }
    public event Action? Changed;

    /// <summary>Call once at startup: if the app ended while Logitech was closed (crash, power loss), bring Logitech back.</summary>
    public void RecoverAfterCrash()
    {
        if (!File.Exists(_markerPath) || File.ReadAllText(_markerPath).Trim() != "active") return;
        _diag("warning", "Logi Cool J ended while Logitech was closed; starting Logitech again.");
        _agentPath = null;
        Restore();
    }

    /// <summary>Starts the mode. The caller must have shown the owner the confirmation first.</summary>
    public void Start()
    {
        lock (_gate)
        {
            if (Active) return;
            Active = true;
            LastProblem = null;
            WriteMarker("active");
            _agentPath = _processes.Find("logioptionsplus_agent").Select(p => p.Path).FirstOrDefault(p => p != null) ?? _agentPath;
            _loop = new CancellationTokenSource();
            var ct = _loop.Token;
            _ = Task.Run(async () =>
            {
                while (!ct.IsCancellationRequested)
                {
                    Sweep();
                    try { await Task.Delay(_interval, ct).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
                }
            });
        }
        _diag("info", "Logitech closed by the owner (Options+ and Logi Plugin Service are kept closed until Hand Back).");
        Raise();
    }

    /// <summary>One pass: end any listed process that is running. Public for tests.</summary>
    public void Sweep()
    {
        foreach (var name in Names)
            foreach (var (pid, path) in _processes.Find(name))
            {
                if (name == "logioptionsplus_agent" && path != null) _agentPath ??= path;
                if (!_processes.Kill(pid, out var err) && LastProblem == null)
                {
                    LastProblem = $"Windows would not close {name} ({err}). It may run with higher rights; the rest stay closed.";
                    _diag("warning", LastProblem);
                    Raise();
                }
            }
    }

    /// <summary>Ends the mode and brings Logitech back (Hand Back, turning it off, quit).</summary>
    public void Stop()
    {
        lock (_gate)
        {
            if (!Active) return;
            Active = false;
            _loop?.Cancel(); _loop = null;
        }
        Restore();
        Raise();
    }

    private void Restore()
    {
        var path = _agentPath ?? DefaultAgentPath;
        try
        {
            if (_processes.Find("logioptionsplus_agent").Count == 0) _processes.Start(path);
            _diag("info", "Logitech handed back: Options+ agent started; it restarts Logi Plugin Service and re-applies Options+ settings.");
            WriteMarker("inactive");
        }
        catch (Exception ex)
        {
            LastProblem = $"Could not start Options+ ({ex.Message}). Start Logi Options+ from the Start menu.";
            _diag("warning", LastProblem);
        }
    }

    private void WriteMarker(string state)
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(_markerPath)!); File.WriteAllText(_markerPath, state); } catch { }
    }

    private void Raise() { try { Changed?.Invoke(); } catch { } }

    public ValueTask DisposeAsync() { Stop(); return ValueTask.CompletedTask; }
}
