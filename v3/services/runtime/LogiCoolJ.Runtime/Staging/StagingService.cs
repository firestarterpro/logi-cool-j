using System.Text;
using System.Text.Json;
using LogiCoolJ.Contracts.Runtime;
using LogiCoolJ.Runtime.Context;
using LogiCoolJ.Runtime.Diagnostics;
using LogiCoolJ.Runtime.Privacy;
using LogiCoolJ.Runtime.Profile;
using LogiCoolJ.Runtime.Storage;

namespace LogiCoolJ.Runtime.Staging;

public sealed class StagingException : Exception
{
    public string Code { get; }
    public StagingException(string code, string message) : base(message) => Code = code;
}

/// <summary>
/// Staging Transaction + Approval boundary + child-process execution (lock D11-D13). A staged command is inert.
/// Run needs a current grant bound to the exact fingerprint; any edit, expiry or invalidation voids it.
/// </summary>
public sealed class StagingService : IStagingService
{
    public static readonly string[] AllowedGrantVia = { "dashboard-run", "hardware-choose" };

    private sealed class Entry
    {
        public required StagingTransaction Tx { get; set; }
        public ApprovalGrant? Grant { get; set; }
        public ResultCapture? Result { get; set; }
        public string? FullOutputText { get; set; }
        public CancellationTokenSource? RunCts { get; set; }
        public bool Sensitive { get; set; }
    }

    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _entries = new();
    private readonly DataRoot _root;
    private readonly PrivacyRouter _privacy;
    private readonly IProcessRunner _runner;
    private readonly ContextService? _context;
    private readonly ISystemLauncher _launcher;
    private readonly IClipboardAccess _clipboard;
    private readonly TimeProvider _time;
    private readonly Func<ProfileData> _profile;
    private readonly DiagnosticsService _diag;
    private readonly RuntimeEventBus _bus;
    private readonly JsonlLog _history;
    private readonly Func<string, string?> _findShell;

    public event EventHandler<string>? Changed;

    public StagingService(DataRoot root, PrivacyRouter privacy, IProcessRunner runner, ContextService? context, ISystemLauncher launcher,
        IClipboardAccess clipboard, TimeProvider time, Func<ProfileData> profile, DiagnosticsService diag, RuntimeEventBus bus,
        JsonlLog history, Func<string, string?>? findShell = null)
    {
        _root = root; _privacy = privacy; _runner = runner; _context = context; _launcher = launcher; _clipboard = clipboard;
        _time = time; _profile = profile; _diag = diag; _bus = bus; _history = history;
        _findShell = findShell ?? ShellExecutables.Find;
    }

    // ---------- stage / edit ----------

    public Task<StagingTransaction> StageAsync(StagingOrigin origin, StagedCommand command, string? contextSnapshotId, CancellationToken cancellationToken)
    {
        var now = _time.GetUtcNow();
        var cmd = NormalizeCommand(command);
        var id = Guid.NewGuid().ToString("N")[..12];
        var tx = Build(id, 1, origin, cmd, contextSnapshotId, now, now, now.AddMinutes(_profile().Settings.StagingExpiryMinutes), StagingState.Staged);
        lock (_gate) { _entries[id] = new Entry { Tx = tx, Sensitive = IsSensitive(tx.Command) }; EvictOld(); }
        Persist(id);
        Notify(id);
        return Task.FromResult(tx);
    }

    public Task<StagingTransaction> EditAsync(string transactionId, StagedCommand command, CancellationToken cancellationToken)
    {
        StagingTransaction cur;
        lock (_gate)
        {
            var e = Get(transactionId);
            Refresh(e);
            if (e.Tx.State is StagingState.Running or StagingState.Succeeded or StagingState.Failed or StagingState.Cancelled)
                throw new StagingException("state", $"A {e.Tx.State} transaction cannot be edited. Stage a new one.");
            cur = e.Tx;
        }
        // Filesystem probes (Build computes blockers) run outside the lock so a slow or offline path cannot stall staging.
        var now = _time.GetUtcNow();
        var cmd = NormalizeCommand(command);
        var rev = cur.Revision + 1;
        var built = Build(transactionId, rev, cur.Origin, cmd, cur.ContextSnapshotId, cur.CreatedAt, now,
            now.AddMinutes(_profile().Settings.StagingExpiryMinutes), StagingState.Staged);
        lock (_gate)
        {
            var e = Get(transactionId);
            if (e.Tx.Revision != cur.Revision) throw new StagingException("state", "The staging changed while it was being edited. Reload and try again.");
            e.Grant = null; // any edit voids existing grants
            e.Tx = built;
            e.Sensitive = IsSensitive(cmd);
            if (_runArm?.TransactionId == transactionId) _runArm = null;
        }
        Persist(transactionId);
        Notify(transactionId);
        return Task.FromResult(Snapshot(transactionId));
    }

