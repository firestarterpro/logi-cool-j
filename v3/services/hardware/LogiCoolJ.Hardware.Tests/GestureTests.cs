using LogiCoolJ.Contracts.Hardware;
using LogiCoolJ.Hardware.Simulator;
using LogiCoolJ.Hardware.Time;
using Xunit;

namespace LogiCoolJ.Hardware.Tests;

public class GestureTests
{
    private static ControlId Key(int i) => new(ControlKind.LcdKey, i);
    private static readonly ControlId PageLeft = new(ControlKind.PageKey, 0), PageRight = new(ControlKind.PageKey, 1);
    private static readonly ControlId Dial = new(ControlKind.Dial, 0), Roller = new(ControlKind.Roller, 0);
    private static ControlId Btn(int i) => new(ControlKind.Button, i);
    private static TimeSpan Ms(int ms) => TimeSpan.FromMilliseconds(ms);

    private sealed class Rig
    {
        public readonly SimulatedHardwareService Sim = new(options: new SimulatorOptions { ConnectOnStart = true });
        public readonly List<GestureEvent> Events = new();
        public string Pad => SimulatedHardwareService.KeypadId;
        public string Dpad => SimulatedHardwareService.DialpadId;
        public Rig() { Sim.Gesture += (_, e) => Events.Add(e); Sim.StartAsync(default).GetAwaiter().GetResult(); }
        public void Down(ControlId c) => Sim.Press(c.Kind is ControlKind.LcdKey or ControlKind.PageKey ? Pad : Dpad, c);
        public void Up(ControlId c) => Sim.Release(c.Kind is ControlKind.LcdKey or ControlKind.PageKey ? Pad : Dpad, c);
        public void Wait(int ms) => Sim.AdvanceTime(Ms(ms));
        public GestureKind[] Kinds => Events.Select(e => e.Kind).ToArray();
    }

    [Fact]
    public void Tap_is_emitted_on_release_with_press_duration()
    {
        var r = new Rig();
        r.Down(Key(3)); r.Wait(120);
        Assert.Empty(r.Events);
        r.Up(Key(3));
        var e = Assert.Single(r.Events);
        Assert.Equal(GestureKind.Tap, e.Kind);
        Assert.Equal(new[] { Key(3) }, e.Controls);
        Assert.Equal(Ms(120), e.Duration);
    }

    [Fact]
    public void Hold_threshold_edge_449_is_tap_450_is_hold()
    {
        var a = new Rig(); a.Down(Key(0)); a.Wait(449); a.Up(Key(0));
        Assert.Equal(new[] { GestureKind.Tap }, a.Kinds);

        var b = new Rig(); b.Down(Key(0)); b.Wait(450); b.Up(Key(0));
        Assert.Equal(new[] { GestureKind.HoldStart, GestureKind.HoldEnd }, b.Kinds);
        Assert.Equal(Ms(450), b.Events[1].Duration);
    }

    [Fact]
    public void Hold_repeats_start_after_initial_delay_then_every_interval_and_end_on_release()
    {
        var r = new Rig();
        r.Down(Key(1)); r.Wait(450);
        Assert.Equal(new[] { GestureKind.HoldStart }, r.Kinds);
        r.Wait(449);
        Assert.Single(r.Events);
        r.Wait(1);                      // 900 ms: first repeat (hold start + RepeatInitialDelay)
        Assert.Equal(GestureKind.Repeat, r.Events[^1].Kind);
        Assert.Equal(1, r.Events[^1].Magnitude);
        r.Wait(120);
        Assert.Equal(2, r.Events[^1].Magnitude);
        r.Up(Key(1));
        Assert.Equal(GestureKind.HoldEnd, r.Events[^1].Kind);
    }

    [Fact]
    public void Large_time_jump_catches_up_all_repeats_with_correct_timestamps_and_sequence()
    {
        var r = new Rig();
        r.Down(Key(1)); r.Wait(2000);
        var repeats = r.Events.Where(e => e.Kind == GestureKind.Repeat).ToList();
        Assert.Equal(10, repeats.Count);                       // 900, 1020, ... 1980 ms
        Assert.Equal(Enumerable.Range(1, 10), repeats.Select(e => e.Magnitude));
        Assert.True(r.Events.Zip(r.Events.Skip(1)).All(p => p.First.TimestampTicks <= p.Second.TimestampTicks));
        Assert.Equal(Enumerable.Range(1, r.Events.Count).Select(i => (long)i), r.Events.Select(e => e.Sequence));
    }

