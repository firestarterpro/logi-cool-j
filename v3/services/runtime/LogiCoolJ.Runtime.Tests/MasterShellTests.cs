using LogiCoolJ.Contracts.Runtime;
using LogiCoolJ.Runtime.Context;
using LogiCoolJ.Runtime.Staging;
using Xunit;

namespace LogiCoolJ.Runtime.Tests;

public class ContextTests
{
    private static ProjectResolver Resolver(Rig rig) => rig.Rt.Projects;

    [Fact]
    public async Task Explicit_beats_path_beats_title_beats_picker()
    {
        await using var rig = await Rig.CreateAsync();
        var r = Resolver(rig);
        var win = new WindowRef(1, 2, "WindowsTerminal", "pwsh - beta", DateTimeOffset.UtcNow);
        var explicitRes = r.Resolve(win, Path.Combine(rig.BetaDir, "x"), "example-alpha");
        Assert.Equal("example-alpha", explicitRes.Project!.ProjectId); Assert.Equal(Confidence.Explicit, explicitRes.Confidence);
        var pathRes = r.Resolve(win, Path.Combine(rig.AlphaDir, "src"), null);
        Assert.Equal("example-alpha", pathRes.Project!.ProjectId); Assert.Equal(Confidence.Verified, pathRes.Confidence);
        var titleRes = r.Resolve(win, null, null);
        Assert.Equal("example-beta", titleRes.Project!.ProjectId);
        var none = r.Resolve(new WindowRef(1, 2, "x", "Untitled", DateTimeOffset.UtcNow), null, null);
        Assert.Null(none.Project); Assert.Equal(2, none.Candidates.Count);
        var both = r.Resolve(new WindowRef(1, 2, "x", "alpha and beta compare", DateTimeOffset.UtcNow), null, null);
        Assert.Null(both.Project); Assert.Equal(Confidence.Guessed, both.Confidence); Assert.Equal(2, both.Candidates.Count);
    }

    [Fact]
    public async Task Sibling_folder_with_the_same_prefix_is_not_inside_the_root()
    {
        await using var rig = await Rig.CreateAsync();
        Assert.Null(Resolver(rig).Resolve(null, rig.AlphaDir + "-copy\\src", null).Project);
        Assert.True(ProjectResolver.IsUnder(rig.AlphaDir, rig.AlphaDir));
    }

    [Fact]
    public async Task Capture_is_on_demand_and_never_makes_our_own_window_the_source()
    {
        await using var rig = await Rig.CreateAsync();
        rig.Clip.Text = "Get-Date";
        rig.Windows.Foreground = rig.Windows.Add(99, 999_999, "LogiCoolJ.Host", "Logi Cool J");
        var own = await rig.Rt.Context.CaptureAsync(new ContextCaptureOptions(true, false, null), default);
        Assert.Null(own.Foreground);
        Assert.Equal(Confidence.Unknown, own.ReturnTarget.Confidence);
        rig.Windows.Foreground = rig.Windows.Add(5, 50, "WindowsTerminal", "alpha - terminal");
        var snap = await rig.Rt.Context.CaptureAsync(new ContextCaptureOptions(true, false, null), default);
        Assert.Equal("terminal", snap.ReturnTarget.SourceKind);
        Assert.Equal(Confidence.Verified, snap.ReturnTarget.Confidence);
        Assert.Equal("example-alpha", snap.Project.Project!.ProjectId);
        Assert.Equal(8, snap.Clipboard!.Length);
        Assert.Equal(64, snap.Clipboard.Sha256.Length);
    }

