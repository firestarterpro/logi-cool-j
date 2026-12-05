using System.Text.Json.Serialization;

namespace LogiCoolJ.Contracts.Input;

// First-party keyboard/mouse control layer (INPUT_LAYER.md). The profile file is `input.json` in the profile folder; it is part
// of the existing profile, not a second configuration authority. Every field is optional; a missing file means the layer is off.

/// <summary>Root of input.json.</summary>
public sealed record InputProfile
{
    /// <summary>Master switch. False (the default) means no hooks are installed at all.</summary>
    [JsonPropertyName("enabled")] public bool Enabled { get; init; }

    /// <summary>Chord that toggles the layer on/off from the hook itself, before any binding is evaluated. Cannot be bound.</summary>
    [JsonPropertyName("killChord")] public string KillChord { get; init; } = "Ctrl+Alt+Shift+Pause";

    /// <summary>When false (default), input injected by any other program (including Logitech software) is passed through untouched.</summary>
    [JsonPropertyName("remapForeignInjected")] public bool RemapForeignInjected { get; init; }

    [JsonPropertyName("layers")] public IReadOnlyList<InputLayerDefinition> Layers { get; init; } = Array.Empty<InputLayerDefinition>();
    [JsonPropertyName("bindings")] public IReadOnlyList<InputBinding> Bindings { get; init; } = Array.Empty<InputBinding>();
    [JsonPropertyName("gestures")] public IReadOnlyList<GestureButtonDefinition> Gestures { get; init; } = Array.Empty<GestureButtonDefinition>();

    /// <summary>
    /// Controls to take back from Logitech software while the layer is on (HID++ un-divert, re-checked every few seconds,
    /// handed back when the layer turns off). Needed when Options+ diverts a control and re-injects it as an instant click.
    /// </summary>
    /// <summary>
    /// Gestures read directly from a Logitech device over HID++ (listen-only; LIFT_GESTURE_ASSESSMENT.md Stage A). The device
    /// must already be diverting the control with raw XY (Options+ "Gestures > Custom" with every slot set to "Do nothing").
    /// Active only while the layer is running and enabled.
    /// </summary>
    [JsonPropertyName("deviceGestures")] public IReadOnlyList<DeviceGestureDefinition> DeviceGestures { get; init; } = Array.Empty<DeviceGestureDefinition>();

    [JsonPropertyName("releaseFromLogitech")] public IReadOnlyList<ReleaseFromLogitech> ReleaseFromLogitech { get; init; } = Array.Empty<ReleaseFromLogitech>();
}

/// <summary>Device product id and REPROG_CONTROLS_V4 control ids, as hex strings (e.g. "B031", ["0053"]).</summary>
public sealed record ReleaseFromLogitech(
    [property: JsonPropertyName("productId")] string ProductId,
    [property: JsonPropertyName("controls")] IReadOnlyList<string> Controls);

/// <summary>A momentary layer: active while <see cref="Hold"/> is held. The hold control is consumed; a lone tap is replayed when <see cref="TapPassthrough"/>.</summary>
public sealed record InputLayerDefinition(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("hold")] string Hold,
    [property: JsonPropertyName("tapPassthrough")] bool TapPassthrough = true);

/// <summary>
/// Trigger to action. <see cref="Trigger"/> is a chord such as "F5", "Ctrl+Shift+F5", "LaunchApp2" (Calculator) or "Mouse:X1".
/// The scope is (layer, chord): two bindings with the same scope conflict and the later one is ignored with a profile issue.
/// </summary>
public sealed record InputBinding
{
    [JsonPropertyName("id")] public string? Id { get; init; }
    [JsonPropertyName("trigger")] public string Trigger { get; init; } = "";
    /// <summary>Null = base layer.</summary>
    [JsonPropertyName("layer")] public string? Layer { get; init; }
    [JsonPropertyName("actionId")] public string ActionId { get; init; } = "";
    /// <summary>Arguments passed to the action (e.g. {"keys":"Ctrl+C"} for the input.keys built-in).</summary>
    [JsonPropertyName("arguments")] public IReadOnlyDictionary<string, string>? Arguments { get; init; }
    /// <summary>Reserved for device attribution (e.g. "mx-keys"). v1 bindings are device-agnostic; see INPUT_LAYER.md.</summary>
    [JsonPropertyName("device")] public string? Device { get; init; }
}

