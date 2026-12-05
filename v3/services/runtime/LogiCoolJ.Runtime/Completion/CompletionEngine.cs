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
        /// <summary>UTC ticks of each ancestor's start time (parallel to AncestorPids), when the relay could read them.</summary>
        public long[]? AncestorStartTicks { get; set; }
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
    private readonly Dictionary<string, FileSystemWatcher> _watchers = new(StringComparer.OrdinalIgnoreCase);
    private ITimer? _rescan;
    private readonly Func<IReadOnlyList<string>> _mirrors;
    private readonly Func<int, long?> _processStart;
    private DateTimeOffset? _lastObserved;
    private readonly SemaphoreSlim _ingest = new(1, 1);
    public static readonly TimeSpan RescanInterval = TimeSpan.FromSeconds(15);
    /// <summary>Events older than this are only correlated to a window when the relay recorded matching process start times.</summary>
    public static readonly TimeSpan CorrelationWindow = TimeSpan.FromMinutes(2);

    public event EventHandler<CompletionEvent>? EventAccepted;
    public event EventHandler? Changed;

    public string InboxDir => Path.Combine(_root.Inbox, "completion");
    private string StatePath => Path.Combine(_root.State, "completions.json");

    public CompletionEngine(DataRoot root, IProjectResolver projects, ContextService context, Func<ProfileData> profile, PrivacyRouter privacy,
        DiagnosticsService diag, RuntimeEventBus bus, TimeProvider time, JsonlLog history,
        Func<IReadOnlyList<string>>? mirrorInboxes = null, Func<int, long?>? processStartTicks = null)
    {
        _root = root; _projects = projects; _context = context; _profile = profile; _privacy = privacy; _diag = diag; _bus = bus; _time = time; _history = history;
        _mirrors = mirrorInboxes ?? (() => DiscoverMirrorInboxes());
        _processStart = processStartTicks ?? Context.Win32WindowApi.StartTicks;
    }

    /// <summary>
    /// Processes started from a packaged (MSIX) app such as the Claude desktop app see a virtualized %LOCALAPPDATA%: the relay's
    /// files land under Packages\*\LocalCache\Local\LogiCoolJ instead. Every such mirror that exists is watched too (read-only
    /// except moving ingested files to the mirror's own processed folder).
    /// </summary>
    public static IReadOnlyList<string> DiscoverMirrorInboxes(string? localAppData = null)
    {
        var list = new List<string>();
        try
        {
            var local = localAppData ?? Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var packages = Path.Combine(local, "Packages");
            if (!Directory.Exists(packages)) return list;
            foreach (var pkg in Directory.EnumerateDirectories(packages))
            {
                var inbox = Path.Combine(pkg, "LocalCache", "Local", "LogiCoolJ", "inbox", "completion");
                if (Directory.Exists(inbox)) list.Add(inbox);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return list;
    }

    /// <summary>The real inbox plus every existing virtualization mirror.</summary>
    public IReadOnlyList<string> InboxRoots()
    {
        var roots = new List<string> { InboxDir };
        try { foreach (var m in _mirrors()) if (!roots.Contains(m, StringComparer.OrdinalIgnoreCase)) roots.Add(m); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return roots;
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
        LoadState(); // unacknowledged items survive a restart
        SyncWatchers(); // watch first, then ingest: nothing dropped in the gap
        _ = IngestAllAsync();
        // Safety net for watcher gaps (overflow, network shares, new mirrors): a cheap periodic rescan.
        _rescan = _time.CreateTimer(_ => { SyncWatchers(); _ = IngestAllAsync(); }, null, RescanInterval, RescanInterval);
    }

    private void SyncWatchers()
    {
        try
        {
            var roots = InboxRoots().Where(Directory.Exists).ToList();
            lock (_watchers)
            {
                foreach (var gone in _watchers.Keys.Where(k => !roots.Contains(k, StringComparer.OrdinalIgnoreCase)).ToList()) { _watchers[gone].Dispose(); _watchers.Remove(gone); }
                foreach (var root in roots.Where(rt => !_watchers.ContainsKey(rt)))
                {
                    try
                    {
                        var w = new FileSystemWatcher(root, "*.json") { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite, InternalBufferSize = 64 * 1024 };
                        w.Created += (_, _) => _ = IngestAllAsync();
                        w.Renamed += (_, _) => _ = IngestAllAsync();
                        w.Error += (_, _) => _ = IngestAllAsync(); // overflow or lost handle: rescan everything
                        w.EnableRaisingEvents = true;
                        _watchers[root] = w;
                    }
                    catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
                    {
                        _diag.Record(DiagnosticLevel.Warning, "completion", "completion.watch-failed", ex.Message, "reload-profile");
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        _rescan?.Dispose();
        lock (_watchers) { foreach (var w in _watchers.Values) w.Dispose(); _watchers.Clear(); }
    }

    public async Task<int> IngestAllAsync()
    {
        await _ingest.WaitAsync().ConfigureAwait(false);
        try
        {
            var n = 0;
            foreach (var root in InboxRoots())
            {
                try
                {
                    if (!Directory.Exists(root)) { if (root == InboxDir) Directory.CreateDirectory(root); else continue; }
                    foreach (var f in Directory.EnumerateFiles(root, "*.json").OrderBy(f => f, StringComparer.Ordinal).ToList())
                        if (IngestFile(f)) n++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _diag.Record(DiagnosticLevel.Warning, "completion", "completion.scan-failed", $"Could not scan an inbox: {ex.GetType().Name}.");
                }
            }
            return n;
        }
        finally { _ingest.Release(); }
    }

    private bool IngestFile(string file)
    {
        Relay? r = null;
        string? text = null;
        for (var i = 0; i < 6 && text is null; i++)
        {
            try
            {
                using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var sr = new StreamReader(fs);
                text = sr.ReadToEnd();
            }
            catch (FileNotFoundException) { return false; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Thread.Sleep(100 * (i + 1)); }
        }
        if (text is null)
        {
            // A read failure is not a parse failure: leave the file where it is; the next scan retries it.
            _diag.Record(DiagnosticLevel.Warning, "completion", "completion.unreadable", $"Relay file {Path.GetFileName(file)} could not be read yet; it will be retried.");
            return false;
        }
        try { r = JsonSerializer.Deserialize<Relay>(text, LogiJson.Options); }
        catch (JsonException) { _diag.Record(DiagnosticLevel.Warning, "completion", "completion.bad-file", $"Ignored unreadable relay file {Path.GetFileName(file)}."); }
        Archive(file);
        if (r?.Event is null) return false;
        return Accept(r);
    }

    /// <summary>Moves an ingested file into the processed folder next to it (the real inbox or the mirror it came from).</summary>
    private static void Archive(string file)
    {
        try
        {
            var dir = Path.Combine(Path.GetDirectoryName(file)!, "processed");
            Directory.CreateDirectory(dir);
            File.Move(file, Path.Combine(dir, Path.GetFileName(file)), overwrite: true); // moved, never deleted
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    // ---------- persisted acknowledgement state ----------

    private sealed class PersistedState
    {
        public List<CompletionEvent> Active { get; set; } = new();
        public List<string> Seen { get; set; } = new();
        public Dictionary<string, DateTimeOffset> SessionLast { get; set; } = new();
    }

    private void SaveState()
    {
        try
        {
            PersistedState st;
            lock (_gate) st = new PersistedState { Active = _active.ToList(), Seen = _seen.TakeLast(500).ToList(), SessionLast = new Dictionary<string, DateTimeOffset>(_sessionLast) };
            Directory.CreateDirectory(_root.State);
            LogiJson.WriteAllTextAtomic(StatePath, JsonSerializer.Serialize(st, LogiJson.Indented));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _diag.Record(DiagnosticLevel.Warning, "completion", "completion.state-save-failed", ex.GetType().Name); }
    }

    private void LoadState()
    {
        try
        {
            if (!File.Exists(StatePath)) return;
            var st = JsonSerializer.Deserialize<PersistedState>(File.ReadAllText(StatePath), LogiJson.Options);
            if (st is null) return;
            lock (_gate)
            {
                foreach (var e in st.Active ?? new()) if (e is not null && !_active.Any(a => a.EventId == e.EventId)) _active.Add(e);
                foreach (var k in st.Seen ?? new()) _seen.Add(k);
                foreach (var kv in st.SessionLast ?? new()) _sessionLast[kv.Key] = kv.Value;
            }
            try { Changed?.Invoke(this, EventArgs.Empty); } catch { }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _diag.Record(DiagnosticLevel.Warning, "completion", "completion.state-load-failed", ex.GetType().Name);
        }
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
        SaveState();
        try { _history.Append(new { type = "completion", at = now, ev.EventId, kind = ev.Kind, ev.ProjectId, ev.SessionId, windowCorrelated = window is not null }); } catch (IOException) { }
        _bus.Publish("completion.accepted", new { eventId = ev.EventId, kind = ev.Kind, projectId = ev.ProjectId });
        try { EventAccepted?.Invoke(this, ev); } catch { }
        try { Changed?.Invoke(this, EventArgs.Empty); } catch { }
        return true;
    }

    private WindowRef? CorrelateWindow(Relay r, ProjectResolution project)
    {
        if (r.AncestorPids is not { Length: > 0 }) return null;
        var received = r.ReceivedAt ?? _time.GetUtcNow();
        var old = _time.GetUtcNow() - received > CorrelationWindow;
        var windows = _context.ListWindows();
        for (var idx = 0; idx < r.AncestorPids.Length; idx++) // nearest ancestor first
        {
            var pid = r.AncestorPids[idx];
            long? wantStart = r.AncestorStartTicks is { } st && idx < st.Length && st[idx] > 0 ? st[idx] : null;
            // A recycled process id must not bind a window: the live process has to be the one the relay saw.
            bool SameProcess(WindowRef w)
            {
                var have = w.ProcessStartTicks ?? _processStart(w.ProcessId);
                if (have is null) return wantStart is null && !old;
                if (new DateTimeOffset(have.Value, TimeSpan.Zero) > received) return false; // started after the event: cannot be its ancestor
                if (wantStart is { } want) return Math.Abs(have.Value - want) < TimeSpan.TicksPerSecond * 2;
                return !old; // no start time from the relay: only trust fresh events
            }
            var hits = windows.Where(w => w.ProcessId == pid && SameProcess(w)).ToList();
            if (hits.Count == 1) return hits[0];
            if (hits.Count > 1)
            {
                var leaf = r.Cwd is null ? null : Path.GetFileName(r.Cwd.TrimEnd('\\', '/'));
                var byTitle = string.IsNullOrEmpty(leaf) ? new List<WindowRef>() : hits.Where(w => TitleNames(w.Title, leaf, r.Cwd!)).ToList();
                if (byTitle.Count == 1) return byTitle[0];
                return null; // several windows of one process and no unique evidence: do not guess
            }
        }
        return null;
    }

    /// <summary>Title carries the folder name as a whole token or the full path (not a substring of an unrelated word).</summary>
    internal static bool TitleNames(string title, string leaf, string fullPath) =>
        title.Contains(fullPath.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)
        || System.Text.RegularExpressions.Regex.IsMatch(title, @"(?<![\p{L}\p{N}_\-])" + System.Text.RegularExpressions.Regex.Escape(leaf) + @"(?![\p{L}\p{N}_\-])", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    private static string FirstLine(string s) { var l = s.Split('\n', 2)[0].Trim(); return l.Length > 120 ? l[..120] : l; }

    private static ReturnTarget ToTarget(CompletionEvent e) => new(e.Window, e.Window is null ? "unknown" : ContextService.InferSourceKind(e.Window.ProcessName), null, e.Window is null ? Confidence.Unknown : Confidence.Verified);

    // ---------- owner actions ----------

    public Task AcknowledgeAsync(string eventId, CancellationToken cancellationToken)
    {
        lock (_gate) _active.RemoveAll(e => e.EventId == eventId);
        SaveState();
        _bus.Publish("completion.acked", new { eventId });
        try { Changed?.Invoke(this, EventArgs.Empty); } catch { }
        return Task.CompletedTask;
    }

    public Task AcknowledgeAllAsync()
    {
        lock (_gate) _active.Clear();
        SaveState();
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
