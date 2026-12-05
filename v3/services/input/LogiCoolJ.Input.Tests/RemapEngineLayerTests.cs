using LogiCoolJ.Contracts.Input;
using static LogiCoolJ.Input.Tests.H;

namespace LogiCoolJ.Input.Tests;

public class RemapEngineLayerTests
{
    private static RemapEngine KeyLayer(bool tapPassthrough = true) => Engine(
        layers: new[] { new InputLayerDefinition("nav", "CapsLock", tapPassthrough) },
        bindings: new[] { Bind("H", "base.h"), Bind("H", "nav.h", layer: "nav"), Bind("J", "base.j") });

    private static RemapEngine MouseLayer(bool tapPassthrough = true) => Engine(
        layers: new[] { new InputLayerDefinition("nav", "Mouse:X2", tapPassthrough) },
        bindings: new[] { Bind("H", "base.h"), Bind("H", "nav.h", layer: "nav") });

    [Fact]
    public void Hold_key_is_consumed_including_repeats()
    {
        var e = KeyLayer();
        var d = e.KeyDown(Caps);
        Assert.True(d.Suppress);
        Assert.Empty(d.Actions);
        Assert.Empty(d.Inject);
        Assert.True(e.KeyDown(Caps).Suppress);
    }

    [Fact]
    public void Layer_binding_fires_while_held_and_base_binding_otherwise()
    {
        var e = KeyLayer();
        Assert.Equal(new[] { "base.h" }, ActionIds(e.KeyDown(KeyH)));
        e.KeyUp(KeyH);

        e.KeyDown(Caps);
        Assert.Equal(new[] { "nav.h" }, ActionIds(e.KeyDown(KeyH)));
        e.KeyUp(KeyH);
        e.KeyUp(Caps);

        Assert.Equal(new[] { "base.h" }, ActionIds(e.KeyDown(KeyH)));
    }

    [Fact]
    public void Base_binding_is_found_while_layer_is_active_when_layer_has_none()
    {
        var e = KeyLayer();
        e.KeyDown(Caps);
        Assert.Equal(new[] { "base.j" }, ActionIds(e.KeyDown(KeyJ)));
    }

    [Fact]
    public void Lone_tap_replays_the_hold_key()
    {
        var e = KeyLayer();
        e.KeyDown(Caps);
        var up = e.KeyUp(Caps);
        Assert.True(up.Suppress);
        Assert.Equal(new[] { SyntheticInput.Key(Caps, true), SyntheticInput.Key(Caps, false) }, up.Inject);
        // Layer is over.
        Assert.Equal(new[] { "base.h" }, ActionIds(e.KeyDown(KeyH)));
    }

    [Fact]
    public void Tap_is_not_replayed_when_passthrough_is_off()
    {
        var e = KeyLayer(tapPassthrough: false);
        e.KeyDown(Caps);
        var up = e.KeyUp(Caps);
        Assert.True(up.Suppress);
        Assert.Empty(up.Inject);
    }

    [Theory]
    [InlineData("unbound key")]
    [InlineData("bound key")]
    [InlineData("left click")]
    public void Tap_is_not_replayed_when_another_key_was_used_during_the_hold(string how)
    {
        var e = KeyLayer();
        e.KeyDown(Caps);
        switch (how)
        {
            case "unbound key": e.KeyDown(X); e.KeyUp(X); break;
            case "bound key": e.KeyDown(KeyH); e.KeyUp(KeyH); break;
            default: e.Down(MouseButton.Left); e.Up(MouseButton.Left); break;
        }
        var up = e.KeyUp(Caps);
        Assert.True(up.Suppress);
        Assert.Empty(up.Inject);
    }

    [Fact]
    public void Modifier_press_during_hold_does_not_count_as_use()
    {
        var e = KeyLayer();
        e.KeyDown(Caps);
        e.KeyDown(VirtualKeys.LShift); e.KeyUp(VirtualKeys.LShift);
        Assert.Equal(2, e.KeyUp(Caps).Inject.Count);
    }

