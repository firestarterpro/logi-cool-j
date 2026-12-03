using System.Text.Json;
using LogiCoolJ.Contracts.Runtime;
using LogiCoolJ.Runtime.Context;
using LogiCoolJ.Runtime.Diagnostics;
using LogiCoolJ.Runtime.Privacy;
using LogiCoolJ.Runtime.Profile;
using LogiCoolJ.Runtime.Storage;

namespace LogiCoolJ.Runtime.Completion;

public sealed record CompletionItem(CompletionEvent Event, int AgeSeconds, bool Stale, bool WindowVerified, string? ProjectName);

/// <summary>
/// Completion Catcher (lock D14): ingests relay files from inbox\completion, dedupes, correlates project (cwd through the
/// project resolver) and window (relay's ancestor process ids, only when exactly one window matches), keeps an unacknowledged
/// list and reports source health from last-seen age. It never changes focus; Return to Work is a deliberate call.
/// </summary>
public sealed class CompletionEngine : ICompletionEngine, IDisposable
{
    public const string SourceTool = "claude-code";

    private sealed class Relay
    {
        public string? Event { get; set; }
        public string? SessionId { get; set; }
        public string? PromptId { get; set; }
        public string? Cwd { get; set; }
        public string? NotificationType { get; set; }
        public string? Message { get; set; }
        public string? TurnKey { get; set; }
        public int[]? AncestorPids { get; set; }
        public DateTimeOffset? ReceivedAt { get; set; }
    }

    private readonly object _gate = new();
    private readonly List<CompletionEvent> _active = new();
    private readonly HashSet<string> _seen = new();
    private readonly Dictionary<string, DateTimeOffset> _sessionLast = new();
    private readonly DataRoot _root;
    private readonly IProjectResolver _projects;
    private readonly ContextService _context;
    private readonly Func<ProfileData> _profile;
    private readonly PrivacyRouter _privacy;
    private readonly DiagnosticsService _diag;
    private readonly RuntimeEventBus _bus;
    private readonly TimeProvider _time;
    private readonly JsonlLog _history;
    private FileSystemWatcher? _watcher;
    private DateTimeOffset? _lastObserved;
    private readonly SemaphoreSlim _ingest = new(1, 1);

    public event EventHandler<CompletionEvent>? EventAccepted;
    public event EventHandler? Changed;

    public string InboxDir => Path.Combine(_root.Inbox, "completion");

    public CompletionEngine(DataRoot root, IProjectResolver projects, ContextService context, Func<ProfileData> profile, PrivacyRouter privacy,
        DiagnosticsService diag, RuntimeEventBus bus, TimeProvider time, JsonlLog history)
    {
        _root = root; _projects = projects; _context = context; _profile = profile; _privacy = privacy; _diag = diag; _bus = bus; _time = time; _history = history;
    }

    public IReadOnlyList<CompletionEvent> Active { get { lock (_gate) return _active.OrderByDescending(e => e.OccurredAt).ToList(); } }

    public IReadOnlyList<CompletionItem> Items()
    {
        var now = _time.GetUtcNow();
        var stale = TimeSpan.FromMinutes(_profile().Settings.CompletionStaleMinutes);
        return Active.Select(e => new CompletionItem(e, (int)Math.Max(0, (now - e.OccurredAt).TotalSeconds), now - e.OccurredAt > stale,
            e.Window is not null && _context.VerifyReturnTargetAsync(ToTarget(e), default).GetAwaiter().GetResult(),
            e.ProjectId is null ? null : _profile().FindProject(e.ProjectId)?.Name)).ToList();
    }

    public IReadOnlyList<CompletionSourceHealth> Sources
    {
        get
        {
            DateTimeOffset? last; lock (_gate) last = _lastObserved;
            var limit = TimeSpan.FromHours(_profile().Settings.CompletionSourceStaleHours);
            if (last is null) return new[] { new CompletionSourceHealth(SourceTool, false, null, "No events seen yet. Install the Claude Code hook (see claude-hooks.example.json).") };
            var age = _time.GetUtcNow() - last.Value;
            return new[] { new CompletionSourceHealth(SourceTool, age <= limit, last, age <= limit ? "Receiving events." : $"No events for {(int)age.TotalHours} h; the hook may be removed or Claude Code idle.") };
        }
    }

    // ---------- ingest ----------

    public void Start()
    {
        Directory.CreateDirectory(InboxDir);
        _ = IngestAllAsync();
        try
        {
            _watcher = new FileSystemWatcher(InboxDir, "*.json") { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite, EnableRaisingEvents = true };
            _watcher.Created += (_, _) => _ = IngestAllAsync();
            _watcher.Renamed += (_, _) => _ = IngestAllAsync();
        }
        catch (Exception ex) when (ex is IOException or ArgumentException) { _diag.Record(DiagnosticLevel.Warning, "completion", "completion.watch-failed", ex.Message, "reload-profile"); }
    }

    public void Dispose() => _watcher?.Dispose();

    public async Task<int> IngestAllAsync()
    {
        await _ingest.WaitAsync().ConfigureAwait(false);
        try
        {
            var n = 0;
            Directory.CreateDirectory(InboxDir);
            foreach (var f in Directory.EnumerateFiles(InboxDir, "*.json").OrderBy(f => f, StringComparer.Ordinal).ToList())
            {
                if (IngestFile(f)) n++;
            }
            return n;
        }
        catch (IOException) { return 0; }
        finally { _ingest.Release(); }
    }