    public Task InvalidateAsync(string transactionId, string reason)
    {
        lock (_gate)
        {
            var e = Get(transactionId);
            if (e.Tx.State is StagingState.Staged or StagingState.Approved)
            {
                e.Grant = null;
                e.Tx = e.Tx with { State = StagingState.Invalidated, UpdatedAt = _time.GetUtcNow(), ClassificationNotes = e.Tx.ClassificationNotes.Append("Invalidated: " + reason).ToList() };
            }
        }
        Persist(transactionId);
        Notify(transactionId);
        return Task.CompletedTask;
    }

    private StagedCommand NormalizeCommand(StagedCommand c)
    {
        var shell = c.Shell;
        var reason = c.ShellReason;
        var project = c.ProjectId is null ? null : _profile().FindProject(c.ProjectId);
        if (string.IsNullOrWhiteSpace(shell) || shell == "auto")
        {
            var r = ShellResolver.Resolve(c.Text, null, project?.DefaultShell ?? _profile().Settings.DefaultShell);
            shell = r.Shell; reason = r.Reason;
        }
        else
        {
            var n = ShellResolver.Normalize(shell);
            if (n is not null) shell = n;
            reason ??= "chosen explicitly";
        }
        var dir = string.IsNullOrWhiteSpace(c.WorkingDirectory) ? null : c.WorkingDirectory!.Trim();
        return c with { Shell = shell, ShellReason = reason, WorkingDirectory = dir };
    }

    private StagingTransaction Build(string id, int rev, StagingOrigin origin, StagedCommand cmd, string? ctxId,
        DateTimeOffset created, DateTimeOffset updated, DateTimeOffset expires, StagingState state)
    {
        var notes = CommandClassifier.Notes(cmd.Text).ToList();
        var findings = _privacy.Classify(cmd.Text, OwnerConfidential(cmd), PrivacyRouter.LocalDestination);
        if (findings.Sensitivity == Sensitivity.Secret) notes.Add($"Secret-like content detected ({findings.Findings.Count} finding(s)); values are never shown outside this review.");
        return new StagingTransaction(id, rev, origin, cmd, Fingerprint.Compute(cmd, rev), state, ComputeBlockers(cmd, ctxId, findings), notes, ctxId, created, updated, expires);
    }

    private List<Blocker> ComputeBlockers(StagedCommand cmd, string? ctxId, PrivacyDecision decision)
    {
        var blockers = new List<Blocker>();
        var profile = _profile();
        if (string.IsNullOrWhiteSpace(cmd.Text)) blockers.Add(new("empty-command", "The command is empty."));
        if (string.IsNullOrWhiteSpace(cmd.WorkingDirectory)) blockers.Add(new("unknown-directory", "Choose a working directory before Run."));
        else
        {
            var exists = ProbeDirectory(cmd.WorkingDirectory!);
            if (exists is null) blockers.Add(new("unknown-directory", "The working directory is unavailable (offline or too slow to check)."));
            else if (exists == false) blockers.Add(new("unknown-directory", "The working directory does not exist."));
        }

        var norm = ShellResolver.Normalize(cmd.Shell);
        if (norm is null) blockers.Add(new("unknown-shell", $"Shell '{cmd.Shell}' is not recognized."));
        else if (_findShell(norm) is null) blockers.Add(new("shell-unavailable", $"{norm} is not installed on this machine."));

        if (cmd.ProjectId is not null)
        {
            if (profile.FindProject(cmd.ProjectId) is null) blockers.Add(new("conflicting-project", $"Project '{cmd.ProjectId}' is not registered."));
            else if (!string.IsNullOrWhiteSpace(cmd.WorkingDirectory))
            {
                var other = profile.Projects.FirstOrDefault(p => p.Id != cmd.ProjectId && ProjectResolver.IsUnder(p.RootPath, cmd.WorkingDirectory!)
                    && !ProjectResolver.IsUnder(profile.FindProject(cmd.ProjectId)!.RootPath, cmd.WorkingDirectory!));
                if (other is not null) blockers.Add(new("conflicting-project", $"The directory belongs to project '{other.Id}', not '{cmd.ProjectId}'."));
            }
        }
        else if (ctxId is not null && _context?.TryGet(ctxId) is { } snap && snap.Project.Project is null && snap.Project.Candidates.Count > 1 && snap.Project.Confidence == Confidence.Guessed)
        {
            blockers.Add(new("conflicting-project", "Several projects match; pick one."));
        }
        if (decision.Sensitivity == Sensitivity.Secret)
            blockers.Add(new("secret-detected", "The command contains secret-like content. Remove it (use the credential authority) before Run."));
        return blockers;
    }

