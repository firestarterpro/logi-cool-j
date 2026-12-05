using System.Text.Json;
using LogiCoolJ.Contracts.Hardware;
using LogiCoolJ.Contracts.Runtime;
using LogiCoolJ.Runtime.Context;
using LogiCoolJ.Runtime.Hardware;
using LogiCoolJ.Runtime.Staging;
using LogiCoolJ.Runtime.Workspace;
using Xunit;

namespace LogiCoolJ.Runtime.Tests;

public class CompletionTests
{
    private static async Task Drop(Rig rig, object record)
    {
        Directory.CreateDirectory(rig.Rt.Completion.InboxDir);
        var path = Path.Combine(rig.Rt.Completion.InboxDir, $"{DateTime.UtcNow.Ticks:D19}-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(record));
        await rig.Rt.Completion.IngestAllAsync();
    }

    private static object Rec(Rig rig, string ev, string session = "s1", string turn = "t1", int[]? pids = null, string? msg = null, DateTimeOffset? at = null, string? cwd = null) => new
    {
        schema = 1, source = "claude-code", @event = ev, sessionId = session, cwd = cwd ?? rig.AlphaDir, message = msg, turnKey = turn, ancestorPids = pids ?? Array.Empty<int>(),
        receivedAt = (at ?? rig.Clock.GetUtcNow()).ToString("O"),
    };

    [Fact]
    public async Task Stop_becomes_completed_correlated_to_the_project_and_the_file_is_archived_not_deleted()
    {
        await using var rig = await Rig.CreateAsync();
        await Drop(rig, Rec(rig, "Stop"));
        var ev = Assert.Single(rig.Rt.Completion.Active);
        Assert.Equal(CompletionKind.Completed, ev.Kind);
        Assert.Equal("example-alpha", ev.ProjectId);
        Assert.Empty(Directory.GetFiles(rig.Rt.Completion.InboxDir, "*.json"));
        Assert.Single(Directory.GetFiles(Path.Combine(rig.Rt.Completion.InboxDir, "processed"), "*.json"));
        Assert.Null(ev.Summary); // completed events never carry assistant text
    }

    [Fact]
    public async Task Duplicate_hook_firing_is_deduped_and_a_new_turn_is_not()
    {
        await using var rig = await Rig.CreateAsync();
        await Drop(rig, Rec(rig, "Stop", turn: "a"));
        await Drop(rig, Rec(rig, "Stop", turn: "a"));
        Assert.Single(rig.Rt.Completion.Active);
        rig.Clock.Advance(TimeSpan.FromSeconds(5));
        await Drop(rig, Rec(rig, "Stop", turn: "b"));
        Assert.Single(rig.Rt.Completion.Active); // same session: the newer result supersedes the older one
        Assert.Contains("|b", rig.Rt.Completion.Active[0].DedupeKey);
    }

    [Fact]
    public async Task Notification_needs_input_is_redacted_and_superseded_by_the_next_stop()
    {
        await using var rig = await Rig.CreateAsync();
        await Drop(rig, Rec(rig, "Notification", turn: "n1", msg: "Claude needs permission, token=Zk3d9s8d7f6g5h4j"));
        var ev = Assert.Single(rig.Rt.Completion.Active);
        Assert.Equal(CompletionKind.NeedsInput, ev.Kind);
        Assert.DoesNotContain("Zk3d9s8d7f6g5h4j", ev.Summary);
        rig.Clock.Advance(TimeSpan.FromSeconds(3));
        await Drop(rig, Rec(rig, "Stop", turn: "s2"));
        Assert.Equal(CompletionKind.Completed, Assert.Single(rig.Rt.Completion.Active).Kind);
    }

    [Fact]
    public async Task Subagent_stop_unknown_events_and_bad_files_are_ignored_without_crashing()
    {
        await using var rig = await Rig.CreateAsync();
        await Drop(rig, Rec(rig, "SubagentStop"));
        await Drop(rig, Rec(rig, "PreToolUse"));
        Directory.CreateDirectory(rig.Rt.Completion.InboxDir);
        await File.WriteAllTextAsync(Path.Combine(rig.Rt.Completion.InboxDir, "0-bad.json"), "{ not json");
        await rig.Rt.Completion.IngestAllAsync();
        Assert.Empty(rig.Rt.Completion.Active);
        Assert.Empty(Directory.GetFiles(rig.Rt.Completion.InboxDir, "*.json"));
    }

    [Fact]
    public async Task Late_events_older_than_what_the_session_already_showed_are_dropped()
    {
        await using var rig = await Rig.CreateAsync();
        await Drop(rig, Rec(rig, "Stop", turn: "new", at: rig.Clock.GetUtcNow()));
        await Drop(rig, Rec(rig, "Stop", turn: "old", at: rig.Clock.GetUtcNow().AddMinutes(-5)));
        Assert.Equal("new", rig.Rt.Completion.Active.Single().DedupeKey.Split('|')[^1]);
    }

    [Fact]
    public async Task Window_is_correlated_only_when_unambiguous()
    {
        await using var rig = await Rig.CreateAsync();
        rig.Windows.Add(11, 500, "WindowsTerminal", "alpha - pwsh");
        await Drop(rig, Rec(rig, "Stop", session: "a", turn: "1", pids: new[] { 9999, 500 }));
        var ev = rig.Rt.Completion.Active.Single();
        Assert.Equal(11, ev.Window!.Hwnd);
        Assert.True(rig.Rt.Completion.Items().Single().WindowVerified);

        rig.Windows.Add(12, 500, "WindowsTerminal", "other tab");
        await Drop(rig, Rec(rig, "Stop", session: "b", turn: "1", pids: new[] { 500 }, cwd: Path.Combine(rig.Dir, "nowhere", "zzz")));
        Assert.Null(rig.Rt.Completion.Active.First(e => e.SessionId == "b").Window); // two windows, no unique evidence: do not guess
        await Drop(rig, Rec(rig, "Stop", session: "c", turn: "1", pids: new[] { 500 }));
        Assert.Equal(11, rig.Rt.Completion.Active.First(e => e.SessionId == "c").Window!.Hwnd); // title contains the folder name
    }

    [Fact]
    public async Task Return_to_work_activates_only_a_verified_window()
    {
        await using var rig = await Rig.CreateAsync();
        rig.Windows.Add(11, 500, "WindowsTerminal", "alpha");
        await Drop(rig, Rec(rig, "Stop", pids: new[] { 500 }));
        var id = rig.Rt.Completion.Active.Single().EventId;
        Assert.True(await rig.Rt.Completion.ReturnToWorkAsync(id, default));
        Assert.Equal(new long[] { 11 }, rig.Windows.Activated);
        rig.Windows.Alive.Remove(11);
        Assert.False(await rig.Rt.Completion.ReturnToWorkAsync(id, default));
        Assert.Single(rig.Windows.Activated);
        var r = await rig.Rt.Invoker.InvokeAsync(new InvocationRequest("catcher.return", InvocationSource.Recipe, new Dictionary<string, string> { ["eventId"] = id }, null), default);
        Assert.Equal(InvocationOutcome.Blocked, r.Outcome);
    }

    [Fact]
    public async Task Source_health_and_staleness_follow_age()
    {
        await using var rig = await Rig.CreateAsync();
        Assert.False(rig.Rt.Completion.Sources.Single().Available);
        Assert.Contains("No events", rig.Rt.Completion.Sources.Single().Detail);
        await Drop(rig, Rec(rig, "Stop"));
        Assert.True(rig.Rt.Completion.Sources.Single().Available);
        Assert.False(rig.Rt.Completion.Items().Single().Stale);
        rig.Clock.Advance(TimeSpan.FromMinutes(31));
        Assert.True(rig.Rt.Completion.Items().Single().Stale);
        rig.Clock.Advance(TimeSpan.FromHours(25));
        Assert.False(rig.Rt.Completion.Sources.Single().Available);
    }

    [Fact]
    public async Task Hardware_alert_glows_the_catcher_tile_without_changing_view_or_focus()
    {
        await using var rig = await Rig.CreateAsync();
        await rig.Rt.Projection.WhenIdleAsync();
        await Drop(rig, Rec(rig, "Notification", msg: "needs you"));
        await rig.Rt.Projection.WhenIdleAsync();
        Assert.Equal("home", rig.Rt.Projection.CurrentView.ViewId);
        var tile = rig.Rt.Projection.RenderPreview().Tiles.Single(t => t.Slot.ActionId == "catcher.open");
        Assert.Equal(LiveState.NeedsInput, tile.Slot.State);
        Assert.Equal("1", tile.Slot.Badge);
        Assert.Empty(rig.Windows.Activated);
        var batch = rig.Sim.Rendered.Last(b => b.DeviceId == MinimalSimulator.KeypadId);
        Assert.Contains(batch.Commands.OfType<EdgeGlow>(), g => g.TileIndex == tile.Index && g.ThicknessPx > 0);
        await rig.Rt.Completion.AcknowledgeAllAsync();
        await rig.Rt.Projection.WhenIdleAsync();
        Assert.Equal(LiveState.Idle, rig.Rt.Projection.RenderPreview().Tiles.Single(t => t.Slot.ActionId == "catcher.open").Slot.State);
    }

    [Fact]
    public async Task Catcher_view_choose_is_the_deliberate_return()
    {
        await using var rig = await Rig.CreateAsync();
        rig.Windows.Add(11, 500, "WindowsTerminal", "alpha");
        await Drop(rig, Rec(rig, "Stop", pids: new[] { 500 }));
        await rig.Rt.Projection.ShowViewAsync("catcher", true, default);
        rig.Sim.Press(MinimalSimulator.KeypadId, new ControlId(ControlKind.LcdKey, 0)); rig.Sim.Release(MinimalSimulator.KeypadId, new ControlId(ControlKind.LcdKey, 0));
        await rig.Rt.Projection.WhenIdleAsync();
        Assert.Empty(rig.Windows.Activated); // tap only selects
        rig.Sim.Press(MinimalSimulator.DialpadId, new ControlId(ControlKind.Button, 0)); rig.Sim.Release(MinimalSimulator.DialpadId, new ControlId(ControlKind.Button, 0));
        await rig.Rt.Projection.WhenIdleAsync();
        Assert.Equal(new long[] { 11 }, rig.Windows.Activated);
    }
}

public class WorkspaceTests
{
    private sealed class SlowLauncher : ISystemLauncher
    {
        public void Launch(string path, string? args, string? workingDirectory) => Thread.Sleep(300);
        public void OpenUrl(string url) => Thread.Sleep(300);
        public void OpenTerminal(string workingDirectory) => Thread.Sleep(300);
    }

