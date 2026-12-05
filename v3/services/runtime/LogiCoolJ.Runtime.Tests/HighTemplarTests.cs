using LogiCoolJ.Contracts.Hardware;
using LogiCoolJ.Contracts.Runtime;
using LogiCoolJ.Runtime.Diagnostics;
using LogiCoolJ.Runtime.HighTemplar;
using LogiCoolJ.Runtime.Hardware;
using Xunit;

namespace LogiCoolJ.Runtime.Tests;

/// <summary>Test-only High Templar. Synthetic ids and text; never a real transport.</summary>
public sealed class FakeHighTemplar : IHighTemplarTransport
{
    public const string SecretText = "synthetic-transcript-text-1234";
    public bool Available { get; set; } = true;
    public string PeerVersion { get; set; } = HighTemplarContract.Version;
    public int ConnectCalls;
    public int FailConnects;
    public bool ThrowOnSend;
    public Func<string, HighTemplarCommandResult>? ResultFor { get; set; }
    public List<(string Command, IReadOnlyDictionary<string, string>? Args)> Sent { get; } = new();
    public event EventHandler<HighTemplarSnapshot>? SnapshotReceived;
    public event EventHandler? Disconnected;

    public Task<HighTemplarHandshake> ConnectAsync(CancellationToken ct)
    {
        ConnectCalls++;
        if (FailConnects > 0) { FailConnects--; return Task.FromResult(new HighTemplarHandshake(false, null, "refused")); }
        return Task.FromResult(new HighTemplarHandshake(Available, Available ? PeerVersion : null));
    }

    public Task<HighTemplarCommandResult> SendAsync(string command, IReadOnlyDictionary<string, string>? args, CancellationToken ct)
    {
        if (ThrowOnSend) throw new IOException("link down");
        Sent.Add((command, args));
        return Task.FromResult(ResultFor?.Invoke(command) ?? HighTemplarCommandResult.Ok);
    }

    public void Push(HighTemplarSnapshot s) => SnapshotReceived?.Invoke(this, s);
    public void Drop() => Disconnected?.Invoke(this, EventArgs.Empty);
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    public static HighTemplarSnapshot Sample(string? selected = null, HighTemplarDictationState d = HighTemplarDictationState.Idle, HighTemplarInsertionResult? ins = null) => new(
        true, HighTemplarContract.Version, d, "m2",
        new[] { new HighTemplarMode("m1", "Note"), new HighTemplarMode("m2", "Email"), new HighTemplarMode("m3", "Code") },
        "t1",
        new[] { new HighTemplarTranscriptSummary("t1", SecretText, null), new HighTemplarTranscriptSummary("t2", "second", null), new HighTemplarTranscriptSummary("t3", "third", null) },
        selected, ins, null);
}

public class HighTemplarServiceTests
{
    private static (HighTemplarService Svc, FakeHighTemplar Ht, FakeClock Clock, DiagnosticsService Diag) Make(FakeHighTemplar? ht = null, HighTemplarOptions? opt = null)
    {
        ht ??= new FakeHighTemplar();
        var clock = new FakeClock();
        var diag = new DiagnosticsService(null, clock);
        return (new HighTemplarService(ht, diag, null, clock, opt), ht, clock, diag);
    }

    [Fact]
    public async Task Default_null_transport_is_unavailable_and_commands_are_refused()
    {
        var diag = new DiagnosticsService(null, new FakeClock());
        await using var svc = new HighTemplarService(null, diag, null, new FakeClock());
        await svc.StartAsync();
        Assert.Equal(HighTemplarConnection.Unavailable, svc.Status.Connection);
        var r = await svc.RecordToggleAsync(default);
        Assert.False(r.Success);
        Assert.Equal(HighTemplarFailureReason.Unavailable, r.Failure!.Reason);
    }

    [Fact]
    public async Task Connects_with_matching_major_and_reports_version()
    {
        var (svc, ht, _, _) = Make(); await using var _s = svc;
        await svc.StartAsync();
        Assert.Equal(HighTemplarConnection.Connected, svc.Status.Connection);
        Assert.Equal("1.0", svc.Status.PeerVersion);
        Assert.Equal("1.0", svc.Status.ConsumerVersion);
    }

