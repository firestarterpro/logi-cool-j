using System.Text.Json;
using LogiCoolJ.Contracts.Hardware;
using LogiCoolJ.Contracts.Library;
using LogiCoolJ.Contracts.Runtime;
using LogiCoolJ.Runtime.Completion;
using LogiCoolJ.Runtime.Hardware;
using LogiCoolJ.Runtime.Privacy;
using LogiCoolJ.Runtime.Profile;
using LogiCoolJ.Runtime.Staging;
using Xunit;

namespace LogiCoolJ.Runtime.Tests;

public class PrivacyFixTests
{
    [Theory]
    [InlineData("AWS_SECRET_ACCESS_KEY=wJalrXUtnFEMI7MDENGbPxRfiCYEXAMPLEKEYab", "wJalrXUtnFEMI7MDENGbPxRfiCYEXAMPLEKEYab")]
    [InlineData("MY_SERVICE_TOKEN: abcd1234efgh", "abcd1234efgh")]
    [InlineData("run.exe -Password hunter2x9", "hunter2x9")]
    [InlineData("curl -H 'Authorization: Basic dXNlcjpwYXNzd29yZA==' x", "dXNlcjpwYXNzd29yZA==")]
    [InlineData("key sk_live_abcdefghij1234567890", "sk_live_abcdefghij1234567890")]
    [InlineData("npm_abcdefghijklmnopqrstuvwxyz0123456789", "npm_abcdefghijklmnopqrstuvwxyz0123456789")]
    [InlineData("hf_abcdefghijklmnopqrstuvwxyz0123456789", "hf_abcdefghijklmnopqrstuvwxyz0123456789")]
    public void Env_style_and_vendor_secrets_are_detected_and_redacted(string text, string secret)
    {
        var router = new PrivacyRouter();
        var d = router.Classify(text, false, "local");
        Assert.Equal(Sensitivity.Secret, d.Sensitivity);
        Assert.DoesNotContain(secret, router.RedactForStorage(text));
    }

    [Fact]
    public void Uncertain_text_is_redacted_for_storage_but_still_routes_as_uncertain()
    {
        var router = new PrivacyRouter(() => true);
        var blob = "Xk9fQ2LmP0aZ8rTq7VbN3YcW5uHdJ1sE4gA6oIy";
        var text = "data " + blob;
        Assert.Equal(Sensitivity.Uncertain, router.Classify(text, false, "cloud").Sensitivity);
        var stored = router.RedactForStorage(text);
        Assert.DoesNotContain(blob, stored);
        Assert.StartsWith("data ", stored);
    }

    [Fact]
    public void Owner_patterns_redact_the_whole_text_even_when_secret_findings_exist()
    {
        var router = new PrivacyRouter(null, () => new[] { new System.Text.RegularExpressions.Regex("Project Falcon") });
        var text = "Project Falcon launch password=hunter2hunter2";
        var d = router.Classify(text, false, "local");
        var stored = router.Redact(text, d);
        Assert.DoesNotContain("Falcon", stored);
        Assert.StartsWith("[REDACTED:confidential", stored);
        Assert.DoesNotContain("Falcon", router.RedactForStorage(text));
    }
}

public class ExitCodeAndStagingFixTests
{
    [Fact]
    public async Task A_failing_native_command_is_Failed_with_its_exit_code()
    {
        await using var rig = await Rig.CreateAsync();
        var (tx, g) = await rig.StageApproveAsync("cmd /c exit 4");
        var r = await rig.RunAsync(tx.TransactionId, g);
        Assert.Equal(4, r.ExitCode);
        Assert.Equal(StagingState.Failed, (await rig.Rt.Staging.GetAsync(tx.TransactionId, default))!.State);
    }

    [Fact]
    public async Task A_failed_last_statement_with_a_non_terminating_error_is_Failed()
    {
        await using var rig = await Rig.CreateAsync();
        var (tx, g) = await rig.StageApproveAsync("Get-Item C:\\definitely-not-here-logicoolj");
        var r = await rig.RunAsync(tx.TransactionId, g);
        Assert.NotEqual(0, r.ExitCode);
        Assert.Equal(StagingState.Failed, (await rig.Rt.Staging.GetAsync(tx.TransactionId, default))!.State);
    }