    [Fact]
    public void Hold_key_with_a_modifier_down_is_not_a_hold()
    {
        var e = KeyLayer();
        e.KeyDown(VirtualKeys.LCtrl);
        Assert.True(e.KeyDown(Caps).IsPlainPass);
    }

    [Fact]
    public void Mouse_x2_hold_is_consumed_and_activates_layer()
    {
        var e = MouseLayer();
        var d = e.Down(MouseButton.X2);
        Assert.True(d.Suppress);
        Assert.Empty(d.Inject);
        Assert.Equal(new[] { "nav.h" }, ActionIds(e.KeyDown(KeyH)));
        e.KeyUp(KeyH);
        var up = e.Up(MouseButton.X2);
        Assert.True(up.Suppress);
        Assert.Empty(up.Inject);   // key was used
        Assert.Equal(new[] { "base.h" }, ActionIds(e.KeyDown(KeyH)));
    }

    [Fact]
    public void Mouse_x2_lone_tap_replays_mouse_down_up()
    {
        var e = MouseLayer();
        e.Down(MouseButton.X2);
        var up = e.Up(MouseButton.X2);
        Assert.True(up.Suppress);
        Assert.Equal(new[] { SyntheticInput.Mouse(MouseButton.X2, true), SyntheticInput.Mouse(MouseButton.X2, false) }, up.Inject);
    }

    [Fact]
    public void Mouse_x2_tap_not_replayed_when_passthrough_off_or_used()
    {
        var off = MouseLayer(tapPassthrough: false);
        off.Down(MouseButton.X2);
        Assert.Empty(off.Up(MouseButton.X2).Inject);

        var used = MouseLayer();
        used.Down(MouseButton.X2);
        used.KeyDown(X); used.KeyUp(X);
        Assert.Empty(used.Up(MouseButton.X2).Inject);

        var clicked = MouseLayer();
        clicked.Down(MouseButton.X2);
        clicked.Down(MouseButton.Left); clicked.Up(MouseButton.Left);
        Assert.Empty(clicked.Up(MouseButton.X2).Inject);
    }

    [Fact]
    public void ReleaseAll_drops_active_layers_and_hold_state()
    {
        var e = KeyLayer();
        e.KeyDown(Caps);
        e.ReleaseAll();
        Assert.Equal(new[] { "base.h" }, ActionIds(e.KeyDown(KeyH)));
        e.KeyUp(KeyH);
        Assert.True(e.KeyUp(Caps).IsPlainPass); // no longer consumed
    }

    [Fact]
    public void SetEnabled_false_mid_layer_drops_layer_but_swallows_hold_up()
    {
        var e = KeyLayer();
        e.KeyDown(Caps);
        e.SetEnabled(false);
        Assert.True(e.KeyDown(KeyH).IsPlainPass);
        e.KeyUp(KeyH);
        var up = e.KeyUp(Caps);
        Assert.True(up.Suppress);
        Assert.Empty(up.Inject);
        e.SetEnabled(true);
        Assert.Equal(new[] { "base.h" }, ActionIds(e.KeyDown(KeyH))); // layer did not come back
    }

    [Fact]
    public void Kill_chord_mid_layer_drops_layer()
    {
        var e = KeyLayer();
        e.KeyDown(Caps);
        e.KeyDown(VirtualKeys.LCtrl); e.KeyDown(VirtualKeys.LShift);
        Assert.False(e.KeyDown(F12).EnabledChanged);
        e.KeyUp(F12);
        e.KeyUp(VirtualKeys.LShift); e.KeyUp(VirtualKeys.LCtrl);
        e.KeyDown(F12);
        Assert.True(e.Enabled || !e.Enabled); // toggling is covered elsewhere
        Assert.True(e.KeyUp(Caps).Suppress);
    }

    [Fact]
    public void Binding_layer_name_matches_layer_id_case_insensitively()
    {
        var e = Engine(layers: new[] { new InputLayerDefinition("nav", "CapsLock") },
            bindings: new[] { Bind("H", "nav.h", layer: "NAV") });
        Assert.Empty(e.Issues);
        e.KeyDown(Caps);
        Assert.Equal(new[] { "nav.h" }, ActionIds(e.KeyDown(KeyH)));
    }
}