    [Fact]
    public async Task Return_target_verification_needs_same_hwnd_and_a_live_process()
    {
        await using var rig = await Rig.CreateAsync();
        var w = rig.Windows.Add(7, 70, "codex", "chat");
        var target = new ReturnTarget(w, "codex", null, Confidence.Verified);
        Assert.True(await rig.Rt.Context.VerifyReturnTargetAsync(target, default));
        Assert.False(await rig.Rt.Context.VerifyReturnTargetAsync(target with { Window = w with { ProcessId = 71 } }, default)); // pid reused by another process
        Assert.False(await rig.Rt.Context.VerifyReturnTargetAsync(target with { Confidence = Confidence.Guessed }, default));
        rig.Windows.Alive.Remove(7);
        Assert.False(await rig.Rt.Context.VerifyReturnTargetAsync(target, default));
        Assert.False(await rig.Rt.Context.ActivateAsync(target, default));
        Assert.Empty(rig.Windows.Activated);
    }
}

public class MasterShellFlowTests
{
    private static Task<InvocationResult> Invoke(Rig rig, string id, InvocationSource src = InvocationSource.Dashboard, Dictionary<string, string>? args = null) =>
        rig.Rt.Invoker.InvokeAsync(new InvocationRequest(id, src, args, null), default);

