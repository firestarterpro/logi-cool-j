using LogiCoolJ.Contracts.Input;
using static LogiCoolJ.Input.Tests.H;

namespace LogiCoolJ.Input.Tests;

public class RemapEngineBasicTests
{
    private const ushort LCtrl = VirtualKeys.LCtrl, RCtrl = VirtualKeys.RCtrl, LShift = VirtualKeys.LShift, LWin = VirtualKeys.LWin, LAlt = VirtualKeys.LAlt;

    [Fact]
    public void Unmapped_keys_and_buttons_pass()
    {
        var e = Engine(bindings: new[] { Bind("F5", "a") });
        Assert.True(e.KeyDown(X).IsPlainPass);
        Assert.True(e.KeyUp(X).IsPlainPass);
        Assert.True(e.Down(MouseButton.Left).IsPlainPass);
        Assert.True(e.Up(MouseButton.Left).IsPlainPass);
        Assert.True(e.Down(MouseButton.X1).IsPlainPass);
        Assert.True(e.Up(MouseButton.X1).IsPlainPass);
        Assert.True(e.Move(5, 5).IsPlainPass);
    }

    [Fact]
    public void Disabled_engine_passes_everything()
    {
        var e = Engine(enabled: false, bindings: new[] { Bind("F5", "a"), Bind("Mouse:X1", "m") });
        Assert.False(e.Enabled);
        Assert.True(e.KeyDown(F5).IsPlainPass);
        Assert.True(e.KeyUp(F5).IsPlainPass);
        Assert.True(e.Down(MouseButton.X1).IsPlainPass);
        Assert.True(e.Up(MouseButton.X1).IsPlainPass);
    }

    [Fact]
    public void Kill_chord_toggles_both_ways_and_is_fully_suppressed()
    {
        var e = Engine(bindings: new[] { Bind("F5", "a") });
        e.KeyDown(LCtrl); e.KeyDown(LShift);

        var d = e.KeyDown(F12);
        Assert.True(d.Suppress);
        Assert.False(d.EnabledChanged);
        Assert.False(e.Enabled);
        var repeat = e.KeyDown(F12);
        Assert.True(repeat.Suppress);
        Assert.Null(repeat.EnabledChanged);
        var up = e.KeyUp(F12);
        Assert.True(up.Suppress);
        Assert.Null(up.EnabledChanged);
        Assert.False(e.Enabled);

        // Disabled: bindings pass, kill chord still works.
        Assert.True(e.KeyDown(F5).IsPlainPass);
        e.KeyUp(F5);
        var on = e.KeyDown(F12);
        Assert.True(on.Suppress);
        Assert.True(on.EnabledChanged);
        Assert.True(e.Enabled);
        Assert.True(e.KeyDown(F12).Suppress);
        Assert.True(e.KeyUp(F12).Suppress);
    }

    [Fact]
    public void Kill_chord_works_when_profile_starts_disabled()
    {
        var e = Engine(enabled: false);
        e.KeyDown(LCtrl); e.KeyDown(LShift);
        var d = e.KeyDown(F12);
        Assert.True(d.Suppress);
        Assert.True(d.EnabledChanged);
        Assert.True(e.Enabled);
    }

    [Fact]
    public void Kill_chord_requires_exact_modifiers()
    {
        var e = Engine();
        e.KeyDown(LCtrl);
        Assert.True(e.KeyDown(F12).IsPlainPass);
        Assert.True(e.Enabled);
    }

    [Fact]
    public void Invalid_or_mouse_kill_chord_is_an_issue_and_never_toggles()
    {
        var e = Engine(kill: "Mouse:X1");
        Assert.Contains(e.Issues, s => s.Contains("killChord"));
        Assert.True(e.Down(MouseButton.X1).IsPlainPass);
        Assert.True(e.Enabled);
    }

    [Fact]
    public void Binding_fires_once_on_down_repeats_and_up_are_suppressed_silently()
    {
        var e = Engine(bindings: new[] { Bind("F5", "reload") });
        var down = e.KeyDown(F5);
        Assert.True(down.Suppress);
        Assert.Equal(new[] { "reload" }, ActionIds(down));
        for (var i = 0; i < 3; i++)
        {
            var rep = e.KeyDown(F5);
            Assert.True(rep.Suppress);
            Assert.Empty(rep.Actions);
            Assert.Empty(rep.Inject);
        }
        var up = e.KeyUp(F5);
        Assert.True(up.Suppress);
        Assert.Empty(up.Actions);
        Assert.Empty(up.Inject);
        // Next press fires again.
        Assert.Equal(new[] { "reload" }, ActionIds(e.KeyDown(F5)));
        // And a stray second up passes.
        e.KeyUp(F5);
        Assert.True(e.KeyUp(F5).IsPlainPass);
    }