    [Fact]
    public async Task Version_mismatch_reports_both_versions_and_refuses_commands()
    {
        var (svc, ht, _, _) = Make(new FakeHighTemplar { PeerVersion = "2.1" }); await using var _s = svc;
        await svc.StartAsync();
        Assert.Equal(HighTemplarConnection.VersionMismatch, svc.Status.Connection);
        Assert.Equal("2.1", svc.Status.PeerVersion);
        Assert.Contains("1.0", svc.Status.Failure!.Detail);
        Assert.Contains("2.1", svc.Status.Failure!.Detail);
        var r = await svc.InsertTranscriptAsync("t1", default);
        Assert.Equal(HighTemplarFailureReason.VersionMismatch, r.Failure!.Reason);
        Assert.Empty(ht.Sent);
        var v = HighTemplarVersioning.Negotiate("2.1");
        Assert.False(v.Compatible); Assert.Equal("1.0", v.ConsumerVersion); Assert.Equal("2.1", v.PeerVersion);
        Assert.True(HighTemplarVersioning.Negotiate("1.7").Compatible);
        Assert.False(HighTemplarVersioning.Negotiate(null).Compatible);
    }

    [Fact]
    public async Task Goes_stale_after_silence_and_recovers_on_a_snapshot()
    {
        var (svc, ht, clock, _) = Make(); await using var _s = svc;
        await svc.StartAsync();
        clock.Advance(TimeSpan.FromSeconds(120));
        var st = svc.Status;
        Assert.Equal(HighTemplarConnection.Stale, st.Connection);
        Assert.True(st.AgeSeconds >= 120);
        ht.Push(FakeHighTemplar.Sample());
        Assert.Equal(HighTemplarConnection.Connected, svc.Status.Connection);
    }

    [Fact]
    public async Task Reconnect_backs_off_then_resets_after_success()
    {
        var (svc, ht, _, _) = Make(new FakeHighTemplar { FailConnects = 3 }, new HighTemplarOptions { InitialBackoff = TimeSpan.FromSeconds(1), MaxBackoff = TimeSpan.FromSeconds(4) });
        await using var _s = svc;
        // No StartAsync: no background timer; drive attempts by hand.
        await svc.ReconnectNowAsync(); Assert.Equal(HighTemplarConnection.Unavailable, svc.Status.Connection);
        await svc.ReconnectNowAsync(); await svc.ReconnectNowAsync();
        Assert.Equal(3, svc.FailedAttempts);
        await svc.ReconnectNowAsync();
        Assert.Equal(HighTemplarConnection.Connected, svc.Status.Connection);
        Assert.Equal(0, svc.FailedAttempts);
        Assert.Equal(TimeSpan.FromSeconds(1), svc.NextRetryDelay);
        Assert.Equal(4, ht.ConnectCalls);
    }

    [Fact]
    public async Task Backoff_doubles_up_to_the_cap_when_started()
    {
        var (svc, _, _, _) = Make(new FakeHighTemplar { Available = false }, new HighTemplarOptions { InitialBackoff = TimeSpan.FromHours(1), MaxBackoff = TimeSpan.FromHours(4) });
        await using var _s = svc;
        await svc.StartAsync(); Assert.Equal(TimeSpan.FromHours(2), svc.NextRetryDelay);
        await svc.ReconnectNowAsync(); await svc.ReconnectNowAsync(); await svc.ReconnectNowAsync();
        Assert.Equal(TimeSpan.FromHours(4), svc.NextRetryDelay);
    }

    [Fact]
    public async Task Disconnect_event_and_send_failure_mark_unavailable()
    {
        var (svc, ht, _, _) = Make(); await using var _s = svc;
        await svc.StartAsync();
        ht.Drop();
        Assert.Equal(HighTemplarConnection.Unavailable, svc.Status.Connection);
        await svc.ReconnectNowAsync();
        Assert.Equal(HighTemplarConnection.Connected, svc.Status.Connection);
        ht.ThrowOnSend = true;
        var r = await svc.RecordToggleAsync(default);
        Assert.Equal(HighTemplarFailureReason.Unavailable, r.Failure!.Reason);
        Assert.Equal(HighTemplarConnection.Unavailable, svc.Status.Connection);
    }

    [Fact]
    public async Task Each_client_method_sends_exactly_its_contract_command()
    {
        var (svc, ht, _, _) = Make(); await using var _s = svc;
        await svc.StartAsync();
        await svc.RecordToggleAsync(default); await svc.RecordHoldStartAsync(default); await svc.RecordHoldStopAsync(default);
        await svc.ListModesAsync(default); await svc.SelectModeAsync("m1", default); await svc.ListRecentTranscriptsAsync(default);
        await svc.SelectTranscriptAsync("t1", default); await svc.TransformTranscriptAsync("t1", "x", default); await svc.CopyTranscriptAsync("t1", default);
        await svc.InsertTranscriptAsync("t1", default); await svc.OpenAppAsync("t1", default); await svc.OpenLogsAsync(default);
        Assert.Equal(HighTemplarCommands.All, ht.Sent.Select(s => s.Command).ToArray());
    }

