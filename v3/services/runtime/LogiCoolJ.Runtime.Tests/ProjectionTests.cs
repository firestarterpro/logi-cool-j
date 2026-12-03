using LogiCoolJ.Contracts.Hardware;
using LogiCoolJ.Contracts.Runtime;
using LogiCoolJ.Runtime.Hardware;
using LogiCoolJ.Runtime.Staging;
using Xunit;

namespace LogiCoolJ.Runtime.Tests;

public class RenderTests
{
    [Fact]
    public async Task Home_view_renders_nine_tiles_with_glow_commands_atomically()
    {
        await using var rig = await Rig.CreateAsync();
        await rig.Rt.Projection.WhenIdleAsync();
        var batch = rig.Sim.Rendered.First(b => b.DeviceId == MinimalSimulator.KeypadId); // first paint is the full grid
        Assert.True(batch.Atomic);
        Assert.Equal(9, batch.Commands.OfType<TileRender>().Count());
        Assert.Equal(9, batch.Commands.OfType<EdgeGlow>().Count());
        Assert.Contains(batch.Commands, c => c is BrightnessSet { Level: 80 });
        Assert.All(batch.Commands.OfType<TileRender>(), t => { Assert.Equal(90, t.Image.Width); Assert.Equal(90 * 90 * 4, t.Image.Bgra.Length); });
        Assert.Equal(9, rig.Sim.CurrentTiles(MinimalSimulator.KeypadId).Count);
    }

    [Fact]
    public void Tiles_show_label_icon_state_colour_and_badge_and_differ_by_state()
    {
        var slot = new SlotAssignment(0, SlotRole.Pinned, "a", "Status", "check", LiveState.Idle, null);
        var idle = TileRenderer.Render(slot, 90, 90, false);
        Assert.NotEqual(0, idle.Bgra.Distinct().Count() - 1);
        var colors = Enum.GetValues<LiveState>().Select(s => Convert.ToHexString(TileRenderer.Render(slot with { State = s }, 90, 90, false).Bgra)).Distinct().Count();
        Assert.Equal(Enum.GetValues<LiveState>().Length, colors);
        var badge = TileRenderer.Render(slot with { Badge = "REV", State = LiveState.NeedsReview }, 90, 90, false);
        var noBadge = TileRenderer.Render(slot with { State = LiveState.NeedsReview }, 90, 90, false);
        Assert.NotEqual(Convert.ToHexString(badge.Bgra), Convert.ToHexString(noBadge.Bgra));
        var selected = TileRenderer.Render(slot, 90, 90, true);
        Assert.NotEqual(Convert.ToHexString(idle.Bgra), Convert.ToHexString(selected.Bgra));
        // an empty slot is dark and quiet
        var empty = TileRenderer.Render(new SlotAssignment(1, SlotRole.Empty, null, null, null, LiveState.Idle, null), 90, 90, false);
        Assert.Equal(1, empty.Bgra.Where((b, i) => i % 4 != 3).Distinct().Count() <= 3 ? 1 : 0);
    }

    [Fact]
    public void Long_labels_wrap_and_truncate_instead_of_overflowing()
    {
        var slot = new SlotAssignment(0, SlotRole.Pinned, "a", "An extremely long label that cannot possibly fit on one tile", null, LiveState.Idle, null);
        var img = TileRenderer.Render(slot, 90, 90, false);
        Assert.Equal(90 * 90 * 4, img.Bgra.Length);
    }

    [Fact]
    public void Png_encoder_writes_a_valid_header()
    {
        var png = PngEncoder.Encode(TileRenderer.Render(new SlotAssignment(0, SlotRole.Pinned, "a", "X", null, LiveState.Idle, null), 32, 32, false));
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, png[..4]);
        Assert.Equal(32, (png[16] << 24) | (png[17] << 16) | (png[18] << 8) | png[19]);
    }
}