    [Fact]
    public void Modifiers_must_match_exactly()
    {
        var e = Engine(bindings: new[] { Bind("Ctrl+F5", "hard") });
        Assert.True(e.KeyDown(F5).IsPlainPass);       // plain F5
        e.KeyUp(F5);
        e.KeyDown(LCtrl); e.KeyDown(LShift);
        Assert.True(e.KeyDown(F5).IsPlainPass);       // Ctrl+Shift+F5
        e.KeyUp(F5);
        e.KeyUp(LShift);
        Assert.Equal(new[] { "hard" }, ActionIds(e.KeyDown(F5))); // Ctrl+F5
    }

    [Theory]
    [InlineData(LCtrl)]
    [InlineData(RCtrl)]
    [InlineData(VirtualKeys.Ctrl)]
    public void Left_and_right_modifier_keys_both_count(ushort ctrlKey)
    {
        var e = Engine(bindings: new[] { Bind("Ctrl+F5", "hard") });
        e.KeyDown(ctrlKey);
        Assert.Equal(new[] { "hard" }, ActionIds(e.KeyDown(F5)));
        e.KeyUp(F5);
        e.KeyUp(ctrlKey);
        Assert.True(e.KeyDown(F5).IsPlainPass);
    }

    [Fact]
    public void Modifier_keys_themselves_always_pass()
    {
        var e = Engine(bindings: new[] { Bind("Ctrl+F5", "hard") });
        Assert.True(e.KeyDown(LCtrl).IsPlainPass);
        Assert.True(e.KeyUp(LCtrl).IsPlainPass);
    }

    [Fact]
    public void Win_chord_masks_the_win_release_after_a_consumed_chord()
    {
        var e = Engine(bindings: new[] { Bind("Win+D", "desktop") });
        Assert.True(e.KeyDown(LWin).IsPlainPass);
        Assert.Equal(new[] { "desktop" }, ActionIds(e.KeyDown(D)));
        Assert.True(e.KeyUp(D).Suppress);
        var winUp = e.KeyUp(LWin);
        Assert.False(winUp.Suppress);
        Assert.Equal(new[] { SyntheticInput.Key(VirtualKeys.Mask, true), SyntheticInput.Key(VirtualKeys.Mask, false) }, winUp.Inject);
        Assert.Equal((ushort)0xE8, VirtualKeys.Mask);

        // Mask is spent: a later bare Win tap is untouched.
        e.KeyDown(LWin);
        Assert.True(e.KeyUp(LWin).IsPlainPass);
    }

    [Fact]
    public void Alt_chord_also_masks()
    {
        var e = Engine(bindings: new[] { Bind("Alt+F5", "a") });
        e.KeyDown(LAlt); e.KeyDown(F5); e.KeyUp(F5);
        Assert.Equal(2, e.KeyUp(LAlt).Inject.Count);
    }

    [Fact]
    public void No_mask_without_a_consumed_chord_or_with_ctrl_only()
    {
        var e = Engine(bindings: new[] { Bind("Win+D", "desktop"), Bind("Ctrl+F5", "c") });
        e.KeyDown(LWin);
        Assert.True(e.KeyDown(KeyH).IsPlainPass);  // Win+H not bound
        e.KeyUp(KeyH);
        Assert.True(e.KeyUp(LWin).IsPlainPass);

        e.KeyDown(LCtrl); e.KeyDown(F5); e.KeyUp(F5);
        Assert.True(e.KeyUp(LCtrl).IsPlainPass);
    }

    [Fact]
    public void Own_injections_always_pass_and_change_no_state()
    {
        var e = Engine(bindings: new[] { Bind("Ctrl+F5", "hard"), Bind("F5", "plain"), Bind("Mouse:X1", "m") });
        var ownCtrl = new InputEvent(InputEventKind.KeyDown, LCtrl, OwnInjection: true);
        Assert.Same(EngineDecision.Pass, e.Process(ownCtrl));
        // Ctrl was not tracked, so plain F5 matches, not Ctrl+F5.
        Assert.Equal(new[] { "plain" }, ActionIds(e.KeyDown(F5)));
        e.KeyUp(F5);

        Assert.Same(EngineDecision.Pass, e.Process(new InputEvent(InputEventKind.KeyDown, F5, OwnInjection: true)));
        Assert.Same(EngineDecision.Pass, e.Process(new InputEvent(InputEventKind.KeyUp, F5, OwnInjection: true)));
        Assert.Same(EngineDecision.Pass, e.Process(new InputEvent(InputEventKind.MouseDown, 0, MouseButton.X1, OwnInjection: true)));
        Assert.Same(EngineDecision.Pass, e.Process(new InputEvent(InputEventKind.MouseUp, 0, MouseButton.X1, OwnInjection: true)));
    }

