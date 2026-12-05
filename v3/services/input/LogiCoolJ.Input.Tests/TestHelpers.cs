using LogiCoolJ.Contracts.Input;

namespace LogiCoolJ.Input.Tests;

internal static class H
{
    public const ushort F5 = 0x74, F12 = 0x7B, C = 'C', D = 'D', KeyH = 'H', KeyJ = 'J', X = 'X', Caps = 0x14;
    public const string Kill = "Ctrl+Shift+F12";

    public static InputProfile Profile(
        bool enabled = true, string kill = Kill, bool foreign = false,
        InputLayerDefinition[]? layers = null, InputBinding[]? bindings = null, GestureButtonDefinition[]? gestures = null) => new()
    {
        Enabled = enabled, KillChord = kill, RemapForeignInjected = foreign,
        Layers = layers ?? Array.Empty<InputLayerDefinition>(),
        Bindings = bindings ?? Array.Empty<InputBinding>(),
        Gestures = gestures ?? Array.Empty<GestureButtonDefinition>(),
    };

    public static RemapEngine Engine(
        bool enabled = true, string kill = Kill, bool foreign = false,
        InputLayerDefinition[]? layers = null, InputBinding[]? bindings = null, GestureButtonDefinition[]? gestures = null)
        => new(Profile(enabled, kill, foreign, layers, bindings, gestures));

    public static InputBinding Bind(string trigger, string action, string? layer = null, Dictionary<string, string>? args = null, string? id = null)
        => new() { Trigger = trigger, ActionId = action, Layer = layer, Arguments = args, Id = id };

    public static GestureButtonDefinition Gesture(string button = "Mouse:Middle", int threshold = 40, bool click = true, bool up = true, bool down = true, bool left = true, bool right = true)
        => new()
        {
            Id = "g", Button = button, ThresholdPx = threshold,
            Click = click ? new GestureSlot("g.click") : null,
            Up = up ? new GestureSlot("g.up") : null,
            Down = down ? new GestureSlot("g.down") : null,
            Left = left ? new GestureSlot("g.left", new Dictionary<string, string> { ["k"] = "v" }) : null,
            Right = right ? new GestureSlot("g.right") : null,
        };

    public static EngineDecision KeyDown(this RemapEngine e, ushort vk) => e.Process(InputEvent.KeyDown(vk));
    public static EngineDecision KeyUp(this RemapEngine e, ushort vk) => e.Process(InputEvent.KeyUp(vk));
    public static EngineDecision Down(this RemapEngine e, MouseButton b, int x = 0, int y = 0, long t = 0) => e.Process(InputEvent.Down(b, x, y, t));
    public static EngineDecision Up(this RemapEngine e, MouseButton b, int x = 0, int y = 0, long t = 0) => e.Process(InputEvent.Up(b, x, y, t));
    public static EngineDecision Move(this RemapEngine e, int x, int y) => e.Process(InputEvent.Move(x, y));


    public static string[] ActionIds(EngineDecision d) => d.Actions.Select(a => a.ActionId).ToArray();
}