    [Fact]
    public async Task A_non_terminating_error_followed_by_success_is_reported_as_succeeded_with_errors()
    {
        await using var rig = await Rig.CreateAsync();
        var (tx, g) = await rig.StageApproveAsync("Get-Item C:\\definitely-not-here-logicoolj -ErrorAction Continue\nWrite-Output fine");
        var r = await rig.RunAsync(tx.TransactionId, g);
        Assert.Equal(0, r.ExitCode);
        var done = (await rig.Rt.Staging.GetAsync(tx.TransactionId, default))!;
        Assert.Equal(StagingState.Succeeded, done.State);
        Assert.Contains(done.ClassificationNotes, n => n.StartsWith("Succeeded with errors"));
    }

    [Fact]
    public async Task A_clean_script_still_succeeds_without_the_note()
    {
        await using var rig = await Rig.CreateAsync();
        var (tx, g) = await rig.StageApproveAsync("Write-Output ok");
        var r = await rig.RunAsync(tx.TransactionId, g);
        Assert.Equal(0, r.ExitCode);
        Assert.DoesNotContain((await rig.Rt.Staging.GetAsync(tx.TransactionId, default))!.ClassificationNotes, n => n.StartsWith("Succeeded with errors"));
    }

    [Fact]
    public async Task The_script_file_is_removed_after_the_run_and_an_io_failure_cannot_leave_Running()
    {
        await using var rig = await Rig.CreateAsync();
        var (tx, g) = await rig.StageApproveAsync("Write-Output gone");
        await rig.RunAsync(tx.TransactionId, g);
        Assert.Empty(Directory.GetFiles(Path.Combine(rig.Dir, "staging"), "*.ps1"));
        Assert.Empty(Directory.GetFiles(Path.Combine(rig.Dir, "staging"), "*.cmd"));

        // A directory sits where the output file should go: output cannot be written, yet the transaction still ends.
        var (tx2, g2) = await rig.StageApproveAsync("Write-Output second");
        Directory.CreateDirectory(Path.Combine(rig.Dir, "history", $"{tx2.TransactionId}-r2.output.txt"));
        Directory.CreateDirectory(Path.Combine(rig.Dir, "history", $"{tx2.TransactionId}-r1.output.txt"));
        var r2 = await rig.RunAsync(tx2.TransactionId, g2);
        Assert.NotEqual(StagingState.Running, (await rig.Rt.Staging.GetAsync(tx2.TransactionId, default))!.State);
        Assert.Null(r2.FullOutputPath);
    }

    [Fact]
    public async Task Cmd_runs_non_ascii_text_as_approved_and_removes_its_script()
    {
        await using var rig = await Rig.CreateAsync();
        var tx = await rig.Rt.Staging.StageAsync(StagingOrigin.Manual, rig.Cmd("echo caf\u00e9", shell: Shells.Cmd), null, default);
        var g = await rig.Rt.Staging.ApproveAsync(tx.TransactionId, tx.Fingerprint, "dashboard-run", default);
        var r = await rig.RunAsync(tx.TransactionId, g);
        Assert.Equal(0, r.ExitCode);
        Assert.Contains("caf\u00e9", r.StdoutPreview);
        Assert.Empty(Directory.GetFiles(Path.Combine(rig.Dir, "staging"), "*.cmd"));
    }

    [Fact]
    public async Task Confidential_project_ids_are_enforced_in_the_persisted_staging_json()
    {
        await using var rig = await Rig.CreateAsync(profile =>
            File.WriteAllText(Path.Combine(profile, "privacy.json"), "{\"outboundEnabled\":false,\"confidentialProjectIds\":[\"example-alpha\"],\"confidentialPatterns\":[]}"));
        var tx = await rig.Rt.Staging.StageAsync(StagingOrigin.Manual, rig.Cmd("Write-Output top-secret-plan-name"), null, default);
        var json = await File.ReadAllTextAsync(Path.Combine(rig.Dir, "staging", tx.TransactionId + ".json"));
        Assert.DoesNotContain("top-secret-plan-name", json);
        Assert.Contains("REDACTED", json);
    }