    [Fact]
    public void Own_injected_kill_chord_key_does_not_toggle()
    {
        var e = Engine();
        e.KeyDown(LCtrl); e.KeyDown(LShift);
        Assert.Same(EngineDecision.Pass, e.Process(new InputEvent(InputEventKind.KeyDown, F12, OwnInjection: true)));
        Assert.True(e.Enabled);
    }

    [Fact]
    public void Foreign_injected_passes_unless_remap_foreign()
    {
        var bindings = new[] { Bind("F5", "a"), Bind("Mouse:X1", "m") };
        var strict = Engine(bindings: bindings);
        Assert.True(strict.Process(new InputEvent(InputEventKind.KeyDown, F5, Injected: true)).IsPlainPass);
        Assert.True(strict.Process(new InputEvent(InputEventKind.MouseDown, 0, MouseButton.X1, Injected: true)).IsPlainPass);

        var loose = Engine(foreign: true, bindings: bindings);
        Assert.Equal(new[] { "a" }, ActionIds(loose.Process(new InputEvent(InputEventKind.KeyDown, F5, Injected: true))));
        var m = loose.Process(new InputEvent(InputEventKind.MouseDown, 0, MouseButton.X1, Injected: true));
        Assert.Equal(new[] { "m" }, ActionIds(m));
    }

    [Fact]
    public void Foreign_injected_kill_chord_is_ignored_unless_remap_foreign()
    {
        var e = Engine();
        e.KeyDown(LCtrl); e.KeyDown(LShift);
        Assert.True(e.Process(new InputEvent(InputEventKind.KeyDown, F12, Injected: true)).IsPlainPass);
        Assert.True(e.Enabled);
    }

    [Fact]
    public void Foreign_injected_modifier_is_still_tracked()
    {
        var e = Engine(bindings: new[] { Bind("Ctrl+F5", "hard") });
        e.Process(new InputEvent(InputEventKind.KeyDown, LCtrl, Injected: true));
        Assert.Equal(new[] { "hard" }, ActionIds(e.KeyDown(F5)));
    }

    [Fact]
    public void Mouse_binding_with_modifier_fires_and_is_from_mouse()
    {
        var e = Engine(bindings: new[] { Bind("Ctrl+Mouse:X1", "m") });
        Assert.True(e.Down(MouseButton.X1).IsPlainPass);
        e.Up(MouseButton.X1);
        e.KeyDown(LCtrl);
        var d = e.Down(MouseButton.X1);
        Assert.True(d.Suppress);
        Assert.Equal(new[] { "m" }, ActionIds(d));
        Assert.True(e.Up(MouseButton.X1).Suppress);
    }

    // ---- profile conflicts -------------------------------------------------

    [Fact]
    public void Duplicate_layer_and_chord_first_wins_with_an_issue()
    {
        var e = Engine(bindings: new[] { Bind("F5", "first", id: "one"), Bind("F5", "second", id: "two") });
        Assert.Equal(1, e.BindingCount);
        Assert.Single(e.Issues, s => s.Contains("conflicts") && s.Contains("two"));
        Assert.Equal(new[] { "first" }, ActionIds(e.KeyDown(F5)));
    }

    [Fact]
    public void Same_chord_in_different_layers_is_not_a_conflict()
    {
        var e = Engine(layers: new[] { new InputLayerDefinition("nav", "CapsLock") },
            bindings: new[] { Bind("H", "base"), Bind("H", "nav", layer: "nav") });
        Assert.Empty(e.Issues);
        Assert.Equal(2, e.BindingCount);
    }

    [Fact]
    public void Binding_on_kill_chord_is_an_issue_and_ignored()
    {
        var e = Engine(bindings: new[] { Bind(Kill, "x") });
        Assert.Contains(e.Issues, s => s.Contains("kill chord"));
        Assert.Equal(0, e.BindingCount);
    }

    [Fact]
    public void Unknown_layer_is_an_issue_and_ignored()
    {
        var e = Engine(bindings: new[] { Bind("F5", "x", layer: "ghost") });
        Assert.Contains(e.Issues, s => s.Contains("unknown layer"));
        Assert.Equal(0, e.BindingCount);
    }

