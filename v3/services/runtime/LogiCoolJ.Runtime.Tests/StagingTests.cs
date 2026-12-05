using LogiCoolJ.Contracts.Runtime;
using LogiCoolJ.Runtime.Staging;
using Xunit;

namespace LogiCoolJ.Runtime.Tests;

public class FingerprintTests
{
    private static StagedCommand Base() => new("Write-Output hi", Shells.WindowsPowerShell, null, @"C:\Example\alpha", "example-alpha",
        new ReturnTarget(new WindowRef(10, 20, "WindowsTerminal", "t", DateTimeOffset.UnixEpoch), "terminal", "conv-1", Confidence.Verified));

    [Fact]
    public void Every_field_change_changes_the_fingerprint()
    {
        var b = Base();
        var baseFp = Fingerprint.Compute(b, 1);
        var variants = new Dictionary<string, (StagedCommand, int)>
        {
            ["text"] = (b with { Text = "Write-Output hi " }, 1),
            ["shell"] = (b with { Shell = Shells.PowerShell7 }, 1),
            ["dir"] = (b with { WorkingDirectory = @"C:\Example\beta" }, 1),
            ["project"] = (b with { ProjectId = "example-beta" }, 1),
            ["project-null"] = (b with { ProjectId = null }, 1),
            ["rt-hwnd"] = (b with { ReturnTarget = b.ReturnTarget with { Window = b.ReturnTarget.Window! with { Hwnd = 11 } } }, 1),
            ["rt-pid"] = (b with { ReturnTarget = b.ReturnTarget with { Window = b.ReturnTarget.Window! with { ProcessId = 21 } } }, 1),
            ["rt-kind"] = (b with { ReturnTarget = b.ReturnTarget with { SourceKind = "codex" } }, 1),
            ["rt-conv"] = (b with { ReturnTarget = b.ReturnTarget with { ConversationRef = "conv-2" } }, 1),
            ["rt-conf"] = (b with { ReturnTarget = b.ReturnTarget with { Confidence = Confidence.Explicit } }, 1),
            ["rt-none"] = (b with { ReturnTarget = b.ReturnTarget with { Window = null } }, 1),
            ["revision"] = (b, 2),
        };
        foreach (var (name, (cmd, rev)) in variants)
            Assert.NotEqual(baseFp, Fingerprint.Compute(cmd, rev));
        Assert.Equal(baseFp, Fingerprint.Compute(Base(), 1));
        Assert.Equal(64, baseFp.Length);
    }

    [Fact]
    public void Fields_are_length_prefixed_so_they_cannot_bleed()
    {
        var a = Base() with { Text = "ab", WorkingDirectory = "c" };
        var b = Base() with { Text = "a", WorkingDirectory = "bc" };
        Assert.NotEqual(Fingerprint.Compute(a, 1), Fingerprint.Compute(b, 1));
    }
}

public class ShellResolutionTests
{
    [Theory]
    [InlineData("#Requires -Version 7.0\nGet-Date", null, null, Shells.PowerShell7)]
    [InlineData("#requires -version 7\nGet-Date", "powershell-5.1", null, Shells.PowerShell7)]
    [InlineData("#!/usr/bin/env pwsh\nGet-Date", null, null, Shells.PowerShell7)]
    [InlineData("pwsh -c 'Get-Date'", null, null, Shells.PowerShell7)]
    [InlineData("& pwsh.exe -File x.ps1", null, "powershell-5.1", Shells.PowerShell7)]
    [InlineData("Get-Date", null, null, Shells.WindowsPowerShell)]
    [InlineData("Get-Date", "pwsh-7", "powershell-5.1", Shells.PowerShell7)]
    [InlineData("Get-Date", null, "pwsh-7", Shells.PowerShell7)]
    [InlineData("#Requires -Version 5.1\nGet-Date", null, "pwsh-7", Shells.WindowsPowerShell)]
    [InlineData("Get-Date", null, "cmd", Shells.Cmd)]
    public void Resolution_order(string text, string? action, string? project, string expected) =>
        Assert.Equal(expected, ShellResolver.Resolve(text, action, project).Shell);

    [Fact]
    public void Unrecognized_shell_is_flagged_unknown()
    {
        var r = ShellResolver.Resolve("Get-Date", "fish", null);
        Assert.False(r.Known);
    }

    [Fact]
    public void Requires_7_in_a_word_does_not_trigger()
    {
        Assert.Equal(Shells.WindowsPowerShell, ShellResolver.Resolve("Write-Output '#Requires -Version 7'", null, null).Shell);
    }
}