public class GestureRoutingTests
{
    private sealed class RecordingInvoker : LogiCoolJ.Contracts.Runtime.IActionInvoker
    {
        public List<InvocationRequest> Calls { get; } = new();
        public Task<InvocationResult> InvokeAsync(InvocationRequest request, CancellationToken ct) { Calls.Add(request); return Task.FromResult(new InvocationResult(request.ActionId, InvocationOutcome.Done, "ok", null, null)); }
    }

    private static async Task<(Rig Rig, HardwareProjection P, RecordingInvoker Inv)> SetupAsync()
    {
        var rig = await Rig.CreateAsync();
        var inv = new RecordingInvoker();
        var p = new HardwareProjection(rig.Sim, () => rig.Rt.Profile.Current, inv, rig.Rt.Staging, rig.Clock, rig.Rt.Diagnostics, rig.Rt.Events);
        p.RegisterDynamicView(MasterShellView.ViewId, () => MasterShellView.Build(rig.Rt.Staging));
        p.Attach();
        return (rig, p, inv);
    }

    private static ControlId Key(int i) => new(ControlKind.LcdKey, i);
    private static void Tap(Rig rig, string dev, ControlId c) { rig.Sim.Press(dev, c); rig.Sim.Release(dev, c); }

    [Fact]
    public async Task Tap_on_a_pinned_tile_selects_it_and_invokes_its_binding()
    {
        var (rig, p, inv) = await SetupAsync(); await using var _ = rig;
        Tap(rig, MinimalSimulator.KeypadId, Key(2));
        await p.WhenIdleAsync();
        var call = Assert.Single(inv.Calls);
        Assert.Equal("example.project-status", call.ActionId);
        Assert.Equal(InvocationSource.Keypad, call.Source);
        Assert.Equal(2, p.SelectedTile);
    }

    [Fact]
    public async Task Empty_tiles_do_nothing()
    {
        var (rig, p, inv) = await SetupAsync(); await using var _ = rig;
        Tap(rig, MinimalSimulator.KeypadId, Key(5));
        await p.WhenIdleAsync();
        Assert.Empty(inv.Calls); Assert.Null(p.SelectedTile);
    }

    [Fact]
    public async Task Page_keys_move_between_views_and_the_chord_goes_home()
    {
        var (rig, p, _) = await SetupAsync(); await using var _r = rig;
        var kp = MinimalSimulator.KeypadId;
        Tap(rig, kp, new(ControlKind.PageKey, 1)); await p.WhenIdleAsync();
        Assert.Equal("tools", p.CurrentView.ViewId);
        Tap(rig, kp, new(ControlKind.PageKey, 1)); await p.WhenIdleAsync();
        Assert.Equal("home", p.CurrentView.ViewId); // wraps
        Tap(rig, kp, new(ControlKind.PageKey, 0)); await p.WhenIdleAsync();
        Assert.Equal("tools", p.CurrentView.ViewId);
        rig.Sim.Press(kp, new(ControlKind.PageKey, 0)); rig.Sim.Press(kp, new(ControlKind.PageKey, 1));
        rig.Sim.Release(kp, new(ControlKind.PageKey, 0)); rig.Sim.Release(kp, new(ControlKind.PageKey, 1));
        await p.WhenIdleAsync();
        Assert.Equal("home", p.CurrentView.ViewId);
        Assert.Equal(new[] { "home" }, p.ViewStack);
    }

    [Fact]
    public async Task Dial_moves_selection_but_never_invokes_and_the_roller_changes_scope()
    {
        var (rig, p, inv) = await SetupAsync(); await using var _r = rig;
        var dp = MinimalSimulator.DialpadId;
        rig.Sim.Rotate(dp, new(ControlKind.Dial, 0), 1); await p.WhenIdleAsync();
        var first = p.SelectedTile;
        rig.Sim.Rotate(dp, new(ControlKind.Dial, 0), 1); await p.WhenIdleAsync();
        Assert.NotNull(first); Assert.NotEqual(first, p.SelectedTile);
        rig.Sim.Rotate(dp, new(ControlKind.Dial, 0), -3); await p.WhenIdleAsync();
        Assert.Empty(inv.Calls);
        Assert.Equal(NavScope.Tiles, p.Scope);
        rig.Sim.Rotate(dp, new(ControlKind.Roller, 0), 1); await p.WhenIdleAsync();
        Assert.Equal(NavScope.Views, p.Scope);
        rig.Sim.Rotate(dp, new(ControlKind.Dial, 0), 1); await p.WhenIdleAsync();
        Assert.Equal("tools", p.CurrentView.ViewId);
        Assert.Empty(inv.Calls);
    }