    [Fact]
    public async Task Sensitive_commands_are_not_shown_raw_on_a_tile()
    {
        await using var rig = await Rig.CreateAsync();
        await rig.Rt.Staging.StageAsync(StagingOrigin.Manual, rig.Cmd("password=hunter2hunter2"), null, default);
        var view = MasterShellView.Build(rig.Rt.Staging, rig.Rt.Privacy);
        Assert.Contains(view.View.Slots, s => s.Label == "CMD (redacted)");
        Assert.DoesNotContain(view.View.Slots, s => s.Label?.Contains("password") == true);
    }

    [Fact]
    public async Task Run_requires_an_explicit_transaction_and_a_recipe_or_routine_can_never_run_a_staged_command()
    {
        await using var rig = await Rig.CreateAsync();
        var (tx, _) = await rig.StageApproveAsync("Write-Output nope");
        var none = await rig.Rt.Invoker.InvokeAsync(new InvocationRequest("mastershell.run", InvocationSource.Dashboard, new Dictionary<string, string>(), null), default);
        Assert.Equal(InvocationOutcome.Failed, none.Outcome);
        foreach (var src in new[] { InvocationSource.Recipe, InvocationSource.Routine })
        {
            var r = await rig.Rt.Invoker.InvokeAsync(new InvocationRequest("mastershell.run", src, new Dictionary<string, string> { ["transactionId"] = tx.TransactionId }, null), default);
            Assert.Equal(InvocationOutcome.Blocked, r.Outcome);
        }
        Assert.Equal(0, rig.Runner.Count);
    }

    [Fact]
    public async Task Hardware_sources_arm_on_the_first_call_and_run_on_the_second_inside_the_window()
    {
        await using var rig = await Rig.CreateAsync();
        var (tx, _) = await rig.StageApproveAsync("Write-Output armed-central");
        var args = new Dictionary<string, string> { ["transactionId"] = tx.TransactionId };
        var first = await rig.Rt.Invoker.InvokeAsync(new InvocationRequest("mastershell.run", InvocationSource.Keypad, args, null), default);
        Assert.Equal(InvocationOutcome.NeedsReview, first.Outcome);
        Assert.Equal(0, rig.Runner.Count);
        var second = await rig.Rt.Invoker.InvokeAsync(new InvocationRequest("mastershell.run", InvocationSource.Keypad, args, null), default);
        Assert.Equal(InvocationOutcome.Done, second.Outcome);
        Assert.Equal(1, rig.Runner.Count);
    }

    [Fact]
    public async Task An_expired_arm_does_not_run()
    {
        await using var rig = await Rig.CreateAsync();
        var (tx, _) = await rig.StageApproveAsync("Write-Output late");
        var args = new Dictionary<string, string> { ["transactionId"] = tx.TransactionId };
        await rig.Rt.Invoker.InvokeAsync(new InvocationRequest("mastershell.run", InvocationSource.Dialpad, args, null), default);
        rig.Clock.Advance(TimeSpan.FromSeconds(10));
        var r = await rig.Rt.Invoker.InvokeAsync(new InvocationRequest("mastershell.run", InvocationSource.Dialpad, args, null), default);
        Assert.Equal(InvocationOutcome.NeedsReview, r.Outcome);
        Assert.Equal(0, rig.Runner.Count);
    }

    [Fact]
    public async Task Copy_prefers_the_newest_transaction_with_a_result_not_a_staged_one()
    {
        await using var rig = await Rig.CreateAsync();
        var (tx, g) = await rig.StageApproveAsync("Write-Output the-result");
        await rig.RunAsync(tx.TransactionId, g);
        await rig.Rt.Staging.StageAsync(StagingOrigin.Manual, rig.Cmd("Write-Output newer-but-only-staged"), null, default);
        var r = await rig.Rt.Invoker.InvokeAsync(new InvocationRequest("mastershell.copy-result", InvocationSource.Dashboard, new Dictionary<string, string>(), null), default);
        Assert.Equal(InvocationOutcome.Done, r.Outcome);
        Assert.Contains("the-result", rig.Clip.Text);
    }