    /// <summary>Bounded existence check: null means the path could not be checked within a second (offline UNC or mapped drive).</summary>
    private static bool? ProbeDirectory(string path)
    {
        try
        {
            var t = Task.Run(() => Directory.Exists(path));
            return t.Wait(TimeSpan.FromSeconds(1)) ? t.Result : null;
        }
        catch (Exception) { return false; }
    }

    /// <summary>Owner-marked confidential: the command's project is listed, or its directory lies under a listed project's root.</summary>
    private bool OwnerConfidential(StagedCommand cmd)
    {
        var profile = _profile();
        var ids = profile.Privacy.ConfidentialProjectIds;
        if (ids is null || ids.Count == 0) return false;
        if (cmd.ProjectId is not null && ids.Contains(cmd.ProjectId, StringComparer.OrdinalIgnoreCase)) return true;
        if (string.IsNullOrWhiteSpace(cmd.WorkingDirectory)) return false;
        foreach (var id in ids)
            if (profile.FindProject(id) is { RootPath: { Length: > 0 } root } && ProjectResolver.IsUnder(root, cmd.WorkingDirectory!)) return true;
        return false;
    }

    private bool IsSensitive(StagedCommand cmd)
    {
        var d = _privacy.Classify(cmd.Text, OwnerConfidential(cmd), PrivacyRouter.LocalDestination);
        return d.Sensitivity is Sensitivity.Secret or Sensitivity.Confidential or Sensitivity.Uncertain;
    }

    private void EvictOld()
    {
        // Keep memory bounded: only the 50 most recent entries stay (the on-disk history keeps the rest).
        if (_entries.Count <= 100) return;
        foreach (var k in _entries.OrderByDescending(kv => kv.Value.Tx.CreatedAt).Skip(60).Where(kv => kv.Value.Tx.State != StagingState.Running).Select(kv => kv.Key).ToList())
            _entries.Remove(k);
    }

    // ---------- central run arming (hardware sources need two presses; enforced in the MasterShell run path) ----------

    public static readonly TimeSpan RunArmWindow = TimeSpan.FromSeconds(4);
    private sealed record RunArm(string TransactionId, string Fingerprint, DateTimeOffset Expires);
    private RunArm? _runArm;

    public void ArmRun(string transactionId)
    {
        lock (_gate)
            _runArm = _entries.TryGetValue(transactionId, out var e) ? new RunArm(transactionId, e.Tx.Fingerprint, _time.GetUtcNow() + RunArmWindow) : null;
    }

    public void DisarmRun() { lock (_gate) _runArm = null; }

    /// <summary>True once, only for the armed transaction at its current fingerprint inside the window. Always clears the arm.</summary>
    public bool ConsumeRunArm(string transactionId)
    {
        lock (_gate)
        {
            var a = _runArm; _runArm = null;
            return a is not null && a.TransactionId == transactionId && a.Expires > _time.GetUtcNow()
                && _entries.TryGetValue(transactionId, out var e) && e.Tx.Fingerprint == a.Fingerprint;
        }
    }

    // ---------- approval / run ----------