    [Fact]
    public async Task Choose_invokes_the_selected_tile_and_back_restores_the_prior_selection()
    {
        var (rig, p, inv) = await SetupAsync(); await using var _r = rig;
        var dp = MinimalSimulator.DialpadId;
        Tap(rig, MinimalSimulator.KeypadId, Key(1)); await p.WhenIdleAsync(); inv.Calls.Clear();
        Tap(rig, dp, new(ControlKind.Button, 0)); await p.WhenIdleAsync(); // Choose
        Assert.Equal("example.copy-review-prompt", Assert.Single(inv.Calls).ActionId);
        Assert.Equal(InvocationSource.Dialpad, inv.Calls[0].Source);
        await p.ShowViewAsync("tools", push: true, default);
        Assert.Null(p.SelectedTile);
        Tap(rig, dp, new(ControlKind.Button, 1)); await p.WhenIdleAsync(); // Back
        Assert.Equal("home", p.CurrentView.ViewId);
        Assert.Equal(1, p.SelectedTile);
    }

    [Fact]
    public async Task Dashboard_and_ack_buttons_never_invoke_actions_or_change_focus()
    {
        var (rig, p, inv) = await SetupAsync(); await using var _r = rig;
        var asked = 0; p.DashboardRequested += (_, _) => asked++;
        await p.AlertAsync("example.provider-ping", LiveState.Completed, default);
        Assert.Contains(p.RenderPreview().Tiles, t => t.Slot.ActionId == "example.provider-ping" && t.Slot.State == LiveState.Completed && t.Slot.Badge == "OK");
        Tap(rig, MinimalSimulator.DialpadId, new(ControlKind.Button, 2)); await p.WhenIdleAsync();
        Assert.Equal(1, asked);
        Tap(rig, MinimalSimulator.DialpadId, new(ControlKind.Button, 3)); await p.WhenIdleAsync();
        Assert.All(p.RenderPreview().Tiles, t => Assert.True(t.Slot.State == LiveState.Idle));
        Assert.Empty(inv.Calls);
    }

    [Fact]
    public async Task A_press_keeps_the_meaning_it_had_when_pressed_even_if_the_view_changes_before_release()
    {
        var (rig, p, inv) = await SetupAsync(); await using var _r = rig;
        rig.Sim.Press(MinimalSimulator.KeypadId, Key(0)); // home tile 0 = mastershell.capture
        await p.ShowViewAsync("tools", false, default);   // tools tile 0 = example.open-docs
        rig.Sim.Release(MinimalSimulator.KeypadId, Key(0));
        await p.WhenIdleAsync();
        Assert.Equal("mastershell.capture", Assert.Single(inv.Calls).ActionId);
    }

    [Fact]
    public async Task Holding_a_tile_requests_detail_and_executes_nothing()
    {
        var (rig, p, inv) = await SetupAsync(); await using var _r = rig;
        (string? Action, string? Tx)? detail = null; p.DetailRequested += (_, d) => detail = d;
        rig.Sim.Press(MinimalSimulator.KeypadId, Key(2));
        rig.Sim.AdvanceTime(TimeSpan.FromMilliseconds(600));
        rig.Sim.Release(MinimalSimulator.KeypadId, Key(2));
        await p.WhenIdleAsync();
        Assert.Equal("example.project-status", detail?.Action);
        Assert.Empty(inv.Calls);
    }