    [Fact]
    public async Task Retained_result_text_is_bounded_to_the_output_limit()
    {
        await using var rig = await Rig.CreateAsync();
        var (tx, g) = await rig.StageApproveAsync("1..5000 | ForEach-Object { 'line number ' + $_ }");
        await rig.RunAsync(tx.TransactionId, g, maxBytes: 2048);
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(rig.Rt.Staging.GetResultText(tx.TransactionId)!) <= 4200);
    }
}

public class RoutineFixTests
{
    [Fact]
    public async Task Only_bytes_that_match_the_allowlisted_hash_are_returned_for_execution()
    {
        await using var rig = await Rig.CreateAsync();
        var script = Path.Combine(rig.Dir, "r.ps1");
        await File.WriteAllTextAsync(script, "param($Name)\nWrite-Output \"hi $Name\"\n");
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(script))).ToLowerInvariant();
        var routine = new AllowlistedRoutine("r1", "r1", Shells.WindowsPowerShell, script, hash, Array.Empty<RoutineParameter>(), null, 20);
        Assert.Equal(await File.ReadAllBytesAsync(script), RoutineRunner.ReadVerifiedBytes(routine));
        await File.WriteAllTextAsync(script, "param($Name)\nWrite-Output 'tampered'\n");
        Assert.Throws<RoutineException>(() => RoutineRunner.ReadVerifiedBytes(routine));
    }
}

public class ProfileFixTests
{
    private const string View = "{\"viewId\":\"home\",\"title\":\"Home\",\"slots\":[],\"temporary\":false}";

    [Fact]
    public async Task Explicit_json_nulls_never_crash_loading()
    {
        await using var rig = await Rig.CreateAsync(profile =>
        {
            File.WriteAllText(Path.Combine(profile, "library.actions.json"), "{\"actions\":[{\"id\":\"a\",\"name\":\"A\",\"contexts\":null,\"surfaces\":null}, null]}");
            File.WriteAllText(Path.Combine(profile, "privacy.json"), "{\"confidentialPatterns\":null,\"confidentialProjectIds\":null}");
            File.WriteAllText(Path.Combine(profile, "hardware.json"), "{\"homeViewId\":null,\"views\":[null,{\"viewId\":\"x\",\"title\":\"X\",\"slots\":[null],\"temporary\":false}],\"dialpad\":{\"buttonActions\":null}}");
        });
        var p = rig.Rt.Profile.Load();
        Assert.NotNull(p.Privacy.ConfidentialPatterns);
        Assert.NotEmpty(p.Hardware.Views);
        Assert.DoesNotContain(p.Actions, a => a.Id == "a" && a.Contexts is null);
    }

    [Fact]
    public async Task Missing_brightness_and_edge_glow_take_defaults_and_motion_preference_defaults_to_static()
    {
        await using var rig = await Rig.CreateAsync(profile =>
            File.WriteAllText(Path.Combine(profile, "hardware.json"), "{\"homeViewId\":\"home\",\"views\":[" + View + "]}"));
        var hw = rig.Rt.Profile.Load().Hardware;
        Assert.Equal(80, hw.Brightness);
        Assert.True(hw.EdgeGlowEnabled);
        Assert.Equal("static", hw.MotionPreference);
    }

    [Fact]
    public async Task Motion_preference_is_read_when_valid_and_falls_back_with_a_warning_when_not()
    {
        await using var rig = await Rig.CreateAsync(profile =>
            File.WriteAllText(Path.Combine(profile, "hardware.json"), "{\"homeViewId\":\"home\",\"views\":[" + View + "],\"motionPreference\":\"reduced\"}"));
        Assert.Equal("reduced", rig.Rt.Profile.Load().Hardware.MotionPreference);
        File.WriteAllText(Path.Combine(rig.ProfileDir, "hardware.json"), "{\"homeViewId\":\"home\",\"views\":[" + View + "],\"motionPreference\":\"wild\"}");
        var p = rig.Rt.Profile.Load();
        Assert.Equal("static", p.Hardware.MotionPreference);
        Assert.Contains(p.Issues, i => i.Message.Contains("motionPreference"));
    }

