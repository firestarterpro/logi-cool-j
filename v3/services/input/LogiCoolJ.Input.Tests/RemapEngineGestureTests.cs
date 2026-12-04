using LogiCoolJ.Contracts.Input;
using static LogiCoolJ.Input.Tests.H;

namespace LogiCoolJ.Input.Tests;

public class RemapEngineGestureTests
{
    private const MouseButton Mid = MouseButton.Middle;

    private static RemapEngine With(GestureButtonDefinition g, params InputBinding[] bindings) => Engine(gestures: new[] { g }, bindings: bindings);

    /// <summary>Press at (100,100), send moves, release.</summary>
    private static EngineDecision Run(RemapEngine e, params (int x, int y)[] moves)
    {
        e.Down(Mid, 100, 100);
        foreach (var (x, y) in moves) e.Move(x, y);
        return e.Up(Mid);
    }

    [Fact]
    public void Down_and_moves_are_suppressed_and_gesture_is_active()
    {
        var e = With(Gesture());
        var d = e.Down(Mid, 100, 100);
        Assert.True(d.Suppress);
        Assert.Empty(d.Inject);
        Assert.Empty(d.Actions);
        Assert.True(e.GestureActive);
        Assert.True(e.Move(110, 100).Suppress);
        Assert.True(e.Move(120, 100).Suppress);
    }

    [Fact]
    public void Move_deltas_accumulate_from_start_plus_delta_positions()
    {
        // Threshold 70: only the accumulated 30 + 50 = 80 reaches it; neither move nor the final position (50) does alone.
        var e = With(Gesture(threshold: 70));
        var up = Run(e, (130, 100), (150, 100));
        Assert.Equal(new[] { "g.right" }, ActionIds(up));
        Assert.Equal("Gesture:g:right", up.Actions[0].Trigger);
        Assert.True(up.Actions[0].FromMouse);
        Assert.True(up.Suppress);
        Assert.False(e.GestureActive);
    }

    [Theory]
    [InlineData(60, 0, "right")]
    [InlineData(-60, 0, "left")]
    [InlineData(0, 60, "down")]
    [InlineData(0, -60, "up")]
    [InlineData(50, -70, "up")]      // dominant axis wins
    [InlineData(-80, 30, "left")]
    [InlineData(30, 90, "down")]
    [InlineData(50, 50, "right")]    // tie goes horizontal
    [InlineData(-50, 50, "left")]
    public void Direction_follows_dominant_axis_and_sign(int dx, int dy, string dir)
    {
        var e = With(Gesture());
        var up = Run(e, (100 + dx, 100 + dy));
        Assert.Equal(new[] { "g." + dir }, ActionIds(up));
        Assert.Empty(up.Inject);
        Assert.Equal($"Gesture:g:{dir}", up.Actions[0].Trigger);
    }

    [Fact]
    public void Direction_slot_arguments_are_forwarded()
    {
        var e = With(Gesture());
        var a = Assert.Single(Run(e, (40, 100)).Actions);
        Assert.Equal("v", a.Arguments!["k"]);
    }

    [Fact]
    public void Threshold_boundary_39_is_click_40_is_direction()
    {
        Assert.Equal(new[] { "g.click" }, ActionIds(Run(With(Gesture()), (139, 100))));
        Assert.Equal(new[] { "g.right" }, ActionIds(Run(With(Gesture()), (140, 100))));
    }

    [Fact]
    public void Threshold_is_clamped_to_at_least_five()
    {
        var e = With(Gesture(threshold: 1));
        Assert.Equal(new[] { "g.click" }, ActionIds(Run(e, (104, 100))));
        Assert.Equal(new[] { "g.right" }, ActionIds(Run(e, (105, 100))));
    }

    [Fact]
    public void Small_movement_runs_click_slot()
    {
        var up = Run(With(Gesture()), (110, 105));
        Assert.Equal(new[] { "g.click" }, ActionIds(up));
        Assert.Empty(up.Inject);
        Assert.Equal("Gesture:g:click", up.Actions[0].Trigger);
    }

    [Fact]
    public void Click_without_slot_injects_the_native_click()
    {
        var up = Run(With(Gesture(click: false)));
        Assert.True(up.Suppress);
        Assert.Empty(up.Actions);
        Assert.Equal(new[] { SyntheticInput.Mouse(Mid, true), SyntheticInput.Mouse(Mid, false) }, up.Inject);
    }