    [Fact]
    public async Task Choose_on_a_staged_item_without_a_current_approval_opens_review_and_does_not_run()
    {
        await using var rig = await Rig.CreateAsync();
        rig.Clip.Text = "Write-Output from-pad";
        var cap = await rig.Rt.Invoker.InvokeAsync(new InvocationRequest("mastershell.capture", InvocationSource.Keypad, new Dictionary<string, string> { ["projectId"] = "example-alpha" }, null), default);
        var id = cap.TransactionId!;
        var review = new List<string>(); rig.Rt.Projection.ReviewRequested += (_, t) => review.Add(t);
        await rig.Rt.Projection.ShowViewAsync("mastershell", true, default);
        Tap(rig, MinimalSimulator.KeypadId, Key(0)); // tap selects only
        await rig.Rt.Projection.WhenIdleAsync();
        Assert.Equal(0, rig.Runner.Count);
        Assert.Equal(0, rig.Rt.Projection.SelectedTile);
        Tap(rig, MinimalSimulator.DialpadId, new(ControlKind.Button, 0)); // Choose
        await rig.Rt.Projection.WhenIdleAsync();
        Assert.Equal(new[] { id }, review);
        Assert.Equal(0, rig.Runner.Count);
        Assert.Equal(StagingState.Staged, (await rig.Rt.Staging.GetAsync(id, default))!.State);
    }

    [Fact]
    public async Task Choose_on_an_approved_staged_item_runs_it_and_a_stale_approval_does_not()
    {
        await using var rig = await Rig.CreateAsync();
        var (tx, _) = await rig.StageApproveAsync("Write-Output from-pad");
        await rig.Rt.Projection.ShowViewAsync("mastershell", true, default);
        Tap(rig, MinimalSimulator.KeypadId, Key(0)); await rig.Rt.Projection.WhenIdleAsync();
        Assert.Equal(LiveState.Current, rig.Rt.Projection.RenderPreview().Tiles[0].Slot.State);
        rig.Clock.Advance(TimeSpan.FromMinutes(11)); // approval goes stale
        Tap(rig, MinimalSimulator.DialpadId, new(ControlKind.Button, 0)); await rig.Rt.Projection.WhenIdleAsync();
        Assert.Equal(0, rig.Runner.Count);

        var (tx2, _) = await rig.StageApproveAsync("Write-Output from-pad-2");
        await rig.Rt.Projection.ShowViewAsync("mastershell", false, default);
        var idx = rig.Rt.Projection.RenderPreview().Tiles.First(t => t.Slot.State == LiveState.Current).Index;
        Tap(rig, MinimalSimulator.KeypadId, Key(idx)); await rig.Rt.Projection.WhenIdleAsync();
        Tap(rig, MinimalSimulator.DialpadId, new(ControlKind.Button, 0)); await rig.Rt.Projection.WhenIdleAsync();
        Assert.Equal(0, rig.Runner.Count); // first Choose only arms
        Assert.True(rig.Rt.Projection.IsArmed);
        var armed = rig.Rt.Projection.RenderPreview().Tiles[idx].Slot;
        Assert.Equal("Run?", armed.Label); Assert.Equal(LiveState.Armed, armed.State);
        Tap(rig, MinimalSimulator.DialpadId, new(ControlKind.Button, 0)); await rig.Rt.Projection.WhenIdleAsync();
        Assert.Equal(1, rig.Runner.Count);
        Assert.Equal(StagingState.Succeeded, (await rig.Rt.Staging.GetAsync(tx2.TransactionId, default))!.State);
        Assert.Equal(StagingState.Expired, (await rig.Rt.Staging.GetAsync(tx.TransactionId, default))!.State);
    }

    [Fact]
    public async Task Capture_from_the_keypad_pushes_the_mastershell_view_with_the_new_item_selected()
    {
        await using var rig = await Rig.CreateAsync();
        rig.Clip.Text = "Write-Output via-key";
        var ready = await rig.Rt.Staging.ListActiveAsync(default); Assert.Empty(ready);
        Tap(rig, MinimalSimulator.KeypadId, Key(0)); // home tile 0 = capture
        await rig.Rt.Projection.WhenIdleAsync();
        Assert.Equal("mastershell", rig.Rt.Projection.CurrentView.ViewId);
        Assert.Equal(new[] { "home", "mastershell" }, rig.Rt.Projection.ViewStack);
        Assert.Equal(0, rig.Runner.Count);
        Assert.Equal(1, (await rig.Rt.Staging.ListActiveAsync(default)).Count);
    }