    [Fact]
    public void Census_recipes_with_authorityProjects_objects_load_as_id_strings()
    {
        var json = "{\"id\":\"r\",\"name\":\"R\",\"providerId\":\"p\",\"risk\":\"read\",\"confirmation\":\"none\",\"readiness\":\"working\",\"authorityProjects\":[{\"projectId\":\"proj-a\",\"role\":\"owner\"},\"proj-b\",{\"id\":\"proj-c\"}]}";
        var r = JsonSerializer.Deserialize<LibraryRecipe>(json, LogiCoolJ.Runtime.Storage.LogiJson.Options)!;
        Assert.Equal(new[] { "proj-a", "proj-b", "proj-c" }, r.AuthorityProjects);
    }

    [Theory]
    [InlineData("\"C:\\Program Files\\Tool\\t.exe\" --flag x", "C:\\Program Files\\Tool\\t.exe", "--flag x")]
    [InlineData("C:\\Program Files\\Tool\\t.exe --flag x", "C:\\Program Files\\Tool\\t.exe", "--flag x")]
    [InlineData("python script.py arg", "python", "script.py arg")]
    [InlineData("C:\\tools\\run.bat", "C:\\tools\\run.bat", null)]
    public void Run_command_lines_split_into_executable_and_arguments(string line, string exe, string? args)
    {
        var d = ProfileImporter.SplitRun(line);
        Assert.Equal(exe, d["path"]);
        Assert.Equal(args, d.GetValueOrDefault("args"));
    }

    [Fact]
    public async Task Re_running_the_importer_merges_proposed_bindings_instead_of_wiping_them()
    {
        await using var rig = await Rig.CreateAsync();
        var keys1 = Path.Combine(rig.Dir, "keys1.yaml");
        await File.WriteAllTextAsync(keys1, "page_1:\n  name: One\n  buttons:\n    - id: 1\n      label: Docs\n      steps:\n        - url: https://example.com/a\n");
        var keys2 = Path.Combine(rig.Dir, "keys2.yaml");
        await File.WriteAllTextAsync(keys2, "page_2:\n  name: Two\n  buttons:\n    - id: 1\n      label: More\n      steps:\n        - url: https://example.com/b\n");
        ProfileImporter.Import(rig.Rt.Root, null, null, keys1);
        ProfileImporter.Import(rig.Rt.Root, null, null, keys2);
        var text = await File.ReadAllTextAsync(Path.Combine(rig.ProfileDir, "bindings.proposed.json"));
        Assert.Contains("v2.p1.k1", text);
        Assert.Contains("v2.p2.k1", text);
        Assert.True(File.Exists(Path.Combine(rig.ProfileDir, "import-report.previous.json")));
    }
}

public class CompletionFixTests
{
    private static string Relay(Rig rig, string session, string turn, long[]? starts = null, int[]? pids = null) => JsonSerializer.Serialize(new
    {
        schema = 1, source = "claude-code", @event = "Stop", sessionId = session, cwd = rig.AlphaDir, turnKey = turn,
        ancestorPids = pids ?? Array.Empty<int>(), ancestorStartTicks = starts ?? Array.Empty<long>(), receivedAt = rig.Clock.GetUtcNow().ToString("O"),
    });

    private static CompletionEngine Engine(Rig rig, string[] mirrors, Func<int, long?>? starts = null) =>
        new(rig.Rt.Root, rig.Rt.Projects, rig.Rt.Context, () => rig.Rt.Profile.Current, rig.Rt.Privacy, rig.Rt.Diagnostics, rig.Rt.Events, rig.Clock, rig.Rt.HistoryLog, () => mirrors, starts);

    [Fact]
    public async Task Events_in_a_virtualized_mirror_inbox_are_ingested_deduped_and_archived_in_the_mirror()
    {
        await using var rig = await Rig.CreateAsync();
        var mirror = Path.Combine(rig.Dir, "mirror", "inbox", "completion");
        Directory.CreateDirectory(mirror);
        var engine = Engine(rig, new[] { mirror });
        Directory.CreateDirectory(engine.InboxDir);
        await File.WriteAllTextAsync(Path.Combine(mirror, "1-a.json"), Relay(rig, "s9", "t1"));
        await File.WriteAllTextAsync(Path.Combine(engine.InboxDir, "2-a.json"), Relay(rig, "s9", "t1")); // the same event arrives in both places
        Assert.Equal(1, await engine.IngestAllAsync());
        Assert.Single(engine.Active);
        Assert.Empty(Directory.GetFiles(mirror, "*.json"));
        Assert.Single(Directory.GetFiles(Path.Combine(mirror, "processed"), "*.json"));
        Assert.Contains(mirror, engine.InboxRoots());
    }