    [Fact]
    public void Layer_hold_that_is_a_modifier_chord_is_an_issue()
    {
        var e = Engine(layers: new[] { new InputLayerDefinition("bad", "Ctrl+F9") });
        Assert.Contains(e.Issues, s => s.Contains("single key or button"));
        Assert.True(e.KeyDown(LCtrl).IsPlainPass);
        Assert.True(e.KeyDown(0x78).IsPlainPass); // F9 is not a hold
    }

    [Fact]
    public void Other_profile_problems_are_reported()
    {
        var e = Engine(
            layers: new[] { new InputLayerDefinition("nav", "CapsLock"), new InputLayerDefinition("nav", "Insert"), new InputLayerDefinition("two", "CapsLock") },
            bindings: new[] { Bind("F5", ""), Bind("Bogus", "x"), Bind("CapsLock", "x") },
            gestures: new[] { Gesture("Mouse:Left") });
        Assert.Equal(6, e.Issues.Count);
        Assert.Equal(0, e.BindingCount);
        Assert.Equal(0, e.GestureCount);
    }

    [Fact]
    public void Binding_on_a_bare_gesture_button_and_gesture_on_a_layer_hold_are_issues()
    {
        var e = Engine(layers: new[] { new InputLayerDefinition("l", "Mouse:X2") },
            bindings: new[] { Bind("Mouse:Middle", "x") },
            gestures: new[] { Gesture("Mouse:Middle"), Gesture("Mouse:X2") });
        Assert.Equal(2, e.Issues.Count);
        Assert.Equal(1, e.GestureCount);
    }

    // ---- state resets ------------------------------------------------------

    [Fact]
    public void ReleaseAll_clears_modifiers_and_consumed_keys()
    {
        var e = Engine(bindings: new[] { Bind("Ctrl+F5", "hard") });
        e.KeyDown(LCtrl);
        e.KeyDown(F5);
        e.ReleaseAll();
        Assert.True(e.KeyUp(F5).IsPlainPass);     // consumed state gone
        Assert.True(e.KeyDown(F5).IsPlainPass);   // modifier tracking gone
    }

    [Fact]
    public void SyncModifiers_replaces_modifier_tracking()
    {
        var e = Engine(bindings: new[] { Bind("Ctrl+F5", "hard") });
        e.SyncModifiers(new ushort[] { RCtrl, F5 /* not a modifier, ignored */ });
        Assert.Equal(new[] { "hard" }, ActionIds(e.KeyDown(F5)));
    }

    [Fact]
    public void SetEnabled_reports_changes_only()
    {
        var e = Engine();
        Assert.Null(e.SetEnabled(true).EnabledChanged);
        Assert.False(e.SetEnabled(false).EnabledChanged);
        Assert.False(e.Enabled);
        Assert.True(e.SetEnabled(true).EnabledChanged);
        Assert.True(e.Enabled);
    }

    [Fact]
    public void SetEnabled_false_still_swallows_the_up_of_a_consumed_key()
    {
        var e = Engine(bindings: new[] { Bind("F5", "a") });
        e.KeyDown(F5);
        e.SetEnabled(false);
        Assert.True(e.KeyDown(F5).Suppress); // repeat
        var up = e.KeyUp(F5);
        Assert.True(up.Suppress);
        Assert.Empty(up.Actions);
    }

    // ---- TriggeredAction ---------------------------------------------------

    [Fact]
    public void TriggeredAction_carries_action_arguments_trigger_and_source()
    {
        var args = new Dictionary<string, string> { ["keys"] = "Ctrl+C" };
        var e = Engine(bindings: new[] { Bind("Ctrl+F5", "input.keys", args: args), Bind("Mouse:X1", "mouse.act") });
        e.KeyDown(LCtrl);
        var k = Assert.Single(e.KeyDown(F5).Actions);
        Assert.Equal("input.keys", k.ActionId);
        Assert.Same(args, k.Arguments);
        Assert.Equal("Ctrl+F5", k.Trigger);
        Assert.False(k.FromMouse);

        e.KeyUp(F5); e.KeyUp(LCtrl);
        var m = Assert.Single(e.Down(MouseButton.X1).Actions);
        Assert.Equal("mouse.act", m.ActionId);
        Assert.Null(m.Arguments);
        Assert.Equal("Mouse:X1", m.Trigger);
        Assert.True(m.FromMouse);
    }
}