    [Fact]
    public async Task Snapshot_is_capped_to_three_short_summaries()
    {
        var (svc, ht, _, _) = Make(); await using var _s = svc;
        await svc.StartAsync();
        var many = Enumerable.Range(1, 6).Select(i => new HighTemplarTranscriptSummary("t" + i, new string('x', 200), null)).ToList();
        ht.Push(FakeHighTemplar.Sample() with { Recent = many });
        Assert.Equal(3, svc.Snapshot.Recent.Count);
        Assert.All(svc.Snapshot.Recent, r => Assert.True(r.Summary.Length <= HighTemplarContract.MaxSummaryLength));
    }

    [Fact]
    public async Task Snapshot_with_incompatible_version_flips_to_version_mismatch()
    {
        var (svc, ht, _, _) = Make(); await using var _s = svc;
        await svc.StartAsync();
        ht.Push(FakeHighTemplar.Sample() with { ContractVersion = "3.0" });
        Assert.Equal(HighTemplarConnection.VersionMismatch, svc.Status.Connection);
    }

    [Fact]
    public async Task No_transcript_text_reaches_diagnostics_or_events()
    {
        var (svc, ht, _, diag) = Make(); await using var _s = svc;
        await svc.StartAsync();
        ht.Push(FakeHighTemplar.Sample("t1"));
        ht.ResultFor = c => HighTemplarCommandResult.Fail(HighTemplarFailureReason.Rejected, "rej", FakeHighTemplar.SecretText);
        await svc.InsertTranscriptAsync("t1", default);
        ht.ThrowOnSend = true; await svc.CopyTranscriptAsync("t1", default);
        var all = string.Join("\n", diag.Recent(500).Select(e => e.Component + e.Code + e.Message));
        Assert.DoesNotContain(FakeHighTemplar.SecretText, all);
        Assert.NotEmpty(all);
    }
}

public class HighTemplarRuntimeTests
{
    private static InvocationRequest Req(string id, InvocationSource src = InvocationSource.Keypad, params (string, string)[] args) =>
        new(id, src, args.ToDictionary(a => a.Item1, a => a.Item2), null);

    private static async Task<(Rig Rig, FakeHighTemplar Ht)> SetupAsync(Func<FakeHighTemplar, HighTemplarSnapshot?>? seed = null)
    {
        var ht = new FakeHighTemplar();
        var rig = await Rig.CreateAsync(highTemplar: ht);
        ht.Push(seed?.Invoke(ht) ?? FakeHighTemplar.Sample("t2"));
        return (rig, ht);
    }

    [Fact]
    public async Task Default_runtime_has_high_templar_unavailable_and_builtins_report_it()
    {
        await using var rig = await Rig.CreateAsync();
        Assert.Equal(HighTemplarConnection.Unavailable, rig.Rt.HighTemplar.Status.Connection);
        var r = await rig.Rt.Invoker.InvokeAsync(Req(HighTemplarIds.RecordToggle), default);
        Assert.Equal(InvocationOutcome.Unavailable, r.Outcome);
        var view = HighTemplarView.Build(rig.Rt.HighTemplar).View;
        Assert.All(view.Slots, s => { Assert.Equal(LiveState.Offline, s.State); Assert.Equal("OFF", s.Badge); });
    }

    [Theory]
    [InlineData(HighTemplarIds.RecordToggle, HighTemplarCommands.RecordToggle)]
    [InlineData(HighTemplarIds.RecordHoldStart, HighTemplarCommands.RecordHoldStart)]
    [InlineData(HighTemplarIds.RecordHoldStop, HighTemplarCommands.RecordHoldStop)]
    [InlineData(HighTemplarIds.ModeList, HighTemplarCommands.ModeList)]
    [InlineData(HighTemplarIds.RecentList, HighTemplarCommands.TranscriptRecentList)]
    [InlineData(HighTemplarIds.Transform, HighTemplarCommands.TranscriptTransform)]
    [InlineData(HighTemplarIds.Copy, HighTemplarCommands.TranscriptCopy)]
    [InlineData(HighTemplarIds.Insert, HighTemplarCommands.TranscriptInsert)]
    [InlineData(HighTemplarIds.AppOpen, HighTemplarCommands.AppOpen)]
    [InlineData(HighTemplarIds.LogsOpen, HighTemplarCommands.LogsOpen)]
    public async Task Builtin_calls_its_contract_command(string builtin, string command)
    {
        var (rig, ht) = await SetupAsync(); await using var _r = rig;
        var r = await rig.Rt.Invoker.InvokeAsync(Req(builtin), default);
        Assert.Equal(InvocationOutcome.Done, r.Outcome);
        Assert.Equal(command, Assert.Single(ht.Sent).Command);
    }