    [Fact]
    public void Mirror_discovery_finds_only_existing_package_mirrors()
    {
        var local = TestRoot.Sub("fake-local-" + Guid.NewGuid().ToString("N")[..6]);
        var inbox = Path.Combine(local, "Packages", "Claude_abc", "LocalCache", "Local", "LogiCoolJ", "inbox", "completion");
        Directory.CreateDirectory(inbox);
        Directory.CreateDirectory(Path.Combine(local, "Packages", "Other_xyz", "LocalCache"));
        Assert.Equal(new[] { inbox }, CompletionEngine.DiscoverMirrorInboxes(local));
        Assert.Empty(CompletionEngine.DiscoverMirrorInboxes(Path.Combine(local, "nope")));
    }

    [Fact]
    public async Task Unacknowledged_completions_survive_a_restart_and_acknowledged_ones_do_not()
    {
        await using var rig = await Rig.CreateAsync();
        var engine = Engine(rig, Array.Empty<string>());
        Directory.CreateDirectory(engine.InboxDir);
        await File.WriteAllTextAsync(Path.Combine(engine.InboxDir, "1.json"), Relay(rig, "sA", "t1"));
        await File.WriteAllTextAsync(Path.Combine(engine.InboxDir, "2.json"), Relay(rig, "sB", "t1"));
        await engine.IngestAllAsync();
        var acked = engine.Active.First(e => e.SessionId == "sA");
        await engine.AcknowledgeAsync(acked.EventId, default);
        var restarted = Engine(rig, Array.Empty<string>());
        restarted.Start();
        var ev = Assert.Single(restarted.Active);
        Assert.Equal("sB", ev.SessionId);
        // Staleness is computed live from the event age, so a restored old item shows as stale.
        rig.Clock.Advance(TimeSpan.FromHours(2));
        Assert.True(restarted.Items().Single().Stale);
        restarted.Dispose();
    }

    [Fact]
    public async Task A_recycled_process_id_does_not_bind_a_window()
    {
        await using var rig = await Rig.CreateAsync();
        rig.Windows.Add(77, 4242, "WindowsTerminal", "alpha - shell");
        var engine = Engine(rig, Array.Empty<string>(), pid => rig.Clock.GetUtcNow().AddHours(1).UtcTicks); // live process started AFTER the event
        Directory.CreateDirectory(engine.InboxDir);
        await File.WriteAllTextAsync(Path.Combine(engine.InboxDir, "1.json"), Relay(rig, "sR", "t1", pids: new[] { 4242 }));
        await engine.IngestAllAsync();
        Assert.Null(Assert.Single(engine.Active).Window);

        // Same process, matching start time recorded by the relay: bound.
        var started = rig.Clock.GetUtcNow().AddMinutes(-30).UtcTicks;
        var engine2 = Engine(rig, Array.Empty<string>(), pid => started);
        await File.WriteAllTextAsync(Path.Combine(engine2.InboxDir, "2.json"), Relay(rig, "sQ", "t2", starts: new[] { started }, pids: new[] { 4242 }));
        await engine2.IngestAllAsync();
        Assert.NotNull(engine2.Active.First(e => e.SessionId == "sQ").Window);
    }

    [Fact]
    public async Task An_unreadable_relay_file_stays_in_the_inbox_for_a_retry()
    {
        await using var rig = await Rig.CreateAsync();
        var engine = Engine(rig, Array.Empty<string>());
        Directory.CreateDirectory(engine.InboxDir);
        var path = Path.Combine(engine.InboxDir, "locked.json");
        await File.WriteAllTextAsync(path, Relay(rig, "sL", "t1"));
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.Equal(0, await engine.IngestAllAsync());
        Assert.True(File.Exists(path)); // not archived as "bad"
        Assert.Equal(1, await engine.IngestAllAsync());
    }
}