    [Fact]
    public async Task Llm_copied_command_is_staged_and_never_auto_run_even_when_it_looks_read_only()
    {
        await using var rig = await Rig.CreateAsync();
        rig.Windows.Foreground = rig.Windows.Add(5, 50, "WindowsTerminal", "alpha - shell");
        rig.Clip.Text = "Get-ChildItem | Select-Object -First 3";
        var r = await Invoke(rig, "mastershell.capture", InvocationSource.Keypad);
        Assert.Equal(InvocationOutcome.Staged, r.Outcome);
        var tx = (await rig.Rt.Staging.GetAsync(r.TransactionId!, default))!;
        Assert.Equal(StagingState.Staged, tx.State);
        Assert.Equal(StagingOrigin.Clipboard, tx.Origin);
        Assert.Equal("example-alpha", tx.Command.ProjectId);
        Assert.Equal(rig.AlphaDir, tx.Command.WorkingDirectory);
        Assert.Contains(tx.ClassificationNotes, n => n.Contains("advisory", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(0, rig.Runner.Count);

        var run = await Invoke(rig, "mastershell.run", args: new() { ["transactionId"] = tx.TransactionId });
        Assert.Equal(InvocationOutcome.NeedsReview, run.Outcome);
        Assert.Equal(0, rig.Runner.Count);
    }

    [Fact]
    public async Task Capture_with_unknown_project_blocks_until_resolved()
    {
        await using var rig = await Rig.CreateAsync();
        rig.Clip.Text = "Get-Date";
        var r = await Invoke(rig, "mastershell.capture");
        Assert.Equal(InvocationOutcome.NeedsReview, r.Outcome);
        var tx = (await rig.Rt.Staging.GetAsync(r.TransactionId!, default))!;
        Assert.Contains(tx.Blockers, b => b.Code == "unknown-directory");
        // Picking the project explicitly resolves the directory.
        var r2 = await Invoke(rig, "mastershell.capture", args: new() { ["projectId"] = "example-alpha" });
        Assert.Equal(InvocationOutcome.Staged, r2.Outcome);
    }

    [Fact]
    public async Task Pwsh_marker_in_copied_text_selects_powershell_7_for_the_stage()
    {
        await using var rig = await Rig.CreateAsync();
        rig.Clip.Text = "#Requires -Version 7.0\nGet-Date";
        var r = await Invoke(rig, "mastershell.capture", args: new() { ["projectId"] = "example-alpha" });
        var tx = (await rig.Rt.Staging.GetAsync(r.TransactionId!, default))!;
        Assert.Equal(Shells.PowerShell7, tx.Command.Shell);
        Assert.Contains("#Requires", tx.Command.ShellReason);
    }

    [Fact]
    public async Task Empty_clipboard_stages_nothing()
    {
        await using var rig = await Rig.CreateAsync();
        rig.Clip.Text = "  ";
        Assert.Equal(InvocationOutcome.Failed, (await Invoke(rig, "mastershell.capture")).Outcome);
        Assert.Empty(rig.Rt.Staging.List());
    }

    [Fact]
    public async Task Full_flow_capture_approve_run_copy_result_and_return()
    {
        await using var rig = await Rig.CreateAsync();
        var win = rig.Windows.Add(5, 50, "WindowsTerminal", "alpha - shell");
        rig.Windows.Foreground = win;
        rig.Clip.Text = "Write-Output flow-ok";
        var cap = await Invoke(rig, "mastershell.capture");
        var id = cap.TransactionId!;
        var tx = (await rig.Rt.Staging.GetAsync(id, default))!;
        await rig.Rt.Staging.ApproveAsync(id, tx.Fingerprint, "dashboard-run", default);
        var run = await Invoke(rig, "mastershell.run", args: new() { ["transactionId"] = id });
        Assert.Equal(InvocationOutcome.Done, run.Outcome);
        Assert.Equal(1, rig.Runner.Count);

        Assert.Equal(InvocationOutcome.Done, (await Invoke(rig, "mastershell.copy-result", args: new() { ["transactionId"] = id })).Outcome);
        Assert.Contains("flow-ok", rig.Clip.Text);

        var back = await Invoke(rig, "mastershell.return-to-source", args: new() { ["transactionId"] = id });
        Assert.Equal(InvocationOutcome.Done, back.Outcome);
        Assert.Equal(new long[] { 5 }, rig.Windows.Activated);
    }

    [Fact]
    public async Task Return_to_source_is_copy_only_when_the_target_is_unverified_and_never_from_a_recipe()
    {
        await using var rig = await Rig.CreateAsync();
        var win = rig.Windows.Add(5, 50, "codex", "chat alpha");
        rig.Windows.Foreground = win;
        rig.Clip.Text = "Write-Output keep-me";
        var id = (await Invoke(rig, "mastershell.capture")).TransactionId!;
        var tx = (await rig.Rt.Staging.GetAsync(id, default))!;
        await rig.Rt.Staging.ApproveAsync(id, tx.Fingerprint, "dashboard-run", default);
        await Invoke(rig, "mastershell.run", args: new() { ["transactionId"] = id });
        rig.Clip.Text = "something else";
        rig.Windows.Alive.Remove(5); // window closed

        var blocked = await Invoke(rig, "mastershell.return-to-source", InvocationSource.Recipe, new() { ["transactionId"] = id });
        Assert.Equal(InvocationOutcome.Blocked, blocked.Outcome);
        var back = await Invoke(rig, "mastershell.return-to-source", InvocationSource.Dashboard, new() { ["transactionId"] = id });
        Assert.Equal(InvocationOutcome.Done, back.Outcome);
        Assert.Contains("copy-only", back.Message);
        Assert.Contains("keep-me", rig.Clip.Text);
        Assert.Empty(rig.Windows.Activated);
    }

    [Fact]
    public async Task Open_terminal_and_cancel_builtins()
    {
        await using var rig = await Rig.CreateAsync();
        rig.Clip.Text = "Write-Output hi";
        var id = (await Invoke(rig, "mastershell.capture", args: new() { ["projectId"] = "example-alpha" })).TransactionId!;
        Assert.Equal(InvocationOutcome.Done, (await Invoke(rig, "mastershell.open-terminal", args: new() { ["transactionId"] = id })).Outcome);
        Assert.Equal("Write-Output hi", rig.Clip.Text);
        Assert.Single(rig.Launcher.Terminals);
        Assert.Equal(InvocationOutcome.Done, (await Invoke(rig, "mastershell.cancel", args: new() { ["transactionId"] = id })).Outcome);
        Assert.Equal(StagingState.Cancelled, (await rig.Rt.Staging.GetAsync(id, default))!.State);
        Assert.Equal(0, rig.Runner.Count);
    }
}
