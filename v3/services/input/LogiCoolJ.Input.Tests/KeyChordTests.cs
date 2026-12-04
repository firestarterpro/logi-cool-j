namespace LogiCoolJ.Input.Tests;

public class KeyChordTests
{
    private static KeyChord Parse(string s)
    {
        Assert.True(KeyChord.TryParse(s, out var c, out var err), $"'{s}' should parse: {err}");
        return c;
    }

    [Fact]
    public void Parses_modifiers_and_key()
    {
        var c = Parse("Ctrl+Shift+F5");
        Assert.Equal(Modifiers.Ctrl | Modifiers.Shift, c.Modifiers);
        Assert.Equal((ushort)0x74, c.Vk);
        Assert.False(c.IsMouse);
    }

    [Theory]
    [InlineData("Calculator")]
    [InlineData("LaunchApp2")]
    [InlineData("VK:0xB7")]
    [InlineData("vk:b7")]
    public void Parses_calculator_aliases(string text) => Assert.Equal((ushort)0xB7, Parse(text).Vk);

    [Fact]
    public void Parses_esc_alias_case_insensitively_with_spaces_and_modifier_aliases()
    {
        Assert.Equal((ushort)0x1B, Parse("Esc").Vk);
        Assert.Equal((ushort)0x1B, Parse("escape").Vk);
        var c = Parse(" control + meta + F5 ");
        Assert.Equal(Modifiers.Ctrl | Modifiers.Win, c.Modifiers);
        Assert.Equal((ushort)0x74, c.Vk);
    }

    [Theory]
    [InlineData("Mouse:X1", MouseButton.X1)]
    [InlineData("Mouse:X2", MouseButton.X2)]
    [InlineData("Mouse:Middle", MouseButton.Middle)]
    [InlineData("mouse:middle", MouseButton.Middle)]
    public void Parses_mouse_buttons(string text, MouseButton expected)
    {
        var c = Parse(text);
        Assert.True(c.IsMouse);
        Assert.Equal(expected, c.Button);
        Assert.Equal((ushort)0, c.Vk);
    }

    [Fact]
    public void Parses_modifier_plus_mouse_button()
    {
        var c = Parse("Ctrl+Mouse:X1");
        Assert.Equal(Modifiers.Ctrl, c.Modifiers);
        Assert.Equal(MouseButton.X1, c.Button);
    }

    [Theory]
    [InlineData("Mouse:Left")]
    [InlineData("Mouse:Right")]
    [InlineData("Ctrl+Mouse:Left")]
    [InlineData("Mouse:None")]
    [InlineData("Mouse:Bogus")]
    [InlineData("LShift")]
    [InlineData("RWin")]
    [InlineData("Ctrl+LCtrl")]
    [InlineData("Ctrl+ShiftKey")]
    [InlineData("NotAKey")]
    [InlineData("Ctrl+NotAKey")]
    [InlineData("NotAMod+F5")]
    [InlineData("Ctrl")]
    [InlineData("Ctrl+Shift")]
    [InlineData("VK:0xFF")]
    [InlineData("VK:0x00")]
    [InlineData("VK:zz")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("+")]
    public void Rejects_invalid(string text)
    {
        Assert.False(KeyChord.TryParse(text, out _, out var err));
        Assert.False(string.IsNullOrEmpty(err));
    }

    [Fact]
    public void Rejects_null() => Assert.False(KeyChord.TryParse(null, out _, out _));

    [Theory]
    [InlineData("Ctrl+Alt+Shift+Win+F5")]
    [InlineData("Win+D")]
    [InlineData("Calculator")]
    [InlineData("Mouse:X2")]
    [InlineData("Alt+Mouse:Middle")]
    public void ToString_round_trips(string text)
    {
        var c = Parse(text);
        Assert.Equal(c, Parse(c.ToString()));
    }

    [Fact]
    public void Unknown_vk_name_prints_as_hex() => Assert.Equal("VK:0xE8", VirtualKeys.Name(0xE8));
}