    private bool IngestFile(string file)
    {
        Relay? r = null;
        try
        {
            string text = "";
            for (var i = 0; i < 5; i++) { try { text = File.ReadAllText(file); break; } catch (IOException) { Thread.Sleep(20); } }
            r = JsonSerializer.Deserialize<Relay>(text, LogiJson.Options);
        }
        catch (JsonException) { _diag.Record(DiagnosticLevel.Warning, "completion", "completion.bad-file", $"Ignored unreadable relay file {Path.GetFileName(file)}."); }
        Archive(file);
        if (r?.Event is null) return false;
        return Accept(r);
    }

    private void Archive(string file)
    {
        try
        {
            var dir = Path.Combine(InboxDir, "processed");
            Directory.CreateDirectory(dir);
            var dest = Path.Combine(dir, Path.GetFileName(file));
            File.Move(file, dest, overwrite: true); // moved, never deleted
        }
        catch (IOException) { }
    }

    private bool Accept(Relay r)
    {
        var settings = _profile().Settings;
        CompletionKind? kind = r.Event switch
        {
            "Stop" => CompletionKind.Completed,
            "StopFailure" => CompletionKind.Failed,
            "Notification" => CompletionKind.NeedsInput,
            "SubagentStop" when settings.CompletionIncludeSubagents => CompletionKind.Completed,
            _ => null,
        };
        var now = _time.GetUtcNow();
        lock (_gate) _lastObserved = now; // any relay file proves the hook works, even an ignored event
        if (kind is null) return false;

        var occurred = r.ReceivedAt ?? now;
        var key = $"{SourceTool}|{r.SessionId}|{r.Event}|{r.TurnKey ?? occurred.ToString("O")}";
        var project = _projects.Resolve(null, r.Cwd, null);
        var window = CorrelateWindow(r, project);
        string? summary = r.Event == "Stop" ? null : r.Message is null ? null : _privacy.RedactForStorage(FirstLine(r.Message));
        var ev = new CompletionEvent(Guid.NewGuid().ToString("N")[..12], SourceTool, kind.Value, key, r.SessionId, project.Project?.ProjectId, r.Cwd, summary, window, occurred, now);

        lock (_gate)
        {
            if (!_seen.Add(key)) return false; // duplicate hook firing
            if (r.SessionId is not null)
            {
                if (_sessionLast.TryGetValue(r.SessionId, out var last) && occurred < last) { _history.Append(new { type = "completion-late", at = now, key }); return false; }
                _sessionLast[r.SessionId] = occurred;
                // A new result for a session supersedes its earlier pending prompt/needs-input items.
                _active.RemoveAll(e => e.SessionId == r.SessionId && (e.Kind == CompletionKind.NeedsInput || (kind == CompletionKind.Completed && e.Kind == CompletionKind.Completed)));
            }
            _active.Add(ev);
            if (_active.Count > 50) _active.RemoveRange(0, _active.Count - 50);
        }
        try { _history.Append(new { type = "completion", at = now, ev.EventId, kind = ev.Kind, ev.ProjectId, ev.SessionId, windowCorrelated = window is not null }); } catch (IOException) { }
        _bus.Publish("completion.accepted", new { eventId = ev.EventId, kind = ev.Kind, projectId = ev.ProjectId });
        try { EventAccepted?.Invoke(this, ev); } catch { }
        try { Changed?.Invoke(this, EventArgs.Empty); } catch { }
        return true;
    }

    private WindowRef? CorrelateWindow(Relay r, ProjectResolution project)
    {
        if (r.AncestorPids is not { Length: > 0 }) return null;
        var windows = _context.ListWindows();
        foreach (var pid in r.AncestorPids) // nearest ancestor first
        {
            var hits = windows.Where(w => w.ProcessId == pid).ToList();
            if (hits.Count == 1) return hits[0];
            if (hits.Count > 1)
            {
                var leaf = r.Cwd is null ? null : Path.GetFileName(r.Cwd.TrimEnd('\\', '/'));
                var byTitle = leaf is null ? new List<WindowRef>() : hits.Where(w => w.Title.Contains(leaf, StringComparison.OrdinalIgnoreCase)).ToList();
                if (byTitle.Count == 1) return byTitle[0];
                return null; // several windows of one process and no unique evidence: do not guess
            }
        }
        return null;
    }

    private static string FirstLine(string s) { var l = s.Split('\n', 2)[0].Trim(); return l.Length > 120 ? l[..120] : l; }

    private static ReturnTarget ToTarget(CompletionEvent e) => new(e.Window, e.Window is null ? "unknown" : ContextService.InferSourceKind(e.Window.ProcessName), null, e.Window is null ? Confidence.Unknown : Confidence.Verified);

    // ---------- owner actions ----------

    public Task AcknowledgeAsync(string eventId, CancellationToken cancellationToken)
    {
        lock (_gate) _active.RemoveAll(e => e.EventId == eventId);
        _bus.Publish("completion.acked", new { eventId });
        try { Changed?.Invoke(this, EventArgs.Empty); } catch { }
        return Task.CompletedTask;
    }

    public Task AcknowledgeAllAsync()
    {
        lock (_gate) _active.Clear();
        _bus.Publish("completion.acked", new { all = true });
        try { Changed?.Invoke(this, EventArgs.Empty); } catch { }
        return Task.CompletedTask;
    }

    /// <summary>Deliberate owner action. Activates only a still-verified window; otherwise returns false (the Dashboard offers the project instead).</summary>
    public async Task<bool> ReturnToWorkAsync(string eventId, CancellationToken cancellationToken)
    {
        CompletionEvent? ev; lock (_gate) ev = _active.FirstOrDefault(e => e.EventId == eventId);
        if (ev?.Window is null) return false;
        return await _context.ActivateAsync(ToTarget(ev), cancellationToken).ConfigureAwait(false);
    }
}