    [Fact]
    public async Task Disconnect_and_reconnect_repaint_the_view()
    {
        await using var rig = await Rig.CreateAsync();
        rig.Sim.Disconnect(DeviceKind.Keypad);
        var before = rig.Sim.Rendered.Count;
        rig.Sim.Connect(DeviceKind.Keypad);
        await rig.Rt.Projection.WhenIdleAsync();
        Assert.True(rig.Sim.Rendered.Count > before);
    }

    private static async Task<(Rig Rig, int Idx, string Id)> ApprovedOnPadAsync()
    {
        var rig = await Rig.CreateAsync();
        var (tx, _) = await rig.StageApproveAsync("Write-Output armed");
        await rig.Rt.Projection.ShowViewAsync("mastershell", true, default);
        Tap(rig, MinimalSimulator.KeypadId, Key(0)); await rig.Rt.Projection.WhenIdleAsync();
        Tap(rig, MinimalSimulator.DialpadId, new(ControlKind.Button, 0)); await rig.Rt.Projection.WhenIdleAsync();
        Assert.True(rig.Rt.Projection.IsArmed);
        return (rig, 0, tx.TransactionId);
    }

    [Fact]
    public async Task A_second_press_of_the_same_tile_commits_an_armed_item()
    {
        var (rig, idx, id) = await ApprovedOnPadAsync(); await using var _r = rig;
        Tap(rig, MinimalSimulator.KeypadId, Key(idx)); await rig.Rt.Projection.WhenIdleAsync();
        Assert.Equal(1, rig.Runner.Count);
        Assert.Equal(StagingState.Succeeded, (await rig.Rt.Staging.GetAsync(id, default))!.State);
        Assert.False(rig.Rt.Projection.IsArmed);
    }

    [Fact]
    public async Task Any_other_input_or_a_timeout_disarms()
    {
        var (rig, idx, _) = await ApprovedOnPadAsync(); await using var _r = rig;
        rig.Sim.Rotate(MinimalSimulator.DialpadId, new(ControlKind.Dial, 0), 1); await rig.Rt.Projection.WhenIdleAsync();
        Assert.False(rig.Rt.Projection.IsArmed);
        Tap(rig, MinimalSimulator.KeypadId, Key(idx)); await rig.Rt.Projection.WhenIdleAsync(); // reselect
        Tap(rig, MinimalSimulator.DialpadId, new(ControlKind.Button, 0)); await rig.Rt.Projection.WhenIdleAsync(); // arms again
        Assert.True(rig.Rt.Projection.IsArmed);
        rig.Clock.Advance(TimeSpan.FromSeconds(5));
        Assert.False(rig.Rt.Projection.IsArmed);
        Tap(rig, MinimalSimulator.DialpadId, new(ControlKind.Button, 0)); await rig.Rt.Projection.WhenIdleAsync(); // too late: re-arms instead of running
        Assert.Equal(0, rig.Runner.Count);
    }

    [Fact]
    public async Task A_fingerprint_change_disarms()
    {
        var (rig, idx, id) = await ApprovedOnPadAsync(); await using var _r = rig;
        var tx = (await rig.Rt.Staging.GetAsync(id, default))!;
        await rig.Rt.Staging.EditAsync(id, tx.Command with { Text = "Write-Output changed" }, default);
        await rig.Rt.Projection.WhenIdleAsync();
        Assert.False(rig.Rt.Projection.IsArmed);
        Tap(rig, MinimalSimulator.KeypadId, Key(idx)); await rig.Rt.Projection.WhenIdleAsync();
        Assert.Equal(0, rig.Runner.Count);
    }
}