    [Fact]
    public async Task Opens_every_item_kind_in_order_and_resolves_windows_once()
    {
        await using var rig = await Rig.CreateAsync();
        await File.WriteAllTextAsync(Path.Combine(rig.AlphaDir, "README.md"), "x");
        var rep = await rig.Rt.Workspaces.PrepareAsync("workspace-alpha", null, default);
        Assert.True(rep.Complete);
        Assert.Equal(new[] { "folder", "terminal", "readme", "docs", "notes" }, rep.Items.Select(i => i.ItemId).ToArray());
        Assert.All(rep.Items, i => Assert.Equal(WorkspaceItemOutcome.Opened, i.Outcome));
        Assert.Contains("explorer.exe", rig.Launcher.Launched);
        Assert.Equal(new[] { rig.AlphaDir }, rig.Launcher.Terminals);
        Assert.Single(rig.Launcher.Urls);
        Assert.Equal(1, rig.Windows.ListCalls);
    }

    [Fact]
    public async Task Verified_existing_windows_are_reused_instead_of_duplicated()
    {
        await using var rig = await Rig.CreateAsync();
        await File.WriteAllTextAsync(Path.Combine(rig.AlphaDir, "README.md"), "x");
        rig.Windows.Add(1, 10, "explorer", "alpha");
        rig.Windows.Add(2, 20, "WindowsTerminal", "pwsh - alpha");
        rig.Windows.Add(3, 30, "Code", "README.md - alpha");
        rig.Windows.Add(4, 40, "notepad", "Untitled");
        var rep = await rig.Rt.Workspaces.PrepareAsync("workspace-alpha", null, default);
        Assert.Equal(WorkspaceItemOutcome.Reused, rep.Items.Single(i => i.ItemId == "folder").Outcome);
        Assert.Equal(WorkspaceItemOutcome.Reused, rep.Items.Single(i => i.ItemId == "terminal").Outcome);
        Assert.Equal(WorkspaceItemOutcome.Reused, rep.Items.Single(i => i.ItemId == "readme").Outcome);
        Assert.Equal(WorkspaceItemOutcome.Reused, rep.Items.Single(i => i.ItemId == "notes").Outcome);
        Assert.Empty(rig.Launcher.Terminals); Assert.DoesNotContain("explorer.exe", rig.Launcher.Launched);
        Assert.Empty(rig.Windows.Activated); // preparing a workspace never steals focus
    }