public class WorkspaceFixTests
{
    [Fact]
    public async Task A_window_whose_title_merely_contains_the_folder_name_is_not_reused()
    {
        await using var rig = await Rig.CreateAsync();
        rig.Windows.Add(1, 10, "explorer", "alpha-archive-2019");
        rig.Windows.Add(2, 20, "WindowsTerminal", "pwsh - alphabet soup");
        rig.Windows.Add(3, 30, "chrome", "README.md - alpha notes");
        var rep = await rig.Rt.Workspaces.PrepareAsync("workspace-alpha", null, default);
        Assert.Equal(WorkspaceItemOutcome.Opened, rep.Items.Single(i => i.ItemId == "folder").Outcome);
        Assert.Equal(WorkspaceItemOutcome.Opened, rep.Items.Single(i => i.ItemId == "terminal").Outcome);
        Assert.NotEqual(WorkspaceItemOutcome.Reused, rep.Items.Single(i => i.ItemId == "readme").Outcome);
    }
}

public class ProjectionMotionReadinessTests
{
    private sealed class RecordingInvoker : IActionInvoker
    {
        public List<InvocationRequest> Calls { get; } = new();
        public TaskCompletionSource Gate { get; } = new();
        public bool Block { get; set; }
        public async Task<InvocationResult> InvokeAsync(InvocationRequest request, CancellationToken ct)
        {
            lock (Calls) Calls.Add(request);
            if (Block) await Gate.Task;
            return new InvocationResult(request.ActionId, InvocationOutcome.Done, "ok", null, null);
        }
    }

    private static async Task<(Rig Rig, HardwareProjection P, RecordingInvoker Inv)> SetupAsync()
    {
        var rig = await Rig.CreateAsync();
        var inv = new RecordingInvoker();
        var p = new HardwareProjection(rig.Sim, () => rig.Rt.Profile.Current, inv, rig.Rt.Staging, rig.Clock, rig.Rt.Diagnostics, rig.Rt.Events);
        p.Attach();
        return (rig, p, inv);
    }

    private static IEnumerable<RenderBatch> KeypadBatches(Rig rig, int skip = 0) => rig.Sim.Rendered.Skip(skip).Where(b => b.DeviceId == MinimalSimulator.KeypadId);

    [Fact]
    public async Task Unchanged_state_sends_nothing_and_only_changed_tiles_go_out_without_brightness()
    {
        var (rig, p, _) = await SetupAsync(); await using var _r = rig;
        await p.RenderAsync(default);
        var first = KeypadBatches(rig).First();
        Assert.Equal(9, first.Commands.OfType<TileRender>().Count());
        Assert.Contains(first.Commands, c => c is BrightnessSet);
        var before = rig.Sim.Rendered.Count;
        await p.RenderAsync(default); await p.RenderAsync(default);
        Assert.Equal(before, rig.Sim.Rendered.Count); // nothing changed: nothing sent

        // Selecting tile 0 changes that tile only.
        rig.Sim.Press(MinimalSimulator.KeypadId, new ControlId(ControlKind.LcdKey, 0)); rig.Sim.Release(MinimalSimulator.KeypadId, new ControlId(ControlKind.LcdKey, 0));
        await p.WhenIdleAsync();
        var delta = KeypadBatches(rig, before).ToList();
        Assert.NotEmpty(delta);
        Assert.All(delta, b => Assert.True(b.Commands.OfType<TileRender>().Count() < 9));
        Assert.All(delta, b => Assert.DoesNotContain(b.Commands, c => c is BrightnessSet));
    }

    [Fact]
    public async Task A_view_change_sends_one_full_atomic_batch()
    {
        var (rig, p, _) = await SetupAsync(); await using var _r = rig;
        await p.RenderAsync(default);
        var before = rig.Sim.Rendered.Count;
        await p.ShowViewAsync("tools", true, default);
        await p.WhenIdleAsync();
        var batch = Assert.Single(KeypadBatches(rig, before));
        Assert.True(batch.Atomic);
        Assert.Equal(9, batch.Commands.OfType<TileRender>().Count());
        Assert.Equal(9, batch.Commands.OfType<EdgeGlow>().Count());
    }

    [Fact]
    public async Task A_changed_brightness_is_sent_again_and_only_then()
    {
        var (rig, p, _) = await SetupAsync(); await using var _r = rig;
        await p.RenderAsync(default);
        var before = rig.Sim.Rendered.Count;
        rig.Rt.Profile.SaveHardware(rig.Rt.Profile.Current.Hardware with { Brightness = 40 });
        await p.RenderAsync(default);
        Assert.Contains(KeypadBatches(rig, before).SelectMany(b => b.Commands), c => c is BrightnessSet { Level: 40 });
    }

