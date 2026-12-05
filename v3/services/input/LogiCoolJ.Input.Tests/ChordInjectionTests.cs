namespace LogiCoolJ.Input.Tests;

public class ChordInjectionTests
{
    private static List<SyntheticInput> Build(string text)
    {
        Assert.True(ChordInjection.TryBuild(text, out var inputs, out var err), err);
        return inputs;
    }

    [Fact]
    public void Single_chord_is_modifier_down_key_down_key_up_modifier_up()
    {
        Assert.Equal(new[]
        {
            SyntheticInput.Key(VirtualKeys.LCtrl, true), SyntheticInput.Key('C', true),
            SyntheticInput.Key('C', false), SyntheticInput.Key(VirtualKeys.LCtrl, false),
        }, Build("Ctrl+C"));
    }

    [Fact]
    public void Multiple_modifiers_release_in_reverse_order()
    {
        Assert.Equal(new[]
        {
            SyntheticInput.Key(VirtualKeys.LCtrl, true), SyntheticInput.Key(VirtualKeys.LShift, true), SyntheticInput.Key('C', true),
            SyntheticInput.Key('C', false), SyntheticInput.Key(VirtualKeys.LShift, false), SyntheticInput.Key(VirtualKeys.LCtrl, false),
        }, Build("Ctrl+Shift+C"));
    }

    [Fact]
    public void Plain_key_has_just_down_and_up()
        => Assert.Equal(new[] { SyntheticInput.Key(0x74, true), SyntheticInput.Key(0x74, false) }, Build("F5"));

    [Fact]
    public void Sequence_is_built_chord_after_chord()
    {
        var inputs = Build("Ctrl+C, Win+V");
        Assert.Equal(8, inputs.Count);
        Assert.Equal(SyntheticInput.Key(VirtualKeys.LWin, true), inputs[4]);
        Assert.Equal(SyntheticInput.Key('V', true), inputs[5]);
        Assert.Equal(SyntheticInput.Key(VirtualKeys.LWin, false), inputs[7]);
    }

    [Theory]
    [InlineData("Ctrl+C")]
    [InlineData("Ctrl+Alt+Shift+Win+Delete")]
    [InlineData("Ctrl+C, Win+V, Alt+F4, F5, Calculator")]
    public void Downs_and_ups_are_balanced_and_nothing_stays_held(string text)
    {
        var held = new HashSet<ushort>();
        foreach (var i in Build(text))
        {
            Assert.Equal(SyntheticKind.Key, i.Kind);
            if (i.Down) Assert.True(held.Add(i.Vk), "key pressed twice without release");
            else Assert.True(held.Remove(i.Vk), "release without press");
        }
        Assert.Empty(held);
    }

    [Fact]
    public void Eight_chords_allowed_nine_rejected()
    {
        Assert.Equal(16, Build(string.Join(",", Enumerable.Repeat("F5", 8))).Count);
        Assert.False(ChordInjection.TryBuild(string.Join(",", Enumerable.Repeat("F5", 9)), out _, out var err));
        Assert.Contains("at most", err);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("Mouse:X1")]
    [InlineData("Ctrl+C, Mouse:Middle")]
    [InlineData("Ctrl+C, Bogus")]
    [InlineData("Ctrl")]
    [InlineData("LShift")]
    public void Rejects_invalid(string? text)
    {
        Assert.False(ChordInjection.TryBuild(text, out _, out var err));
        Assert.False(string.IsNullOrEmpty(err));
    }

    [Fact]
    public void Separator_only_text_is_rejected()
        => Assert.False(ChordInjection.TryBuild(" , ,", out _, out _));
}