    [Fact]
    public async Task Missing_optional_items_do_not_fail_the_workspace_and_failed_ones_can_be_retried()
    {
        await using var rig = await Rig.CreateAsync(); // README.md does not exist here
        rig.Launcher.FailTerminal = true;
        var rep = await rig.Rt.Workspaces.PrepareAsync("workspace-alpha", null, default);
        Assert.Equal(WorkspaceItemOutcome.Missing, rep.Items.Single(i => i.ItemId == "readme").Outcome);
        Assert.Equal(WorkspaceItemOutcome.Failed, rep.Items.Single(i => i.ItemId == "terminal").Outcome);
        Assert.False(rep.Complete);
        Assert.Equal(WorkspaceItemOutcome.Opened, rep.Items.Single(i => i.ItemId == "folder").Outcome);

        rig.Launcher.FailTerminal = false;
        var retry = await rig.Rt.Workspaces.PrepareItemsAsync("workspace-alpha", new[] { "terminal" }, null, default);
        Assert.True(retry.Complete);
        Assert.Equal(WorkspaceItemOutcome.Opened, retry.Items.Single(i => i.ItemId == "terminal").Outcome);
        Assert.Equal(5, retry.Items.Count); // retried entries replace, the rest are kept
        Assert.Single(rig.Launcher.Terminals);
    }