    [Fact]
    public async Task A_long_invocation_never_blocks_the_next_gesture()
    {
        var (rig, p, inv) = await SetupAsync(); await using var _r = rig;
        await p.ShowViewAsync("tools", false, default);
        inv.Block = true;
        var key = new ControlId(ControlKind.LcdKey, 0);
        rig.Sim.Press(MinimalSimulator.KeypadId, key); rig.Sim.Release(MinimalSimulator.KeypadId, key); // starts an invocation that blocks
        for (var i = 0; i < 50 && inv.Calls.Count == 0; i++) await Task.Delay(20);
        lock (inv.Calls) Assert.NotEmpty(inv.Calls);
        // The gesture queue is free while that invocation is still running: a dial turn is applied.
        var sel = p.SelectedTile;
        rig.Sim.Rotate(MinimalSimulator.DialpadId, new ControlId(ControlKind.Dial, 0), 1);
        for (var i = 0; i < 50 && p.SelectedTile == sel; i++) await Task.Delay(20);
        Assert.NotEqual(sel, p.SelectedTile);
        inv.Gate.SetResult();
        await p.WhenIdleAsync();
    }

    [Fact]
    public async Task Gesture_handling_does_not_wait_for_a_slow_device_render()
    {
        var rig = await Rig.CreateAsync(); await using var _r = rig;
        var slow = new SlowRenderHardware(rig.Sim);
        var p = new HardwareProjection(slow, () => rig.Rt.Profile.Current, new RecordingInvoker(), rig.Rt.Staging, rig.Clock, rig.Rt.Diagnostics, rig.Rt.Events);
        p.Attach();
        slow.Delay = TimeSpan.FromMilliseconds(700);
        var g = new GestureEvent(MinimalSimulator.DialpadId, GestureKind.Rotate, new[] { new ControlId(ControlKind.Dial, 0) }, 1, TimeSpan.Zero, null, 0, 1);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await p.HandleGestureAsync(g);
        Assert.True(sw.ElapsedMilliseconds < 400, $"gesture waited {sw.ElapsedMilliseconds} ms for the device");
        await p.WhenIdleAsync();
    }

    private sealed class SlowRenderHardware : IHardwareService
    {
        private readonly IHardwareService _inner;
        public TimeSpan Delay { get; set; }
        public SlowRenderHardware(IHardwareService inner) => _inner = inner;
        public IReadOnlyList<DeviceStatus> Devices => _inner.Devices;
        public event EventHandler<DeviceStatus>? DeviceStatusChanged { add => _inner.DeviceStatusChanged += value; remove => _inner.DeviceStatusChanged -= value; }
        public event EventHandler<RawInputEvent>? RawInput { add => _inner.RawInput += value; remove => _inner.RawInput -= value; }
        public event EventHandler<GestureEvent>? Gesture { add => _inner.Gesture += value; remove => _inner.Gesture -= value; }
        public DeviceCapabilities? GetCapabilities(string deviceId) => _inner.GetCapabilities(deviceId);
        public Task StartAsync(CancellationToken ct) => _inner.StartAsync(ct);
        public Task StopAsync(CancellationToken ct) => _inner.StopAsync(ct);
        public async Task<RenderResult> RenderAsync(RenderBatch batch, CancellationToken ct) { await Task.Delay(Delay, ct); return await _inner.RenderAsync(batch, ct); }
        public Task<RenderResult?> RepaintAsync(string deviceId, CancellationToken ct) => _inner.RepaintAsync(deviceId, ct);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

public class SwitchableHardwareFixTests
{
    [Fact]
    public async Task Hand_back_marks_the_service_released_and_a_restart_clears_it()
    {
        var sw = new SwitchableHardware(new MinimalSimulator(), "direct");
        await sw.StartAsync(default);
        Assert.False(sw.Released);
        await sw.StopAsync(default);
        Assert.True(sw.Released);
        await sw.StartAsync(default);
        Assert.False(sw.Released);
    }
}