public class StagingTests
{
    [Fact]
    public async Task Edit_bumps_revision_and_fingerprint_and_voids_grant()
    {
        await using var rig = await Rig.CreateAsync();
        var (tx, grant) = await rig.StageApproveAsync("Write-Output one");
        Assert.True(rig.Rt.Staging.HasCurrentGrant(tx.TransactionId));
        var edited = await rig.Rt.Staging.EditAsync(tx.TransactionId, tx.Command with { Text = "Write-Output two" }, default);
        Assert.Equal(2, edited.Revision);
        Assert.NotEqual(tx.Fingerprint, edited.Fingerprint);
        Assert.Equal(StagingState.Staged, edited.State);
        Assert.False(rig.Rt.Staging.HasCurrentGrant(tx.TransactionId));
        var ex = await Assert.ThrowsAsync<StagingException>(() => rig.RunAsync(tx.TransactionId, grant));
        Assert.Equal("no-grant", ex.Code);
    }

    [Theory]
    [InlineData("shell")]
    [InlineData("dir")]
    [InlineData("project")]
    [InlineData("target")]
    public async Task Edits_to_shell_dir_project_or_target_void_approval(string field)
    {
        await using var rig = await Rig.CreateAsync();
        var (tx, _) = await rig.StageApproveAsync("Write-Output one");
        var c = tx.Command;
        c = field switch
        {
            "shell" => c with { Shell = Shells.Cmd },
            "dir" => c with { WorkingDirectory = Directory.CreateDirectory(Path.Combine(rig.AlphaDir, "sub")).FullName },
            "project" => c with { ProjectId = null },
            _ => c with { ReturnTarget = new ReturnTarget(new WindowRef(5, 6, "x", "y", DateTimeOffset.UtcNow), "terminal", null, Confidence.Explicit) },
        };
        var t2 = await rig.Rt.Staging.EditAsync(tx.TransactionId, c, default);
        Assert.NotEqual(tx.Fingerprint, t2.Fingerprint);
        Assert.False(rig.Rt.Staging.HasCurrentGrant(tx.TransactionId));
    }

    [Fact]
    public async Task Approving_with_a_stale_fingerprint_fails()
    {
        await using var rig = await Rig.CreateAsync();
        var tx = await rig.Rt.Staging.StageAsync(StagingOrigin.Manual, rig.Cmd("Write-Output a"), null, default);
        await rig.Rt.Staging.EditAsync(tx.TransactionId, tx.Command with { Text = "Write-Output b" }, default);
        var ex = await Assert.ThrowsAsync<StagingException>(() => rig.Rt.Staging.ApproveAsync(tx.TransactionId, tx.Fingerprint, "dashboard-run", default));
        Assert.Equal("fingerprint-mismatch", ex.Code);
    }

    [Fact]
    public async Task Approval_cannot_be_granted_by_an_unknown_channel()
    {
        await using var rig = await Rig.CreateAsync();
        var tx = await rig.Rt.Staging.StageAsync(StagingOrigin.Manual, rig.Cmd("Write-Output a"), null, default);
        var ex = await Assert.ThrowsAsync<StagingException>(() => rig.Rt.Staging.ApproveAsync(tx.TransactionId, tx.Fingerprint, "routine-allowlist", default));
        Assert.Equal("via", ex.Code);
    }

    [Fact]
    public async Task Staging_and_approval_expire_after_the_default_ten_minutes()
    {
        await using var rig = await Rig.CreateAsync();
        var (tx, grant) = await rig.StageApproveAsync("Write-Output a");
        Assert.Equal(TimeSpan.FromMinutes(10), tx.ExpiresAt - tx.CreatedAt);
        rig.Clock.Advance(TimeSpan.FromMinutes(9));
        Assert.True(rig.Rt.Staging.HasCurrentGrant(tx.TransactionId));
        rig.Clock.Advance(TimeSpan.FromMinutes(2));
        Assert.False(rig.Rt.Staging.HasCurrentGrant(tx.TransactionId));
        Assert.Equal(StagingState.Expired, (await rig.Rt.Staging.GetAsync(tx.TransactionId, default))!.State);
        var ex = await Assert.ThrowsAsync<StagingException>(() => rig.RunAsync(tx.TransactionId, grant));
        Assert.Equal("expired", ex.Code);
    }