    [Fact]
    public async Task Independent_items_prepare_in_parallel()
    {
        await using var rig = await Rig.CreateAsync();
        var mgr = new WorkspaceManager(() => rig.Rt.Profile.Current, rig.Windows, new SlowLauncher(), rig.Rt.Diagnostics, rig.Rt.Events, rig.Clock);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await mgr.PrepareAsync("workspace-alpha", null, default);
        Assert.True(sw.ElapsedMilliseconds < 1000, $"took {sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public async Task Builtin_opens_a_workspace_and_unknown_ids_fail_cleanly()
    {
        await using var rig = await Rig.CreateAsync();
        var r = await rig.Rt.Invoker.InvokeAsync(new InvocationRequest("workspace.open", InvocationSource.Dashboard, new Dictionary<string, string> { ["workspaceId"] = "workspace-alpha" }, null), default);
        Assert.NotEqual(InvocationOutcome.Unavailable, r.Outcome);
        var bad = await rig.Rt.Invoker.InvokeAsync(new InvocationRequest("workspace.open", InvocationSource.Dashboard, new Dictionary<string, string> { ["workspaceId"] = "nope" }, null), default);
        Assert.Equal(InvocationOutcome.Failed, bad.Outcome);
        Assert.Empty(rig.Runner.Specs); // no command is ever run by a workspace
    }

    [Fact]
    public async Task Workspace_view_choose_opens_the_selected_workspace()
    {
        await using var rig = await Rig.CreateAsync();
        await rig.Rt.Projection.ShowViewAsync("workspace", true, default);
        rig.Sim.Press(MinimalSimulator.KeypadId, new ControlId(ControlKind.LcdKey, 0)); rig.Sim.Release(MinimalSimulator.KeypadId, new ControlId(ControlKind.LcdKey, 0));
        await rig.Rt.Projection.WhenIdleAsync();
        Assert.Empty(rig.Launcher.Terminals);
        rig.Sim.Press(MinimalSimulator.DialpadId, new ControlId(ControlKind.Button, 0)); rig.Sim.Release(MinimalSimulator.DialpadId, new ControlId(ControlKind.Button, 0));
        await rig.Rt.Projection.WhenIdleAsync();
        Assert.Single(rig.Launcher.Terminals);
    }
}