    public Task<ApprovalGrant> ApproveAsync(string transactionId, string fingerprint, string grantedVia, CancellationToken cancellationToken)
    {
        if (!AllowedGrantVia.Contains(grantedVia)) throw new StagingException("via", $"'{grantedVia}' cannot grant approval for a staged command.");
        ApprovalGrant grant;
        var pre = PreProbe(transactionId);
        lock (_gate)
        {
            var e = Get(transactionId);
            Refresh(e);
            var tx = e.Tx;
            if (tx.State == StagingState.Expired) throw new StagingException("expired", "This staging expired. Review and stage it again.");
            if (tx.State != StagingState.Staged && tx.State != StagingState.Approved) throw new StagingException("state", $"A {tx.State} transaction cannot be approved.");
            if (!string.Equals(tx.Fingerprint, fingerprint, StringComparison.OrdinalIgnoreCase)) throw new StagingException("fingerprint-mismatch", "The command changed since it was reviewed.");
            if (tx.Blockers.Count > 0) throw new StagingException("blocked", "Resolve the blockers first: " + string.Join("; ", tx.Blockers.Select(b => b.Code)));
            RecheckBlockersLocked(e, pre);
            if (e.Tx.Blockers.Count > 0) throw new StagingException("blocked", "Resolve the blockers first: " + string.Join("; ", e.Tx.Blockers.Select(b => b.Code)));
            grant = new ApprovalGrant(transactionId, tx.Fingerprint, grantedVia, _time.GetUtcNow(), tx.ExpiresAt);
            e.Grant = grant;
            e.Tx = tx with { State = StagingState.Approved, UpdatedAt = grant.GrantedAt };
        }
        Persist(transactionId);
        Notify(transactionId);
        return Task.FromResult(grant);
    }