    [Fact]
    public async Task Mode_next_previous_wrap_and_select_uses_the_argument()
    {
        var (rig, ht) = await SetupAsync(); await using var _r = rig; // current mode m2
        await rig.Rt.Invoker.InvokeAsync(Req(HighTemplarIds.ModeNext), default);
        await rig.Rt.Invoker.InvokeAsync(Req(HighTemplarIds.ModePrevious), default);
        await rig.Rt.Invoker.InvokeAsync(Req(HighTemplarIds.ModeSelect, InvocationSource.Keypad, ("modeId", "m1")), default);
        Assert.Equal(new[] { "m3", "m1", "m1" }, ht.Sent.Select(s => s.Args!["modeId"]).ToArray());
        Assert.All(ht.Sent, s => Assert.Equal(HighTemplarCommands.ModeSelect, s.Command));
    }

    [Fact]
    public async Task Transcript_slots_select_the_matching_recent_item()
    {
        var (rig, ht) = await SetupAsync(); await using var _r = rig;
        foreach (var id in new[] { HighTemplarIds.Slot1, HighTemplarIds.Slot2, HighTemplarIds.Slot3 }) await rig.Rt.Invoker.InvokeAsync(Req(id), default);
        Assert.Equal(new[] { "t1", "t2", "t3" }, ht.Sent.Select(s => s.Args!["transcriptId"]).ToArray());
        Assert.All(ht.Sent, s => Assert.Equal(HighTemplarCommands.TranscriptSelect, s.Command));
    }

    [Fact]
    public async Task Insert_is_blocked_for_recipes_routines_and_rotation_and_needs_a_selection()
    {
        var (rig, ht) = await SetupAsync(); await using var _r = rig; // t2 selected
        foreach (var src in new[] { InvocationSource.Recipe, InvocationSource.Routine })
            Assert.Equal(InvocationOutcome.Blocked, (await rig.Rt.Invoker.InvokeAsync(Req(HighTemplarIds.Insert, src), default)).Outcome);
        Assert.Equal(InvocationOutcome.Blocked, (await rig.Rt.Invoker.InvokeAsync(Req(HighTemplarIds.Insert, InvocationSource.Dialpad, ("trigger", "rotation")), default)).Outcome);
        Assert.Empty(ht.Sent);
        ht.Push(FakeHighTemplar.Sample(selected: null));
        var none = await rig.Rt.Invoker.InvokeAsync(Req(HighTemplarIds.Insert), default);
        Assert.Equal(InvocationOutcome.Failed, none.Outcome);
        Assert.Empty(ht.Sent);
        ht.Push(FakeHighTemplar.Sample("t2"));
        var ok = await rig.Rt.Invoker.InvokeAsync(Req(HighTemplarIds.Insert), default);
        Assert.Equal(InvocationOutcome.Done, ok.Outcome);
        Assert.Equal("t2", ht.Sent.Single().Args!["transcriptId"]);
    }

    [Fact]
    public async Task Dial_and_roller_rotation_change_mode_and_slot_but_never_insert()
    {
        var (rig, ht) = await SetupAsync(); await using var _r = rig;
        await rig.Rt.Projection.ShowViewAsync(HighTemplarView.ViewId, true, default);
        await rig.Rt.Projection.WhenIdleAsync();
        var dp = MinimalSimulator.DialpadId;
        for (var i = 0; i < 12; i++)
        {
            rig.Sim.Rotate(dp, new ControlId(ControlKind.Dial, 0), i % 2 == 0 ? 3 : -2);
            rig.Sim.Rotate(dp, new ControlId(ControlKind.Roller, 0), i % 2 == 0 ? 1 : -1);
        }
        await rig.Rt.Projection.WhenIdleAsync();
        Assert.NotEmpty(ht.Sent);
        Assert.All(ht.Sent, s => Assert.Contains(s.Command, new[] { HighTemplarCommands.ModeSelect, HighTemplarCommands.TranscriptSelect }));
        Assert.DoesNotContain(ht.Sent, s => s.Command == HighTemplarCommands.TranscriptInsert);
        Assert.All(HighTemplarIds.RotationSafe, id => Assert.NotEqual(HighTemplarIds.Insert, id));
    }