    [Fact]
    public void Two_keys_inside_chord_window_form_a_chord_and_never_tap()
    {
        var r = new Rig();
        r.Down(Key(0)); r.Wait(30); r.Down(Key(8));
        var chord = Assert.Single(r.Events);
        Assert.Equal(GestureKind.Chord, chord.Kind);
        Assert.Equal(new[] { Key(0), Key(8) }, chord.Controls);
        r.Wait(50); r.Up(Key(0)); r.Up(Key(8));
        Assert.Single(r.Events);
    }

    [Fact]
    public void Chord_window_edge_60ms_is_a_chord_61ms_is_not()
    {
        var a = new Rig(); a.Down(Key(0)); a.Wait(60); a.Down(Key(8));
        Assert.Equal(new[] { GestureKind.Chord }, a.Kinds);

        var b = new Rig(); b.Down(Key(0)); b.Wait(61); b.Down(Key(8)); b.Up(Key(0)); b.Up(Key(8));
        Assert.Equal(new[] { GestureKind.Tap, GestureKind.Tap }, b.Kinds);
    }

    [Fact]
    public void Third_key_inside_the_window_grows_the_chord()
    {
        var r = new Rig();
        r.Down(Key(0)); r.Wait(20); r.Down(Key(8)); r.Wait(20); r.Down(Key(4));
        Assert.Equal(2, r.Events.Count);
        Assert.Equal(3, r.Events[1].Controls.Count);
    }

    [Fact]
    public void Page_key_chord_needs_no_window_and_is_cross_collection()
    {
        var r = new Rig();
        r.Down(PageLeft); r.Wait(200); r.Down(Key(4));
        var chord = Assert.Single(r.Events);
        Assert.Equal(GestureKind.Chord, chord.Kind);
        Assert.Equal(new[] { PageLeft, Key(4) }, chord.Controls);
        r.Wait(100); r.Up(Key(4)); r.Down(Key(5)); r.Wait(10); r.Up(Key(5)); r.Up(PageLeft);
        Assert.Equal(new[] { GestureKind.Chord, GestureKind.Chord }, r.Kinds);      // second key while page held = another chord
        Assert.Equal(new[] { PageLeft, Key(5) }, r.Events[1].Controls);
    }

    [Fact]
    public void Both_page_keys_together_form_the_page_chord()
    {
        var r = new Rig();
        r.Down(PageLeft); r.Wait(20); r.Down(PageRight);
        var chord = Assert.Single(r.Events);
        Assert.Equal(new[] { PageLeft, PageRight }, chord.Controls);
    }

    [Fact]
    public void Page_key_alone_taps_and_holds()
    {
        var r = new Rig(); r.Down(PageRight); r.Wait(10); r.Up(PageRight);
        Assert.Equal(new[] { GestureKind.Tap }, r.Kinds);
        var h = new Rig(); h.Down(PageRight); h.Wait(500); h.Up(PageRight);
        Assert.Equal(new[] { GestureKind.HoldStart, GestureKind.HoldEnd }, h.Kinds);
    }

    [Theory]
    [InlineData(0, 1, 2, SwipeDirection.Right)]
    [InlineData(8, 7, 6, SwipeDirection.Left)]
    [InlineData(0, 3, 6, SwipeDirection.Down)]
    [InlineData(7, 4, 1, SwipeDirection.Up)]
    public void Three_neighbouring_presses_in_a_line_are_a_swipe_and_swallow_taps(int a, int b, int c, SwipeDirection dir)
    {
        var r = new Rig();
        r.Down(Key(a)); r.Wait(100); r.Down(Key(b)); r.Wait(100); r.Down(Key(c));
        var swipe = Assert.Single(r.Events);
        Assert.Equal(GestureKind.Swipe, swipe.Kind);
        Assert.Equal(dir, swipe.Direction);
        Assert.Equal(new[] { Key(a), Key(b), Key(c) }, swipe.Controls);
        r.Up(Key(a)); r.Up(Key(b)); r.Up(Key(c)); r.Wait(1000);
        Assert.Single(r.Events);          // no taps, no holds from the swipe keys
    }

    [Fact]
    public void Swipe_hop_longer_than_the_swipe_window_is_not_a_swipe()
    {
        var r = new Rig();
        r.Down(Key(0)); r.Wait(100); r.Down(Key(1)); r.Wait(351); r.Down(Key(2));
        Assert.DoesNotContain(r.Events, e => e.Kind == GestureKind.Swipe);
    }

    [Fact]
    public void Corner_and_diagonal_sequences_are_not_swipes_and_deferred_taps_are_released()
    {
        var r = new Rig();
        r.Down(Key(0)); r.Wait(100); r.Down(Key(1)); r.Wait(100); r.Down(Key(4));   // right then down
        r.Up(Key(0)); r.Up(Key(1)); r.Up(Key(4));
        r.Wait(400);
        Assert.DoesNotContain(r.Events, e => e.Kind == GestureKind.Swipe);
        Assert.Equal(3, r.Events.Count(e => e.Kind == GestureKind.Tap));

        var d = new Rig();
        d.Down(Key(0)); d.Wait(100); d.Down(Key(4)); d.Wait(100); d.Down(Key(8));   // diagonal
        Assert.DoesNotContain(d.Events, e => e.Kind == GestureKind.Swipe);
    }