    /// <summary>True only for an approved, unexpired transaction whose grant matches the current fingerprint.</summary>
    public bool HasCurrentGrant(string transactionId)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(transactionId, out var e)) return false;
            Refresh(e);
            return e.Tx.State == StagingState.Approved && e.Grant is { } g && g.Fingerprint == e.Tx.Fingerprint && g.ExpiresAt > _time.GetUtcNow();
        }
    }

    public async Task<ResultCapture> RunAsync(ExecutionRequest request, CancellationToken cancellationToken)
    {
        var id = request.TransactionId;
        var pre = PreProbe(id);
        StagedCommand cmd; int rev; string shellExe; bool sensitiveCmd; string fingerprint; CancellationTokenSource cts; bool ownerConf;
        lock (_gate)
        {
            var e = Get(id);
            Refresh(e);
            var tx = e.Tx;
            if (tx.State == StagingState.Expired) throw new StagingException("expired", "The approval expired. Review and approve again.");
            if (tx.State != StagingState.Approved || e.Grant is null) throw new StagingException("no-grant", "Run needs a current approval.");
            var g = e.Grant;
            if (request.Grant.TransactionId != id || request.Grant.Fingerprint != tx.Fingerprint || g.Fingerprint != tx.Fingerprint || g.GrantedAt != request.Grant.GrantedAt)
                throw new StagingException("fingerprint-mismatch", "The approval does not match the current command.");
            if (g.ExpiresAt <= _time.GetUtcNow()) throw new StagingException("expired", "The approval expired.");
            RecheckBlockersLocked(e, pre);
            if (e.Tx.Blockers.Count > 0) throw new StagingException("blocked", "Blocked: " + string.Join("; ", e.Tx.Blockers.Select(b => b.Code)));
            tx = e.Tx;
            e.Grant = null; // single use
            e.Tx = tx with { State = StagingState.Running, UpdatedAt = _time.GetUtcNow() };
            cmd = tx.Command; rev = tx.Revision; fingerprint = tx.Fingerprint; sensitiveCmd = e.Sensitive; ownerConf = OwnerConfidential(cmd);
            shellExe = _findShell(ShellResolver.Normalize(cmd.Shell)!)!;
            cts = e.RunCts = new CancellationTokenSource();
        }
        Notify(id);

        ProcessOutcome outcome;
        string? tempScript = null;
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cts.Token, cancellationToken);
            var spec = BuildSpec(shellExe, ShellResolver.Normalize(cmd.Shell)!, cmd, id, rev, request.Timeout, out tempScript);
            outcome = await _runner.RunAsync(spec, linked.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            outcome = new ProcessOutcome(null, false, false, "", ex.Message, 0, false, TimeSpan.Zero, ex.Message);
        }
        finally
        {
            // The script file is our own transient copy of the approved text: it exists only while the process runs.
            if (tempScript is not null) { try { File.Delete(tempScript); } catch (Exception) { } }
        }

        var finished = _time.GetUtcNow();
        ResultCapture result;
        string fullText;
        var sensitive = sensitiveCmd;
        var withErrors = false;
        try
        {
            var decision = _privacy.Classify(outcome.Stdout + "\n" + outcome.Stderr, false, PrivacyRouter.LocalDestination);
            sensitive = sensitiveCmd || decision.Sensitivity is Sensitivity.Secret or Sensitivity.Confidential or Sensitivity.Uncertain;
            string Prep(string x) => sensitive ? _privacy.RedactForStorage(x, ownerConf) : x;
            var stdoutAll = Prep(outcome.Stdout);
            var stderrAll = Prep(outcome.Stderr + (outcome.StartError is not null && outcome.Stderr.Length == 0 ? "[start failed] " + outcome.StartError : ""));
            var max = Math.Max(1024, request.MaxOutputBytes);
            var stdoutPrev = TruncateUtf8(stdoutAll, max, out var t1);
            var stderrPrev = TruncateUtf8(stderrAll, max, out var t2);
            var truncated = t1 || t2 || outcome.CaptureTruncated;
            // What the Dashboard serves and what Copy puts on the clipboard stays bounded; the full capture lives in the history file only.
            fullText = stdoutPrev + (stderrPrev.Length > 0 ? "\n" + stderrPrev : "");
            withErrors = outcome.ExitCode == 0 && !outcome.TimedOut && !outcome.Cancelled && stderrAll.Trim().Length > 0 && cmd.Shell != Shells.Cmd;

            string? fullPath = null;
            try
            {
                Directory.CreateDirectory(_root.History);
                var path = Path.Combine(_root.History, $"{id}-r{rev}.output.txt");
                var full = $"# exit={(outcome.ExitCode?.ToString() ?? "none")} timedOut={outcome.TimedOut} cancelled={outcome.Cancelled} totalBytes={outcome.TotalBytes}{(sensitive ? " redacted=true" : "")}\n# stdout\n{stdoutAll}\n# stderr\n{stderrAll}\n";
                File.WriteAllText(path, full, new UTF8Encoding(false));
                fullPath = path;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _diag.Record(DiagnosticLevel.Warning, "staging", "staging.output-not-saved", "The full output file could not be written: " + ex.GetType().Name);
            }
            result = new ResultCapture(id, outcome.ExitCode, outcome.TimedOut, outcome.Cancelled, stdoutPrev, stderrPrev, truncated, outcome.TotalBytes, outcome.Duration, finished, fullPath);
        }
        catch (Exception ex)
        {
            // Post-processing must never leave the transaction Running.
            fullText = "";
            result = new ResultCapture(id, outcome.ExitCode, outcome.TimedOut, outcome.Cancelled, "", "[output could not be processed: " + ex.GetType().Name + "]", true, outcome.TotalBytes, outcome.Duration, finished, null);
        }

        lock (_gate)
        {
            var e = Get(id);
            var state = outcome.Cancelled ? StagingState.Cancelled
                : outcome.StartError is not null || outcome.TimedOut || outcome.ExitCode != 0 ? StagingState.Failed
                : StagingState.Succeeded;
            e.Result = result;
            e.FullOutputText = fullText;
            e.RunCts = null;
            var notes = e.Tx.ClassificationNotes;
            if (withErrors) notes = notes.Append("Succeeded with errors: the script reported errors on stderr but its final status was success. Review the output.").ToList();
            e.Tx = e.Tx with { State = state, UpdatedAt = finished, ClassificationNotes = notes };
        }
        cts.Dispose();
        try
        {
            _history.Append(new
            {
                kind = "execution", at = finished, transactionId = id, revision = rev, projectId = cmd.ProjectId, shell = cmd.Shell,
                commandPreview = _privacy.RedactForStorage(cmd.Text.Length > 160 ? cmd.Text[..160] + "…" : cmd.Text, ownerConf),
                exitCode = outcome.ExitCode, outcome.TimedOut, outcome.Cancelled, truncated = result.Truncated, totalBytes = outcome.TotalBytes,
                durationMs = (long)outcome.Duration.TotalMilliseconds, fullOutputPath = result.FullOutputPath, redacted = sensitive, fingerprint,
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        Persist(id);
        Notify(id);
        return result;
    }

    /// <summary>Marker the run epilogue uses; documented so tests can assert it.</summary>
    internal const string PowerShellEpilogue =
        "\r\n$__lcjOk = $?; $__lcjEc = $LASTEXITCODE\r\nif (-not $__lcjOk) { if ($__lcjEc) { exit $__lcjEc } else { exit 1 } } elseif ($__lcjEc) { exit $__lcjEc }\r\n";

    private ProcessSpec BuildSpec(string exe, string shell, StagedCommand cmd, string id, int rev, TimeSpan timeout, out string scriptPath)
    {
        Directory.CreateDirectory(_root.Staging);
        if (shell == Shells.Cmd)
        {
            var path = Path.Combine(_root.Staging, $"{id}-r{rev}.cmd");
            if (path.IndexOfAny(new[] { '&', '|', '<', '>', '^', '%', '!', '(', ')', '"' }) >= 0)
                throw new StagingException("unsafe-path", "The data folder path contains characters cmd cannot run safely. Use a data root without & | < > ^ % ! ( ) or quotes.");
            // Non-ASCII text must run as approved: write UTF-8 and switch the batch code page to match.
            File.WriteAllText(path, "@chcp 65001>nul\r\n" + cmd.Text.Replace("\r\n", "\n").Replace("\n", "\r\n"), new UTF8Encoding(false));
            scriptPath = path;
            return new ProcessSpec(exe, Array.Empty<string>(), cmd.WorkingDirectory, null, timeout) { RawArguments = $"/d /s /q /c \"\"{path}\"\"" };
        }
        // A script file keeps multi-line commands exact. An epilogue turns the final status into the process exit code:
        // a failing native command or a failed last statement no longer reports success.
        var script = Path.Combine(_root.Staging, $"{id}-r{rev}.ps1");
        const string prelude = "$OutputEncoding=[Console]::OutputEncoding=[System.Text.UTF8Encoding]::new($false)\r\n";
        File.WriteAllText(script, prelude + cmd.Text.Replace("\r\n", "\n").Replace("\n", "\r\n") + PowerShellEpilogue, new UTF8Encoding(true));
        scriptPath = script;
        return new ProcessSpec(exe, new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script }, cmd.WorkingDirectory, null, timeout);
    }

    /// <summary>Blockers computed before taking the lock (filesystem probes), tagged with the fingerprint they were computed for.</summary>
    private (string Fingerprint, List<Blocker> Blockers)? PreProbe(string id)
    {
        StagingTransaction tx;
        lock (_gate) { if (!_entries.TryGetValue(id, out var e)) return null; tx = e.Tx; }
        var d = _privacy.Classify(tx.Command.Text, OwnerConfidential(tx.Command), PrivacyRouter.LocalDestination);
        return (tx.Fingerprint, ComputeBlockers(tx.Command, tx.ContextSnapshotId, d));
    }

    private void RecheckBlockersLocked(Entry e, (string Fingerprint, List<Blocker> Blockers)? pre = null)
    {
        if (pre is { } p && p.Fingerprint == e.Tx.Fingerprint) { e.Tx = e.Tx with { Blockers = p.Blockers }; return; }
        var d = _privacy.Classify(e.Tx.Command.Text, OwnerConfidential(e.Tx.Command), PrivacyRouter.LocalDestination);
        e.Tx = e.Tx with { Blockers = ComputeBlockers(e.Tx.Command, e.Tx.ContextSnapshotId, d) };
    }

    public Task CancelAsync(string transactionId, CancellationToken cancellationToken)
    {
        CancellationTokenSource? cts = null;
        lock (_gate)
        {
            var e = Get(transactionId);
            if (e.Tx.State == StagingState.Running) cts = e.RunCts;
            else if (e.Tx.State is StagingState.Staged or StagingState.Approved or StagingState.Invalidated or StagingState.Expired or StagingState.Draft)
            {
                e.Grant = null;
                e.Tx = e.Tx with { State = StagingState.Cancelled, UpdatedAt = _time.GetUtcNow() };
            }
        }
        try { cts?.Cancel(); } catch (ObjectDisposedException) { }
        Persist(transactionId);
        Notify(transactionId);
        return Task.CompletedTask;
    }

    public Task<StagingTransaction?> GetAsync(string transactionId, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(transactionId, out var e)) return Task.FromResult<StagingTransaction?>(null);
            Refresh(e);
            return Task.FromResult<StagingTransaction?>(e.Tx);
        }
    }

    public Task<IReadOnlyList<StagingTransaction>> ListActiveAsync(CancellationToken cancellationToken) => Task.FromResult(List());

    public IReadOnlyList<StagingTransaction> List()
    {
        lock (_gate)
        {
            foreach (var e in _entries.Values) Refresh(e);
            return _entries.Values.Select(e => e.Tx).OrderByDescending(t => t.UpdatedAt).Take(50).ToList();
        }
    }

    /// <summary>Cancels every running command (host shutdown) so no child process is orphaned.</summary>
    public void CancelAll()
    {
        List<CancellationTokenSource> running;
        lock (_gate) running = _entries.Values.Where(e => e.Tx.State == StagingState.Running && e.RunCts is not null).Select(e => e.RunCts!).ToList();
        foreach (var c in running) { try { c.Cancel(); } catch (ObjectDisposedException) { } }
    }

    /// <summary>Number of commands currently running.</summary>
    public int RunningCount { get { lock (_gate) return _entries.Values.Count(e => e.Tx.State == StagingState.Running); } }

    /// <summary>Newest transaction that already has a result (Copy/Return pick this; never a staged item).</summary>
    public StagingTransaction? LatestWithResult()
    {
        lock (_gate) return _entries.Values.Where(e => e.Result is not null).OrderByDescending(e => e.Result!.FinishedAt).Select(e => e.Tx).FirstOrDefault();
    }

    public StagingTransaction? Latest() => List().FirstOrDefault(t => t.State is StagingState.Staged or StagingState.Approved) ?? List().FirstOrDefault();

    public ResultCapture? GetResult(string transactionId)
    {
        lock (_gate) return _entries.TryGetValue(transactionId, out var e) ? e.Result : null;
    }

    public ApprovalGrant? GetGrant(string transactionId)
    {
        lock (_gate) return _entries.TryGetValue(transactionId, out var e) && HasCurrentGrantUnlocked(e) ? e.Grant : null;
    }

    private bool HasCurrentGrantUnlocked(Entry e) => e.Tx.State == StagingState.Approved && e.Grant is not null && e.Grant.Fingerprint == e.Tx.Fingerprint;

    /// <summary>Text to copy: redacted when sensitive, never the raw capture of a sensitive command.</summary>
    public string? GetResultText(string transactionId)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(transactionId, out var e) || e.Result is null) return null;
            return e.FullOutputText ?? (e.Result.StdoutPreview + (e.Result.StderrPreview.Length > 0 ? "\n" + e.Result.StderrPreview : ""));
        }
    }

    public Task OpenInTerminalAsync(string transactionId, CancellationToken cancellationToken)
    {
        StagedCommand cmd;
        lock (_gate) { var e = Get(transactionId); Refresh(e); cmd = e.Tx.Command; }
        if (string.IsNullOrWhiteSpace(cmd.WorkingDirectory) || !Directory.Exists(cmd.WorkingDirectory))
            throw new StagingException("unknown-directory", "Choose an existing working directory first.");
        // Put the exact command on the clipboard first, then open the terminal. The command is never typed or sent.
        _clipboard.SetText(cmd.Text);
        _launcher.OpenTerminal(cmd.WorkingDirectory!);
        _diag.Record(DiagnosticLevel.Info, "staging", "staging.open-terminal", "Opened a terminal; the command is on the clipboard for the owner to paste.");
        _bus.Publish("staging.terminal-opened", new { transactionId }, persist: true);
        return Task.CompletedTask;
    }

    /// <summary>Re-evaluates staged items after the profile changed: a changed or removed project voids approval.</summary>
    public void OnProfileReloaded(Dictionary<string, string?> projectRootsBefore)
    {
        var profile = _profile();
        foreach (var tx in List().Where(t => t.State is StagingState.Staged or StagingState.Approved))
        {
            var p = tx.Command.ProjectId;
            if (p is null) continue;
            var now = profile.FindProject(p);
            if (now is null || (projectRootsBefore.TryGetValue(p, out var before) && !string.Equals(before, now.RootPath, StringComparison.OrdinalIgnoreCase)))
                InvalidateAsync(tx.TransactionId, "project registration changed").GetAwaiter().GetResult();
        }
    }

    // ---------- internals ----------

    private Entry Get(string id) => _entries.TryGetValue(id, out var e) ? e : throw new StagingException("not-found", $"No staged transaction '{id}'.");

    private StagingTransaction Snapshot(string id) { lock (_gate) return _entries[id].Tx; }

    private void Refresh(Entry e)
    {
        if (e.Tx.State is StagingState.Staged or StagingState.Approved && _time.GetUtcNow() >= e.Tx.ExpiresAt)
        {
            e.Grant = null;
            e.Tx = e.Tx with { State = StagingState.Expired, UpdatedAt = _time.GetUtcNow() };
        }
    }

    private void Notify(string id)
    {
        try { Changed?.Invoke(this, id); } catch { }
        _bus.Publish("staging.changed", new { transactionId = id });
    }

    internal static string TruncateUtf8(string s, int maxBytes, out bool truncated)
    {
        truncated = false;
        if (Encoding.UTF8.GetByteCount(s) <= maxBytes) return s;
        truncated = true;
        var sb = new StringBuilder();
        var bytes = 0;
        foreach (var rune in s.EnumerateRunes())
        {
            var n = rune.Utf8SequenceLength;
            if (bytes + n > maxBytes) break;
            sb.Append(rune.ToString());
            bytes += n;
        }
        return sb.ToString();
    }

    // ---------- persistence (redacted when sensitive; restart never revives approval) ----------

    private void Persist(string id)
    {
        try
        {
            StagingTransaction tx; ResultCapture? result; bool sensitive;
            lock (_gate) { var e = _entries[id]; tx = e.Tx; result = e.Result; sensitive = e.Sensitive; }
            var stored = sensitive ? tx with { Command = tx.Command with { Text = _privacy.RedactForStorage(tx.Command.Text, OwnerConfidential(tx.Command)) } } : tx;
            Directory.CreateDirectory(_root.Staging);
            LogiJson.WriteAllTextAtomic(Path.Combine(_root.Staging, id + ".json"), JsonSerializer.Serialize(new { transaction = stored, result, sensitive }, LogiJson.Indented));
        }
        catch (IOException ex) { _diag.Record(DiagnosticLevel.Warning, "staging", "staging.persist-failed", ex.Message); }
    }

    public int LoadPersisted()
    {
        var n = 0;
        if (!Directory.Exists(_root.Staging)) return 0;
        foreach (var f in Directory.EnumerateFiles(_root.Staging, "*.json").OrderByDescending(File.GetLastWriteTimeUtc).Take(50))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(f));
                var tx = doc.RootElement.GetProperty("transaction").Deserialize<StagingTransaction>(LogiJson.Options);
                if (tx is null) continue;
                var result = doc.RootElement.TryGetProperty("result", out var r) && r.ValueKind == JsonValueKind.Object ? r.Deserialize<ResultCapture>(LogiJson.Options) : null;
                var sensitive = doc.RootElement.TryGetProperty("sensitive", out var s) && s.ValueKind == JsonValueKind.True;
                if (tx.State is StagingState.Staged or StagingState.Approved or StagingState.Running or StagingState.Draft)
                    tx = tx with { State = StagingState.Expired }; // a restart voids every unfinished staging
                lock (_gate) _entries[tx.TransactionId] = new Entry { Tx = tx, Result = result, Sensitive = sensitive };
                n++;
            }
            catch (Exception ex) when (ex is JsonException or IOException or KeyNotFoundException)
            {
                _diag.Record(DiagnosticLevel.Warning, "staging", "staging.load-skipped", $"Skipped unreadable staging file {Path.GetFileName(f)}.");
            }
        }
        return n;
    }
}