    [Fact]
    public async Task Expiry_is_configurable()
    {
        await using var rig = await Rig.CreateAsync(dir => File.WriteAllText(Path.Combine(dir, "settings.json"), "{\"stagingExpiryMinutes\":2}"));
        var tx = await rig.Rt.Staging.StageAsync(StagingOrigin.Manual, rig.Cmd("Write-Output a"), null, default);
        Assert.Equal(TimeSpan.FromMinutes(2), tx.ExpiresAt - tx.CreatedAt);
    }

    [Fact]
    public async Task Blockers_for_unknown_directory_shell_and_conflicting_project()
    {
        await using var rig = await Rig.CreateAsync();
        var s = rig.Rt.Staging;
        var noDir = await s.StageAsync(StagingOrigin.Manual, rig.Cmd("Get-Date") with { WorkingDirectory = null }, null, default);
        Assert.Contains(noDir.Blockers, b => b.Code == "unknown-directory");
        var missingDir = await s.StageAsync(StagingOrigin.Manual, rig.Cmd("Get-Date", dir: Path.Combine(rig.Dir, "nope")), null, default);
        Assert.Contains(missingDir.Blockers, b => b.Code == "unknown-directory");
        var badShell = await s.StageAsync(StagingOrigin.Manual, rig.Cmd("Get-Date") with { Shell = "fish" }, null, default);
        Assert.Contains(badShell.Blockers, b => b.Code == "unknown-shell");
        var conflict = await s.StageAsync(StagingOrigin.Manual, rig.Cmd("Get-Date", dir: rig.BetaDir, project: "example-alpha"), null, default);
        Assert.Contains(conflict.Blockers, b => b.Code == "conflicting-project");
        var unknownProject = await s.StageAsync(StagingOrigin.Manual, rig.Cmd("Get-Date", project: "ghost"), null, default);
        Assert.Contains(unknownProject.Blockers, b => b.Code == "conflicting-project");
        var ok = await s.StageAsync(StagingOrigin.Manual, rig.Cmd("Get-Date"), null, default);
        Assert.Empty(ok.Blockers);
    }

    [Fact]
    public async Task Run_is_impossible_while_a_blocker_remains()
    {
        await using var rig = await Rig.CreateAsync();
        var tx = await rig.Rt.Staging.StageAsync(StagingOrigin.Manual, rig.Cmd("Get-Date") with { WorkingDirectory = null }, null, default);
        var ex = await Assert.ThrowsAsync<StagingException>(() => rig.Rt.Staging.ApproveAsync(tx.TransactionId, tx.Fingerprint, "dashboard-run", default));
        Assert.Equal("blocked", ex.Code);
    }

    [Fact]
    public async Task Commands_with_secret_like_content_are_blocked_from_running()
    {
        await using var rig = await Rig.CreateAsync();
        var tx = await rig.Rt.Staging.StageAsync(StagingOrigin.Manual, rig.Cmd("$password = 'hunter2hunter2'; Write-Output x"), null, default);
        Assert.Contains(tx.Blockers, b => b.Code == "secret-detected");
    }

    [Fact]
    public async Task Working_directory_removed_after_approval_blocks_run()
    {
        await using var rig = await Rig.CreateAsync();
        var temp = Path.Combine(rig.Dir, "work", "transient"); Directory.CreateDirectory(temp);
        var tx = await rig.Rt.Staging.StageAsync(StagingOrigin.Manual, rig.Cmd("Write-Output x", dir: temp, project: null), null, default);
        var g = await rig.Rt.Staging.ApproveAsync(tx.TransactionId, tx.Fingerprint, "dashboard-run", default);
        Directory.Delete(temp);
        var ex = await Assert.ThrowsAsync<StagingException>(() => rig.RunAsync(tx.TransactionId, g));
        Assert.Equal("blocked", ex.Code);
    }

    [Fact]
    public async Task Restart_voids_unfinished_staging_and_never_restores_approval()
    {
        string dir; string id;
        await using (var rig = await Rig.CreateAsync())
        {
            var (tx, _) = await rig.StageApproveAsync("Write-Output x");
            id = tx.TransactionId; dir = rig.Dir;
        }
        var rt = new LogiRuntime(new RuntimeOptions { DataRoot = new LogiCoolJ.Runtime.Storage.DataRoot(dir), Hardware = new MinimalSimulator(), StartHardware = false });
        await rt.StartAsync();
        var loaded = await rt.Staging.GetAsync(id, default);
        Assert.NotNull(loaded);
        Assert.Equal(StagingState.Expired, loaded!.State);
        Assert.False(rt.Staging.HasCurrentGrant(id));
    }
}
