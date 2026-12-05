using System.Security.Cryptography;
using LogiCoolJ.Contracts.Library;
using LogiCoolJ.Contracts.Runtime;
using LogiCoolJ.Runtime.Staging;
using Xunit;

namespace LogiCoolJ.Runtime.Tests;

public class ExecutionTests
{
    [Fact]
    public async Task Approved_command_runs_in_a_child_process_and_captures_output()
    {
        await using var rig = await Rig.CreateAsync();
        var (tx, g) = await rig.StageApproveAsync("Write-Output hello");
        var r = await rig.RunAsync(tx.TransactionId, g);
        Assert.Equal(0, r.ExitCode);
        Assert.Contains("hello", r.StdoutPreview);
        Assert.False(r.TimedOut); Assert.False(r.Truncated);
        Assert.True(File.Exists(r.FullOutputPath));
        Assert.StartsWith(Path.Combine(rig.Dir, "history"), r.FullOutputPath, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(StagingState.Succeeded, (await rig.Rt.Staging.GetAsync(tx.TransactionId, default))!.State);
        Assert.Equal(1, rig.Runner.Count);
    }

    [Fact]
    public async Task Working_directory_is_honored()
    {
        await using var rig = await Rig.CreateAsync();
        var (tx, g) = await rig.StageApproveAsync("(Get-Location).Path");
        var r = await rig.RunAsync(tx.TransactionId, g);
        Assert.Contains(Path.GetFileName(rig.AlphaDir), r.StdoutPreview.Trim());
        Assert.EndsWith("alpha", r.StdoutPreview.Trim());
    }

    [Fact]
    public async Task Nonzero_exit_is_a_failure_not_hidden()
    {
        await using var rig = await Rig.CreateAsync();
        var (tx, g) = await rig.StageApproveAsync("Write-Output before\nexit 3");
        var r = await rig.RunAsync(tx.TransactionId, g);
        Assert.Equal(3, r.ExitCode);
        Assert.Equal(StagingState.Failed, (await rig.Rt.Staging.GetAsync(tx.TransactionId, default))!.State);
    }

    [Fact]
    public async Task Multi_line_script_with_blank_lines_and_here_strings_runs_exactly()
    {
        await using var rig = await Rig.CreateAsync();
        var script = "$a = 1\n\nif ($a -eq 1) {\n\n  Write-Output 'multi'\n}\n$h = @\"\nhere\n\"@\nWrite-Output $h";
        var (tx, g) = await rig.StageApproveAsync(script);
        var r = await rig.RunAsync(tx.TransactionId, g);
        Assert.Equal(0, r.ExitCode);
        Assert.Contains("multi", r.StdoutPreview);
        Assert.Contains("here", r.StdoutPreview);
    }

    [Fact]
    public async Task Output_capture_is_bounded_with_total_bytes_and_a_full_file()
    {
        await using var rig = await Rig.CreateAsync();
        var (tx, g) = await rig.StageApproveAsync("1..400 | ForEach-Object { 'line ' + $_ + ' ' + ('x' * 60) }");
        var r = await rig.RunAsync(tx.TransactionId, g, maxBytes: 2048);
        Assert.True(r.Truncated);
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(r.StdoutPreview) <= 2048);
        Assert.True(r.TotalOutputBytes > 20_000);
        var full = await File.ReadAllTextAsync(r.FullOutputPath!);
        Assert.Contains("line 400", full);
    }