/// <summary>
/// A mouse button turned into a gesture button: while held, pointer movement is consumed and accumulated; on release the
/// dominant direction (or a click when movement stays under the threshold) selects the action. A slot with no action replays
/// the button's native click (click slot) or does nothing (direction slots).
/// </summary>
public sealed record GestureButtonDefinition
{
    [JsonPropertyName("id")] public string Id { get; init; } = "";
    /// <summary>Mouse:Middle, Mouse:X1 or Mouse:X2.</summary>
    [JsonPropertyName("button")] public string Button { get; init; } = "Mouse:Middle";
    /// <summary>Pixels of accumulated movement before a release counts as a direction. Default is a starting value, not a measured one.</summary>
    [JsonPropertyName("thresholdPx")] public int ThresholdPx { get; init; } = 40;
    [JsonPropertyName("click")] public GestureSlot? Click { get; init; }
    [JsonPropertyName("up")] public GestureSlot? Up { get; init; }
    [JsonPropertyName("down")] public GestureSlot? Down { get; init; }
    [JsonPropertyName("left")] public GestureSlot? Left { get; init; }
    [JsonPropertyName("right")] public GestureSlot? Right { get; init; }
}

public sealed record GestureSlot(
    [property: JsonPropertyName("actionId")] string ActionId,
    [property: JsonPropertyName("arguments")] IReadOnlyDictionary<string, string>? Arguments = null);

/// <summary>Live state for the Dashboard and diagnostics.</summary>
public sealed record InputLayerStatus(
    bool Configured, bool Running, bool Enabled, string? DisabledReason, int Bindings, int Gestures,
    IReadOnlyList<string> Issues, DateTimeOffset? LastTriggerAt, string? LastTrigger);

/// <summary>A gesture on a diverted HID++ control: hold, move, release. Directions come from the device's raw-XY reports.</summary>
public sealed record DeviceGestureDefinition
{
    [JsonPropertyName("id")] public string Id { get; init; } = "";
    /// <summary>Product id as hex, e.g. "B031".</summary>
    [JsonPropertyName("productId")] public string ProductId { get; init; } = "";
    /// <summary>REPROG_CONTROLS_V4 control id as hex, e.g. "0053".</summary>
    [JsonPropertyName("control")] public string Control { get; init; } = "";
    /// <summary>Raw-XY counts before a release counts as a direction. Starting value, not measured.</summary>
    [JsonPropertyName("thresholdCounts")] public int ThresholdCounts { get; init; } = 150;
    /// <summary>
    /// When true (default), Logi Cool J makes sure the control is diverted with raw XY while the layer is on (Stage B), so the
    /// gesture works without Options+; it writes nothing when Options+ already routes it, and puts back what it found when the
    /// layer turns off. False = listen only (requires Options+ "Gestures" on the control).
    /// </summary>
    [JsonPropertyName("route")] public bool Route { get; init; } = true;
    /// <summary>
    /// When true, Logi Cool J leaves the control alone while the Options+ agent runs (no divert, no action), so an Options+
    /// assignment on the same button never fires twice. It takes the control as soon as Logitech is closed (Daily Mode) and keeps
    /// it through Lift reconnects and wakes. Default false (Stage A listen-only use alongside Options+).
    /// </summary>
    [JsonPropertyName("onlyWhenLogitechClosed")] public bool OnlyWhenLogitechClosed { get; init; }
    [JsonPropertyName("click")] public GestureSlot? Click { get; init; }
    [JsonPropertyName("up")] public GestureSlot? Up { get; init; }
    [JsonPropertyName("down")] public GestureSlot? Down { get; init; }
    [JsonPropertyName("left")] public GestureSlot? Left { get; init; }
    [JsonPropertyName("right")] public GestureSlot? Right { get; init; }
}