    [Fact]
    public void Sliding_swipe_with_lifted_first_key_still_swipes_but_first_tap_was_already_emitted()
    {
        // Documented limitation: a tap emitted before a neighbour press cannot be retracted.
        var r = new Rig();
        r.Down(Key(0)); r.Wait(50); r.Up(Key(0)); r.Wait(50);
        r.Down(Key(1)); r.Wait(100); r.Down(Key(2));
        Assert.Equal(new[] { GestureKind.Tap, GestureKind.Swipe }, r.Kinds);
        r.Up(Key(1)); r.Up(Key(2)); r.Wait(1000);
        Assert.Equal(2, r.Events.Count);
    }

    [Fact]
    public void Two_quick_neighbour_taps_are_deferred_until_the_swipe_window_expires()
    {
        var r = new Rig();
        r.Down(Key(0)); r.Wait(100); r.Down(Key(1)); r.Wait(20); r.Up(Key(0)); r.Up(Key(1));
        Assert.Empty(r.Events);
        r.Wait(400);
        Assert.Equal(new[] { GestureKind.Tap, GestureKind.Tap }, r.Kinds);
    }

    [Fact]
    public void Rotate_deltas_inside_the_window_coalesce_and_keep_their_sign()
    {
        var r = new Rig();
        r.Sim.Rotate(r.Dpad, Dial, +1); r.Wait(5); r.Sim.Rotate(r.Dpad, Dial, +2); r.Wait(5); r.Sim.Rotate(r.Dpad, Dial, +1);
        Assert.Empty(r.Events);
        r.Wait(10);
        var e = Assert.Single(r.Events);
        Assert.Equal(GestureKind.Rotate, e.Kind);
        Assert.Equal(4, e.Magnitude);
        r.Sim.Rotate(r.Dpad, Dial, -3); r.Wait(16);
        Assert.Equal(-3, r.Events[^1].Magnitude);
    }

    [Fact]
    public void Rotate_that_nets_to_zero_emits_nothing_and_dial_and_roller_are_independent()
    {
        var r = new Rig();
        r.Sim.Rotate(r.Dpad, Dial, +2); r.Sim.Rotate(r.Dpad, Dial, -2);
        r.Sim.Rotate(r.Dpad, Roller, -1);
        r.Wait(20);
        var e = Assert.Single(r.Events);
        Assert.Equal(new[] { Roller }, e.Controls);
        Assert.Equal(-1, e.Magnitude);
    }

    [Fact]
    public void Button_chord_on_the_dialpad_uses_the_chord_window()
    {
        var r = new Rig();
        r.Down(Btn(0)); r.Wait(10); r.Down(Btn(3));
        Assert.Equal(new[] { GestureKind.Chord }, r.Kinds);
        Assert.Equal(new[] { Btn(0), Btn(3) }, r.Events[0].Controls);
    }

    [Fact]
    public void Disconnect_ends_started_holds_and_clears_state_so_reconnect_starts_fresh()
    {
        var r = new Rig();
        r.Down(Key(2)); r.Wait(500);
        r.Down(Key(5)); r.Wait(10);
        r.Events.Clear();
        r.Sim.Disconnect(DeviceKind.Keypad);
        Assert.Equal(new[] { GestureKind.HoldEnd }, r.Kinds);
        Assert.Equal(new[] { Key(2) }, r.Events[0].Controls);

        r.Events.Clear();
        r.Sim.Connect(DeviceKind.Keypad);
        r.Wait(2000);
        Assert.Empty(r.Events);                                      // key 5 held before the unplug is forgotten
        r.Down(Key(5)); r.Wait(10); r.Up(Key(5));
        Assert.Equal(new[] { GestureKind.Tap }, r.Kinds);
    }

    [Fact]
    public void Custom_options_change_thresholds()
    {
        var opts = GestureOptions.Default with { HoldThreshold = Ms(100), ChordWindow = Ms(5) };
        var sim = new SimulatedHardwareService(gestureOptions: opts);
        var events = new List<GestureEvent>();
        sim.Gesture += (_, e) => events.Add(e);
        sim.StartAsync(default).GetAwaiter().GetResult();
        sim.Press(SimulatedHardwareService.KeypadId, Key(0)); sim.AdvanceTime(Ms(100));
        Assert.Equal(GestureKind.HoldStart, Assert.Single(events).Kind);
    }
}