    [Fact]
    public async Task Timeout_kills_the_process_and_reports_it()
    {
        await using var rig = await Rig.CreateAsync();
        var (tx, g) = await rig.StageApproveAsync("Start-Sleep -Seconds 30");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var r = await rig.RunAsync(tx.TransactionId, g, timeoutSeconds: 2);
        Assert.True(r.TimedOut);
        Assert.Null(r.ExitCode);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(20));
        Assert.Equal(StagingState.Failed, (await rig.Rt.Staging.GetAsync(tx.TransactionId, default))!.State);
    }

    [Fact]
    public async Task Cancel_kills_a_running_command()
    {
        await using var rig = await Rig.CreateAsync();
        var (tx, g) = await rig.StageApproveAsync("Start-Sleep -Seconds 30");
        var run = rig.RunAsync(tx.TransactionId, g, timeoutSeconds: 60);
        for (var i = 0; i < 100 && (await rig.Rt.Staging.GetAsync(tx.TransactionId, default))!.State != StagingState.Running; i++) await Task.Delay(50);
        await Task.Delay(700);
        await rig.Rt.Staging.CancelAsync(tx.TransactionId, default);
        var r = await run;
        Assert.True(r.Cancelled);
        Assert.Equal(StagingState.Cancelled, (await rig.Rt.Staging.GetAsync(tx.TransactionId, default))!.State);
    }

    [Fact]
    public async Task A_grant_is_single_use()
    {
        await using var rig = await Rig.CreateAsync();
        var (tx, g) = await rig.StageApproveAsync("Write-Output once");
        await rig.RunAsync(tx.TransactionId, g);
        await Assert.ThrowsAsync<StagingException>(() => rig.RunAsync(tx.TransactionId, g));
        Assert.Equal(1, rig.Runner.Count);
    }

    [Fact]
    public async Task A_forged_grant_does_not_run()
    {
        await using var rig = await Rig.CreateAsync();
        var tx = await rig.Rt.Staging.StageAsync(StagingOrigin.Manual, rig.Cmd("Write-Output x"), null, default);
        var forged = new ApprovalGrant(tx.TransactionId, tx.Fingerprint, "dashboard-run", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddHours(1));
        await Assert.ThrowsAsync<StagingException>(() => rig.RunAsync(tx.TransactionId, forged));
        Assert.Equal(0, rig.Runner.Count);
    }

    [Fact]
    public async Task Secret_like_output_is_redacted_in_previews_and_the_saved_file()
    {
        await using var rig = await Rig.CreateAsync();
        var (tx, g) = await rig.StageApproveAsync("Write-Output ('pass' + 'word=correct-horse-battery-staple')");
        var r = await rig.RunAsync(tx.TransactionId, g);
        Assert.DoesNotContain("correct-horse", r.StdoutPreview);
        Assert.Contains("REDACTED", r.StdoutPreview);
        Assert.DoesNotContain("correct-horse", await File.ReadAllTextAsync(r.FullOutputPath!));
    }

    [Fact]
    public async Task Open_in_terminal_puts_the_command_on_the_clipboard_and_never_runs_it()
    {
        await using var rig = await Rig.CreateAsync();
        var tx = await rig.Rt.Staging.StageAsync(StagingOrigin.Manual, rig.Cmd("Remove-Item C:\\nothing -Recurse"), null, default);
        await rig.Rt.Staging.OpenInTerminalAsync(tx.TransactionId, default);
        Assert.Equal("Remove-Item C:\\nothing -Recurse", rig.Clip.Text);
        Assert.Equal(new[] { rig.AlphaDir }, rig.Launcher.Terminals);
        Assert.Equal(0, rig.Runner.Count);
        Assert.Equal(StagingState.Staged, (await rig.Rt.Staging.GetAsync(tx.TransactionId, default))!.State);
    }

    [Fact]
    public async Task Open_in_terminal_needs_a_directory()
    {
        await using var rig = await Rig.CreateAsync();
        var tx = await rig.Rt.Staging.StageAsync(StagingOrigin.Manual, rig.Cmd("Get-Date") with { WorkingDirectory = null }, null, default);
        await Assert.ThrowsAsync<StagingException>(() => rig.Rt.Staging.OpenInTerminalAsync(tx.TransactionId, default));
        Assert.Empty(rig.Launcher.Terminals);
    }
}

