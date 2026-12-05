namespace LogiCoolJ.Input;

public enum InputEventKind { KeyDown, KeyUp, MouseDown, MouseUp, MouseMove }

public enum MouseButton { None, Left, Right, Middle, X1, X2 }

/// <summary>
/// One low-level event as the hook saw it. <see cref="X"/>/<see cref="Y"/> are the screen position the pointer would move to
/// (MSLLHOOKSTRUCT.pt). <see cref="OwnInjection"/> marks input Logi Cool J injected itself (tagged dwExtraInfo).
/// </summary>
public readonly record struct InputEvent(
    InputEventKind Kind, ushort Vk = 0, MouseButton Button = MouseButton.None, int X = 0, int Y = 0,
    bool Injected = false, bool OwnInjection = false, long TimestampMs = 0)
{
    public static InputEvent KeyDown(ushort vk, long t = 0) => new(InputEventKind.KeyDown, vk, TimestampMs: t);
    public static InputEvent KeyUp(ushort vk, long t = 0) => new(InputEventKind.KeyUp, vk, TimestampMs: t);
    public static InputEvent Down(MouseButton b, int x = 0, int y = 0, long t = 0) => new(InputEventKind.MouseDown, 0, b, x, y, TimestampMs: t);
    public static InputEvent Up(MouseButton b, int x = 0, int y = 0, long t = 0) => new(InputEventKind.MouseUp, 0, b, x, y, TimestampMs: t);
    public static InputEvent Move(int x, int y, long t = 0) => new(InputEventKind.MouseMove, 0, MouseButton.None, x, y, TimestampMs: t);
}

public enum SyntheticKind { Key, MouseButton, Unicode }

/// <summary>Input the layer asks the injector to send (always tagged as own injection).</summary>
public readonly record struct SyntheticInput(SyntheticKind Kind, ushort Vk, MouseButton Button, bool Down)
{
    public static SyntheticInput Key(ushort vk, bool down) => new(SyntheticKind.Key, vk, MouseButton.None, down);
    public static SyntheticInput Mouse(MouseButton b, bool down) => new(SyntheticKind.MouseButton, 0, b, down);
    /// <summary>One UTF-16 code unit typed as text (KEYEVENTF_UNICODE); <see cref="Vk"/> carries the code unit.</summary>
    public static SyntheticInput Unicode(char c, bool down) => new(SyntheticKind.Unicode, c, MouseButton.None, down);
}

/// <summary>An action the engine wants invoked. Dispatch happens off the hook thread.</summary>
public sealed record TriggeredAction(string ActionId, IReadOnlyDictionary<string, string>? Arguments, string Trigger, bool FromMouse);

/// <summary>What the hook must do with the event, plus side effects to perform after returning.</summary>
public sealed class EngineDecision
{
    public static EngineDecision Pass { get; } = new(false);
    public EngineDecision(bool suppress) { Suppress = suppress; }
    public bool Suppress { get; }
    public List<SyntheticInput> Inject { get; } = new();
    public List<TriggeredAction> Actions { get; } = new();
    /// <summary>Non-null when the kill chord toggled the layer (new enabled state).</summary>
    public bool? EnabledChanged { get; set; }
    public bool IsPlainPass => !Suppress && Inject.Count == 0 && Actions.Count == 0 && EnabledChanged is null;
}
