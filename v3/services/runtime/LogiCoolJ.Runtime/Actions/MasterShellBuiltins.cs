using LogiCoolJ.Contracts.Runtime;
using LogiCoolJ.Runtime.Context;
using LogiCoolJ.Runtime.Diagnostics;
using LogiCoolJ.Runtime.Profile;
using LogiCoolJ.Runtime.Staging;

namespace LogiCoolJ.Runtime.Actions;

/// <summary>
/// MasterShell flow: capture (clipboard -> context -> stage) -> review -> run (current grant only) -> copy / return.
/// Nothing here approves anything: grants come only from the Dashboard Approve action or a hardware Choose on a reviewed item.
/// </summary>
public sealed class MasterShellBuiltins
{
    private readonly ContextService _context;
    private readonly StagingService _staging;
    private readonly Func<ProfileData> _profile;
    private readonly IClipboardAccess _clipboard;
    private readonly DiagnosticsService _diag;

    public MasterShellBuiltins(ContextService context, StagingService staging, Func<ProfileData> profile, IClipboardAccess clipboard, DiagnosticsService diag)
    {
        _context = context; _staging = staging; _profile = profile; _clipboard = clipboard; _diag = diag;
    }

    public void Register(BuiltinRegistry registry)
    {
        registry.Register(BuiltinIds.MasterShellCapture, CaptureAsync);
        registry.Register(BuiltinIds.MasterShellRun, RunAsync);
        registry.Register(BuiltinIds.MasterShellCopyResult, CopyResultAsync);
        registry.Register(BuiltinIds.MasterShellReturnToSource, ReturnToSourceAsync);
        registry.Register(BuiltinIds.MasterShellOpenTerminal, OpenTerminalAsync);
        registry.Register(BuiltinIds.MasterShellCancel, CancelAsync);
    }

    private static InvocationResult R(InvocationRequest q, InvocationOutcome o, string m, string? tx = null, string? rr = null) => new(q.ActionId, o, m, tx, rr);

    public async Task<InvocationResult> CaptureAsync(InvocationRequest req, IReadOnlyDictionary<string, string> p, CancellationToken ct)
    {
        var explicitProject = p.GetValueOrDefault("projectId");
        var snap = await _context.CaptureAsync(new ContextCaptureOptions(true, false, explicitProject), ct).ConfigureAwait(false);
        var text = snap.Clipboard?.Text;
        if (snap.Clipboard?.Busy == true) return R(req, InvocationOutcome.Failed, "The clipboard is busy (another app is using it). Try again in a moment.");
        if (string.IsNullOrWhiteSpace(text)) return R(req, InvocationOutcome.Failed, "The clipboard has no text to stage.");

        var profile = _profile();
        var project = snap.Project.Project;
        var projectRecord = project is null ? null : profile.FindProject(project.ProjectId);
        var dir = p.GetValueOrDefault("workingDirectory") ?? projectRecord?.RootPath;
        var shell = ShellResolver.Resolve(text, p.GetValueOrDefault("shell"), projectRecord?.DefaultShell ?? profile.Settings.DefaultShell);
        var cmd = new StagedCommand(text, shell.Shell, shell.Reason, dir, project?.ProjectId, snap.ReturnTarget);
        var tx = await _staging.StageAsync(StagingOrigin.Clipboard, cmd, snap.SnapshotId, ct).ConfigureAwait(false);
        // Staged only. A copied command never runs from here, even when it looks read-only.
        var blocked = tx.Blockers.Count > 0 ? $" Blocked until resolved: {string.Join(", ", tx.Blockers.Select(b => b.Code))}." : "";
        return R(req, tx.Blockers.Count > 0 ? InvocationOutcome.NeedsReview : InvocationOutcome.Staged, "Staged for review." + blocked, tx.TransactionId);
    }