    [Theory]
    [InlineData(0, -60)]
    [InlineData(0, 60)]
    [InlineData(-60, 0)]
    [InlineData(60, 0)]
    public void Missing_direction_slot_does_nothing_and_injects_nothing(int dx, int dy)
    {
        var e = With(Gesture(up: false, down: false, left: false, right: false));
        var up = Run(e, (100 + dx, 100 + dy));
        Assert.True(up.Suppress);
        Assert.Empty(up.Actions);
        Assert.Empty(up.Inject);
    }

    [Fact]
    public void Left_and_right_buttons_pass_during_gesture()
    {
        var e = With(Gesture());
        e.Down(Mid, 100, 100);
        Assert.True(e.Down(MouseButton.Left).IsPlainPass);
        Assert.True(e.Up(MouseButton.Left).IsPlainPass);
        Assert.True(e.Down(MouseButton.Right).IsPlainPass);
        Assert.True(e.Up(MouseButton.Right).IsPlainPass);
        Assert.True(e.GestureActive);
    }

    [Fact]
    public void Moves_pass_when_no_gesture_is_active_and_after_it_ends()
    {
        var e = With(Gesture());
        Assert.True(e.Move(1, 1).IsPlainPass);
        Run(e);
        Assert.True(e.Move(1, 1).IsPlainPass);
    }

    [Fact]
    public void Tick_cancels_a_stuck_gesture_and_swallows_the_late_up()
    {
        var e = With(Gesture());
        e.Down(Mid, 100, 100, t: 1_000);
        Assert.False(e.Tick(1_000 + RemapEngine.GestureTimeoutMs));      // not past the limit yet
        Assert.True(e.GestureActive);
        Assert.True(e.Tick(1_001 + RemapEngine.GestureTimeoutMs));
        Assert.False(e.GestureActive);
        Assert.True(e.Move(5, 5).IsPlainPass);
        var late = e.Up(Mid);
        Assert.True(late.Suppress);
        Assert.Empty(late.Actions);
        Assert.Empty(late.Inject);
        Assert.True(e.Up(Mid).IsPlainPass); // swallowed only once
        Assert.False(e.Tick(99_999_999));
    }

    [Fact]
    public void Gesture_with_a_modifier_held_does_not_start_and_falls_through_to_bindings()
    {
        var e = With(Gesture(), Bind("Ctrl+Mouse:Middle", "ctrl.mid"));
        e.KeyDown(VirtualKeys.LCtrl);
        var d = e.Down(Mid, 100, 100);
        Assert.False(e.GestureActive);
        Assert.True(d.Suppress);
        var a = Assert.Single(d.Actions);
        Assert.Equal("ctrl.mid", a.ActionId);
        Assert.True(a.FromMouse);
        Assert.True(e.Up(Mid).Suppress);
    }

    [Fact]
    public void Gesture_with_a_modifier_held_and_no_binding_passes()
    {
        var e = With(Gesture());
        e.KeyDown(VirtualKeys.LShift);
        Assert.True(e.Down(Mid, 100, 100).IsPlainPass);
        Assert.False(e.GestureActive);
        Assert.True(e.Up(Mid).IsPlainPass);
    }

    [Fact]
    public void Other_gesture_button_works_independently()
    {
        var e = With(Gesture("Mouse:X1"));
        Assert.True(e.Down(Mid).IsPlainPass);
        e.Up(Mid);
        e.Down(MouseButton.X1, 100, 100);
        Assert.True(e.GestureActive);
        e.Move(100, 160);
        Assert.Equal(new[] { "g.down" }, ActionIds(e.Up(MouseButton.X1)));
    }

    [Fact]
    public void ReleaseAll_clears_gesture_and_its_swallow_state()
    {
        var e = With(Gesture());
        e.Down(Mid, 100, 100);
        e.ReleaseAll();
        Assert.False(e.GestureActive);
        Assert.True(e.Up(Mid).IsPlainPass);
    }

    [Fact]
    public void SetEnabled_false_mid_gesture_cancels_it()
    {
        var e = With(Gesture());
        e.Down(Mid, 100, 100);
        e.SetEnabled(false);
        Assert.False(e.GestureActive);
        Assert.True(e.Move(5, 5).IsPlainPass);
    }

    [Fact]
    public void SetEnabled_false_mid_gesture_still_swallows_the_button_up()
    {
        var e = With(Gesture());
        e.Down(Mid, 100, 100);
        e.SetEnabled(false);
        var up = e.Up(Mid);
        Assert.True(up.Suppress);
        Assert.Empty(up.Actions);
    }
}