public class RoutineTests
{
    private static string Sha(string path) { using var f = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(f)).ToLowerInvariant(); }

    private static async Task<(Rig Rig, string Script)> RigWithRoutineAsync(Func<string, string>? hash = null)
    {
        string script = "";
        var rig = await Rig.CreateAsync(profile =>
        {
            script = Path.Combine(Directory.GetParent(profile)!.FullName, "routine.ps1");
            File.WriteAllText(script, "param([string]$Project,[string]$Detail='short')\nWrite-Output \"status $Project $Detail\"\n");
            var h = hash?.Invoke(script) ?? Sha(script);
            File.WriteAllText(Path.Combine(profile, "routines.json"), System.Text.Json.JsonSerializer.Serialize(new
            {
                routines = new[] { new { id = "routine-project-status", name = "s", shell = "powershell-5.1", scriptPath = script, scriptSha256 = h,
                    parameters = new object[] { new { name = "Project", type = "projectId", allowedValues = (string[]?)null, pattern = (string?)null }, new { name = "Detail", type = "enum", allowedValues = new[] { "short", "full" }, pattern = (string?)null } },
                    workingDirectory = (string?)null, timeoutSeconds = 20 } },
            }));
        });
        return (rig, script);
    }

    [Fact]
    public async Task Allowlisted_routine_with_matching_hash_and_typed_parameters_runs_immediately()
    {
        var (rig, _) = await RigWithRoutineAsync();
        await using var _r = rig;
        var r = await rig.Rt.Routines.RunRoutineAsync("routine-project-status", new Dictionary<string, string> { ["Project"] = "example-alpha", ["Detail"] = "full" }, default);
        Assert.Equal(0, r.ExitCode);
        Assert.Contains("status example-alpha full", r.StdoutPreview);
    }

    [Fact]
    public async Task Changed_script_fails_the_hash_check_and_does_not_run()
    {
        var (rig, script) = await RigWithRoutineAsync();
        await using var _r = rig;
        File.AppendAllText(script, "Write-Output 'tampered'\n");
        var ex = await Assert.ThrowsAsync<RoutineException>(() => rig.Rt.Routines.RunRoutineAsync("routine-project-status", new Dictionary<string, string> { ["Project"] = "example-alpha", ["Detail"] = "short" }, default));
        Assert.Equal("hash-mismatch", ex.Code);
        Assert.Equal(0, rig.Runner.Count);
    }

    [Fact]
    public async Task Wrong_hash_in_the_allowlist_does_not_run()
    {
        var (rig, _) = await RigWithRoutineAsync(_ => new string('a', 64));
        await using var _r = rig;
        await Assert.ThrowsAsync<RoutineException>(() => rig.Rt.Routines.RunRoutineAsync("routine-project-status", new Dictionary<string, string> { ["Project"] = "example-alpha", ["Detail"] = "short" }, default));
        Assert.Equal(0, rig.Runner.Count);
    }

    [Theory]
    [InlineData("Project", "ghost", "short", "bad-parameter")]
    [InlineData("Project", "example-alpha", "verbose", "bad-parameter")]
    [InlineData("Extra", "x", "short", "unknown-parameter")]
    public async Task Typed_parameters_are_validated(string name, string value, string detail, string code)
    {
        var (rig, _) = await RigWithRoutineAsync();
        await using var _r = rig;
        var p = new Dictionary<string, string> { [name] = value, ["Detail"] = detail };
        if (name == "Extra") p["Project"] = "example-alpha";
        var ex = await Assert.ThrowsAsync<RoutineException>(() => rig.Rt.Routines.RunRoutineAsync("routine-project-status", p, default));
        Assert.Equal(code, ex.Code);
        Assert.Equal(0, rig.Runner.Count);
    }

    [Fact]
    public async Task Missing_parameter_and_unknown_routine_are_rejected()
    {
        var (rig, _) = await RigWithRoutineAsync();
        await using var _r = rig;
        await Assert.ThrowsAsync<RoutineException>(() => rig.Rt.Routines.RunRoutineAsync("routine-project-status", new Dictionary<string, string> { ["Project"] = "example-alpha" }, default));
        var ex = await Assert.ThrowsAsync<RoutineException>(() => rig.Rt.Routines.RunRoutineAsync("not-on-the-list", new Dictionary<string, string>(), default));
        Assert.Equal("unknown-routine", ex.Code);
    }

    [Fact]
    public void String_parameters_cannot_smuggle_switches_or_control_characters()
    {
        var routine = new AllowlistedRoutine("r", "r", "powershell-5.1", @"C:\x.ps1", new string('0', 64),
            new[] { new RoutineParameter("Name", "string", null, "[a-z]+") }, null, 5);
        var profile = new LogiCoolJ.Runtime.Profile.ProfileData(Array.Empty<LibraryAction>(), Array.Empty<LibraryRecipe>(), Array.Empty<ActionBinding>(), Array.Empty<AllowlistedRoutine>(),
            Array.Empty<LogiCoolJ.Runtime.Profile.ProjectRecord>(), Array.Empty<ProviderRecord>(), LogiCoolJ.Runtime.Profile.ProfileStore.DefaultHardware(),
            new LogiCoolJ.Runtime.Profile.PrivacySettings(), new LogiCoolJ.Runtime.Profile.RuntimeSettings(), Array.Empty<LogiCoolJ.Runtime.Profile.ProfileIssue>(), DateTimeOffset.UtcNow);
        Assert.Throws<RoutineException>(() => RoutineRunner.BuildArguments(routine, new Dictionary<string, string> { ["Name"] = "-Force" }, profile));
        Assert.Throws<RoutineException>(() => RoutineRunner.BuildArguments(routine, new Dictionary<string, string> { ["Name"] = "ab\ncd" }, profile));
        Assert.Throws<RoutineException>(() => RoutineRunner.BuildArguments(routine, new Dictionary<string, string> { ["Name"] = "UPPER" }, profile));
        Assert.Equal(new[] { "-Name", "abc" }, RoutineRunner.BuildArguments(routine, new Dictionary<string, string> { ["Name"] = "abc" }, profile));
    }
}