    public async Task<InvocationResult> RunAsync(InvocationRequest req, IReadOnlyDictionary<string, string> p, CancellationToken ct)
    {
        // The arming and explicit-transaction rules live here, in the one run path every source goes through.
        if (req.Source is InvocationSource.Recipe or InvocationSource.Routine)
            return R(req, InvocationOutcome.Blocked, "A recipe or routine can never run a staged command; run it from the Dashboard or arm it on the keypad.");
        var id = p.GetValueOrDefault("transactionId");
        if (string.IsNullOrWhiteSpace(id)) return R(req, InvocationOutcome.Failed, "Select a staged item first; Run needs an explicit transaction.");
        if (!_staging.HasCurrentGrant(id)) return R(req, InvocationOutcome.NeedsReview, "No current approval for this exact command. Review and approve it first.", id);
        if (req.Source is InvocationSource.Keypad or InvocationSource.Dialpad && !_staging.ConsumeRunArm(id))
        {
            _staging.ArmRun(id);
            return R(req, InvocationOutcome.NeedsReview, "Armed. Press again within a few seconds to run it.", id);
        }
        var tx = (await _staging.GetAsync(id, ct).ConfigureAwait(false))!;
        var grant = _staging.GetGrant(id)!;
        var s = _profile().Settings;
        try
        {
            var res = await _staging.RunAsync(new ExecutionRequest(id, grant, TimeSpan.FromSeconds(s.DefaultTimeoutSeconds), s.MaxOutputBytes), ct).ConfigureAwait(false);
            var ok = res.ExitCode == 0 && !res.TimedOut && !res.Cancelled;
            var msg = res.TimedOut ? "Timed out." : res.Cancelled ? "Cancelled." : ok ? "Finished." : $"Exited with {res.ExitCode?.ToString() ?? "no exit code"}.";
            return R(req, ok ? InvocationOutcome.Done : InvocationOutcome.Failed, msg, id, res.FullOutputPath);
        }
        catch (StagingException ex)
        {
            return R(req, ex.Code is "expired" or "fingerprint-mismatch" or "no-grant" ? InvocationOutcome.NeedsReview : InvocationOutcome.Blocked, ex.Message, id);
        }
    }

    public Task<InvocationResult> CopyResultAsync(InvocationRequest req, IReadOnlyDictionary<string, string> p, CancellationToken ct)
    {
        // Copy prefers the newest transaction that actually has a result, never a merely staged one.
        var id = p.GetValueOrDefault("transactionId") ?? _staging.LatestWithResult()?.TransactionId;
        var text = id is null ? null : _staging.GetResultText(id);
        if (text is null) return Task.FromResult(R(req, InvocationOutcome.Failed, "There is no result to copy yet.", id));
        _clipboard.SetText(text);
        return Task.FromResult(R(req, InvocationOutcome.Done, "Result copied (redacted when it contained secret-like content).", id));
    }

    public async Task<InvocationResult> ReturnToSourceAsync(InvocationRequest req, IReadOnlyDictionary<string, string> p, CancellationToken ct)
    {
        // Focus changes only on a deliberate owner action: Dashboard or hardware, never a recipe or routine.
        if (req.Source is InvocationSource.Recipe or InvocationSource.Routine)
            return R(req, InvocationOutcome.Blocked, "Return to source needs a deliberate owner action.");
        var id = p.GetValueOrDefault("transactionId");
        var tx = id is null ? null : await _staging.GetAsync(id, ct).ConfigureAwait(false);
        if (tx is null) return R(req, InvocationOutcome.Failed, "Select an item to return to.");
        var target = tx.Command.ReturnTarget;
        if (await _context.VerifyReturnTargetAsync(target, ct).ConfigureAwait(false) && await _context.ActivateAsync(target, ct).ConfigureAwait(false))
            return R(req, InvocationOutcome.Done, $"Returned to {target.Window!.ProcessName}.", id);
        var text = _staging.GetResultText(tx.TransactionId);
        if (text is null) return R(req, InvocationOutcome.Failed, "The source window is no longer verified and there is no result to copy.", id);
        _clipboard.SetText(text);
        return R(req, InvocationOutcome.Done, "The source is not verified; the result was copied instead (copy-only).", id);
    }

    public async Task<InvocationResult> OpenTerminalAsync(InvocationRequest req, IReadOnlyDictionary<string, string> p, CancellationToken ct)
    {
        var id = p.GetValueOrDefault("transactionId");
        if (id is null) return R(req, InvocationOutcome.Failed, "Select a staged item first.");
        try
        {
            await _staging.OpenInTerminalAsync(id, ct).ConfigureAwait(false);
            return R(req, InvocationOutcome.Done, "Terminal opened; the command is on the clipboard. Paste it yourself.", id);
        }
        catch (Exception ex) when (ex is StagingException or IOException)
        {
            return R(req, InvocationOutcome.Failed, ex.Message, id);
        }
    }

    public async Task<InvocationResult> CancelAsync(InvocationRequest req, IReadOnlyDictionary<string, string> p, CancellationToken ct)
    {
        var id = p.GetValueOrDefault("transactionId");
        if (id is null) return R(req, InvocationOutcome.Failed, "Select an item to cancel.");
        try { await _staging.CancelAsync(id, ct).ConfigureAwait(false); }
        catch (StagingException ex) { return R(req, InvocationOutcome.Failed, ex.Message, id); }
        return R(req, InvocationOutcome.Done, "Cancelled.", id);
    }
}
