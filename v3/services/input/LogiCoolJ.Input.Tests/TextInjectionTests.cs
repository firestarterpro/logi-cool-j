using LogiCoolJ.Input;

public class TextInjectionTests
{
    [Fact]
    public void Bullet_text_becomes_unicode_pairs()
    {
        Assert.True(ChordInjection.TryBuildText("• ", out var inputs, out _));
        Assert.Equal(4, inputs.Count);
        Assert.All(inputs, i => Assert.Equal(SyntheticKind.Unicode, i.Kind));
        Assert.Equal((ushort)0x2022, inputs[0].Vk);
        Assert.True(inputs[0].Down);
        Assert.False(inputs[1].Down);
    }

    [Fact]
    public void Newline_becomes_enter_and_empty_is_rejected()
    {
        Assert.True(ChordInjection.TryBuildText("a\r\nb", out var inputs, out _));
        Assert.Equal(6, inputs.Count);
        Assert.Equal(SyntheticKind.Key, inputs[2].Kind);
        Assert.Equal((ushort)0x0D, inputs[2].Vk);
        Assert.False(ChordInjection.TryBuildText("", out _, out _));
        Assert.False(ChordInjection.TryBuildText(new string('x', 2001), out _, out _));
    }

    [Fact]
    public void Surrogate_pairs_are_sent_as_two_code_units()
    {
        Assert.True(ChordInjection.TryBuildText("\U0001F6C3", out var inputs, out _));
        Assert.Equal(4, inputs.Count);
    }
}