    [Fact]
    public async Task Pressing_the_insert_tile_inserts_the_selected_transcript()
    {
        var (rig, ht) = await SetupAsync(); await using var _r = rig;
        await rig.Rt.Projection.ShowViewAsync(HighTemplarView.ViewId, true, default);
        await rig.Rt.Projection.WhenIdleAsync();
        var kp = MinimalSimulator.KeypadId; var key = new ControlId(ControlKind.LcdKey, 7);
        rig.Sim.Press(kp, key); rig.Sim.Release(kp, key);
        await rig.Rt.Projection.WhenIdleAsync();
        Assert.Equal(HighTemplarCommands.TranscriptInsert, Assert.Single(ht.Sent).Command);
    }

    [Fact]
    public async Task View_shows_state_slots_selection_and_honest_connection_problems()
    {
        var (rig, ht) = await SetupAsync(s => FakeHighTemplar.Sample("t2", HighTemplarDictationState.Recording)); await using var _r = rig;
        var v = HighTemplarView.Build(rig.Rt.HighTemplar).View;
        Assert.Equal(9, v.Slots.Count);
        Assert.Equal(LiveState.Running, v.Slots[0].State);
        Assert.Equal("Email", v.Slots[1].Label);
        Assert.Equal(LiveState.Current, v.Slots[4].State);   // slot 2 is selected
        Assert.Equal(LiveState.Idle, v.Slots[3].State);
        ht.Push(FakeHighTemplar.Sample("t2", ins: new HighTemplarInsertionResult(false, "t2", DateTimeOffset.UtcNow, new HighTemplarFailure(HighTemplarFailureReason.InsertFailed))));
        Assert.Equal(LiveState.Failed, HighTemplarView.Build(rig.Rt.HighTemplar).View.Slots[7].State);
        rig.Clock.Advance(TimeSpan.FromMinutes(5));
        var stale = HighTemplarView.Build(rig.Rt.HighTemplar).View;
        Assert.All(stale.Slots, s => { Assert.Equal(LiveState.Stale, s.State); Assert.Equal("OLD", s.Badge); });
        ht.Push(FakeHighTemplar.Sample("t2") with { ContractVersion = "9.0" });
        var mm = HighTemplarView.Build(rig.Rt.HighTemplar).View;
        Assert.All(mm.Slots, s => { Assert.Equal(LiveState.NeedsReview, s.State); Assert.Equal("VER", s.Badge); });
    }

    [Fact]
    public async Task Example_profile_tools_view_reaches_the_high_templar_page_and_loads_cleanly()
    {
        await using var rig = await Rig.CreateAsync();
        Assert.Empty(rig.Rt.Profile.Current.Issues.Where(i => i.Severity != "info"));
        var tools = rig.Rt.Profile.Current.Hardware.Views.First(v => v.ViewId == "tools");
        Assert.Contains(tools.Slots, s => s.ActionId == HighTemplarIds.Show);
        var r = await rig.Rt.Invoker.InvokeAsync(Req(HighTemplarIds.Show), default);
        Assert.Equal(InvocationOutcome.Done, r.Outcome);
        Assert.Equal(HighTemplarView.ViewId, rig.Rt.Projection.CurrentView.ViewId);
    }

    [Fact]
    public async Task Transcript_text_never_appears_in_history_events_diagnostics_or_messages()
    {
        var (rig, ht) = await SetupAsync(); await using var _r = rig;
        ht.ResultFor = c => HighTemplarCommandResult.Fail(HighTemplarFailureReason.Rejected, "rej", FakeHighTemplar.SecretText);
        var outputs = new List<string>();
        foreach (var id in new[] { HighTemplarIds.Copy, HighTemplarIds.Insert, HighTemplarIds.Transform, HighTemplarIds.Slot1 })
        {
            var r = await rig.Rt.Invoker.InvokeAsync(Req(id), default);
            outputs.Add(r.Message);
        }
        await rig.Rt.Projection.WhenIdleAsync();
        outputs.AddRange(rig.Rt.Diagnostics.Recent(500).Select(e => e.Message + e.Code));
        foreach (var f in Directory.EnumerateFiles(rig.Dir, "*", SearchOption.AllDirectories).Where(f => !f.Contains("profile")))
        {
            try { outputs.Add(File.ReadAllText(f)); } catch (IOException) { }
        }
        Assert.DoesNotContain(outputs, o => o.Contains(FakeHighTemplar.SecretText));
        Assert.NotEmpty(rig.Rt.HighTemplar.Snapshot.Recent); // the summary exists in memory only
    }
}
