using LogiCoolJ.Contracts.Input;
using LogiCoolJ.Input;

public class DeviceGestureRecognizerTests
{
    private static GestureSlot K(string keys) => new("input.keys", new Dictionary<string, string> { ["keys"] = keys });

    private static DeviceGestureRecognizer Make() => new(new[]
    {
        new DeviceGestureDefinition { Id = "back", ProductId = "B031", Control = "0053", ThresholdCounts = 150,
            Click = K("Enter"), Up = K("Ctrl+A"), Down = K("Win+V"), Left = K("Ctrl+C"), Right = K("Ctrl+V") },
    });

    private static TriggeredAction? Gesture(DeviceGestureRecognizer r, params (int dx, int dy)[] moves)
    {
        Assert.Null(r.OnHeld(0xB031, new HashSet<ushort> { 0x0053 }, 0));
        foreach (var (dx, dy) in moves) r.OnRawXY(0xB031, dx, dy);
        return r.OnHeld(0xB031, new HashSet<ushort>(), 300);
    }

    [Theory]
    [InlineData(400, 0, "Ctrl+V", "right")]
    [InlineData(-400, 30, "Ctrl+C", "left")]
    [InlineData(-100, -575, "Ctrl+A", "up")]
    [InlineData(118, 243, "Win+V", "down")]
    [InlineData(20, -30, "Enter", "click")]
    public void Directions_follow_the_dominant_axis(int dx, int dy, string keys, string dir)
    {
        var a = Gesture(Make(), (dx / 2, dy / 2), (dx - dx / 2, dy - dy / 2));
        Assert.NotNull(a);
        Assert.Equal(keys, a!.Arguments!["keys"]);
        Assert.EndsWith(":" + dir, a.Trigger);
        Assert.True(a.FromMouse);
    }

    [Fact]
    public void Glitch_reports_are_ignored()
    {
        var a = Gesture(Make(), (-11000, -8000), (300, 10));
        Assert.Equal("Ctrl+V", a!.Arguments!["keys"]);
    }

    [Fact]
    public void Other_devices_and_controls_are_ignored()
    {
        var r = Make();
        Assert.Null(r.OnHeld(0xB031, new HashSet<ushort> { 0x0056 }, 0));
        Assert.False(r.Holding);
        Assert.Null(r.OnHeld(0xB35B, new HashSet<ushort> { 0x0053 }, 0));
        Assert.False(r.Holding);
    }

    [Fact]
    public void Reset_and_timeout_drop_the_hold_without_acting()
    {
        var r = Make();
        r.OnHeld(0xB031, new HashSet<ushort> { 0x0053 }, 0);
        Assert.True(r.Tick(DeviceGestureRecognizer.HoldTimeoutMs + 1));
        Assert.Null(r.OnHeld(0xB031, new HashSet<ushort>(), 20_000));
        r.OnHeld(0xB031, new HashSet<ushort> { 0x0053 }, 0);
        r.Reset();
        Assert.Null(r.OnHeld(0xB031, new HashSet<ushort>(), 100));
    }

    [Fact]
    public void Empty_slot_does_nothing_and_bad_ids_are_issues()
    {
        var r = new DeviceGestureRecognizer(new[]
        {
            new DeviceGestureDefinition { Id = "x", ProductId = "B031", Control = "0053" },
            new DeviceGestureDefinition { Id = "bad", ProductId = "nothex", Control = "0053" },
        });
        Assert.Single(r.Issues);
        Assert.Null(Gesture(r, (500, 0)));
    }
}
