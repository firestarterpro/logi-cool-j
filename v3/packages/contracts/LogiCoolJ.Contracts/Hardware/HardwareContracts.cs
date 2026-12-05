namespace LogiCoolJ.Contracts.Hardware;

// Direct hardware boundary (V1_ARCHITECTURE_LOCK D10).
// Device ids are opaque, session-stable strings. Serial numbers and unit identifiers never appear in
// public logs, fixtures or Dashboard payloads.

public enum DeviceKind { Keypad, Dialpad }

public enum ConnectionState { Absent, Connecting, Claimed, Released, Faulted }

public enum ControlKind { LcdKey, PageKey, Dial, Roller, Button }

/// <summary>LcdKey 0-8 row-major; PageKey 0 = previous, 1 = next; Dial 0; Roller 0; Button 0-3.</summary>
public readonly record struct ControlId(ControlKind Kind, int Index)
{
    public override string ToString() => $"{Kind}:{Index}";
}

public sealed record DeviceIdentity(string DeviceId, DeviceKind Kind, string Transport, string DisplayName);

public sealed record DeviceCapabilities(
    DeviceKind Kind,
    int GridColumns,
    int GridRows,
    int TilePixelWidth,
    int TilePixelHeight,
    int CanvasPixelWidth,
    int CanvasPixelHeight,
    bool SupportsBrightness,
    int BrightnessMin,
    int BrightnessMax,
    bool SupportsEdgeGlow,
    bool SupportsRegionRender,
    bool ReportsBattery,
    IReadOnlyList<ControlId> Controls);

public sealed record DeviceStatus(
    DeviceIdentity Identity,
    ConnectionState State,
    int? BatteryPercent,
    bool? Charging,
    DateTimeOffset ObservedAt,
    string? Detail);

public enum InputKind { Down, Up, Rotate }

/// <summary>One physical report, normalized. TimestampTicks is Stopwatch-based (monotonic). Delta is signed for Rotate, 0 otherwise.</summary>
public sealed record RawInputEvent(
    string DeviceId,
    ControlId Control,
    InputKind Kind,
    long TimestampTicks,
    int Delta,
    long Sequence);

public enum GestureKind { Tap, HoldStart, Repeat, HoldEnd, Chord, Swipe, Rotate }

public enum SwipeDirection { Left, Right, Up, Down }

/// <summary>
/// Recognized gesture. Controls lists every control in a chord. Magnitude is the signed accumulated delta for Rotate
/// and the repeat count for Repeat. Duration is press duration (Tap, HoldEnd) or 0.
/// </summary>
public sealed record GestureEvent(
    string DeviceId,
    GestureKind Kind,
    IReadOnlyList<ControlId> Controls,
    int Magnitude,
    TimeSpan Duration,
    SwipeDirection? Direction,
    long TimestampTicks,
    long Sequence);

public sealed record GestureOptions(
    TimeSpan HoldThreshold,
    TimeSpan RepeatInitialDelay,
    TimeSpan RepeatInterval,
    TimeSpan ChordWindow,
    TimeSpan SwipeWindow,
    TimeSpan RotateCoalesceWindow)
{
    public static GestureOptions Default { get; } = new(
        HoldThreshold: TimeSpan.FromMilliseconds(450),
        RepeatInitialDelay: TimeSpan.FromMilliseconds(450),
        RepeatInterval: TimeSpan.FromMilliseconds(120),
        ChordWindow: TimeSpan.FromMilliseconds(60),
        SwipeWindow: TimeSpan.FromMilliseconds(350),
        RotateCoalesceWindow: TimeSpan.FromMilliseconds(16));
}

public readonly record struct Rgb(byte R, byte G, byte B);

/// <summary>Uncompressed 32-bit BGRA pixels, row-major, no padding. Adapters encode for the device.</summary>
public sealed record Bitmap32(int Width, int Height, byte[] Bgra);

public abstract record RenderCommand;
public sealed record TileRender(int TileIndex, Bitmap32 Image) : RenderCommand;
public sealed record RegionRender(int X, int Y, Bitmap32 Image) : RenderCommand;
public sealed record CanvasRender(Bitmap32 Image) : RenderCommand;
public sealed record BrightnessSet(int Level) : RenderCommand;
/// <summary>Keycap-edge glow: the adapter paints the tile perimeter so light reaches the keycap edge.</summary>
public sealed record EdgeGlow(int TileIndex, Rgb Color, int ThicknessPx) : RenderCommand;

/// <summary>
/// A batch for one device. A newer Generation supersedes any queued, unsent older batch for that device.
/// Atomic batches are submitted together (coordinated full-grid updates).
/// </summary>
public sealed record RenderBatch(string DeviceId, long Generation, IReadOnlyList<RenderCommand> Commands, bool Atomic);

public enum RenderOutcome { Acknowledged, SubmittedUnacknowledged, Superseded, Failed, DeviceUnavailable }

public sealed record RenderResult(string DeviceId, long Generation, RenderOutcome Outcome, int CommandsAcknowledged, TimeSpan Elapsed, string? Detail);

public interface IHardwareService : IAsyncDisposable
{
    IReadOnlyList<DeviceStatus> Devices { get; }
    DeviceCapabilities? GetCapabilities(string deviceId);

    event EventHandler<DeviceStatus>? DeviceStatusChanged;
    event EventHandler<RawInputEvent>? RawInput;
    event EventHandler<GestureEvent>? Gesture;

    /// <summary>Discover and claim supported devices; keeps retrying discovery for reconnects until stopped.</summary>
    Task StartAsync(CancellationToken cancellationToken);

    /// <summary>Release every device handle cleanly so Logitech software can reclaim the devices.</summary>
    Task StopAsync(CancellationToken cancellationToken);

    Task<RenderResult> RenderAsync(RenderBatch batch, CancellationToken cancellationToken);

    /// <summary>Replays the last acknowledged frame (after reconnect or on demand).</summary>
    Task<RenderResult?> RepaintAsync(string deviceId, CancellationToken cancellationToken);
}

/// <summary>Extra controls only the simulator exposes, for tests and the Dashboard hardware preview.</summary>
public interface IHardwareSimulator : IHardwareService
{
    void Connect(DeviceKind kind);
    void Disconnect(DeviceKind kind);
    void Press(string deviceId, ControlId control);
    void Release(string deviceId, ControlId control);
    void Rotate(string deviceId, ControlId control, int delta);
    void AdvanceTime(TimeSpan elapsed);
    void SetBattery(string deviceId, int percent, bool charging);
    /// <summary>Last frame per tile, for previews and assertions.</summary>
    IReadOnlyDictionary<int, Bitmap32> CurrentTiles(string deviceId);
}

// ---- discovery report (non-sensitive: no device paths, no serials) ----

/// <summary>A Logitech (VID 046D) HID interface as the direct adapters see it. Usage is "PAGE:USAGE" in hex.</summary>
public sealed record HidInterfaceReport(string Pid, string Usage, int Collection, string Role);

/// <summary>An interface or claim attempt a direct adapter did not accept. Adapter is null for an interface no adapter wants.</summary>
public sealed record HidRejectionReport(string? Adapter, string? Pid, string? Usage, int? Collection, string Reason);

public sealed record SlotReport(string Id, string Kind, string State, string? Detail);

public sealed record HardwareDiscoveryReport(
    IReadOnlyList<string> LogitechProcesses,
    IReadOnlyList<HidInterfaceReport> InterfacesDiscovered,
    IReadOnlyList<HidInterfaceReport> InterfacesMatched,
    IReadOnlyList<HidRejectionReport> Rejected,
    IReadOnlyList<SlotReport> Slots,
    int DevicesClaimed,
    bool OptionsPlusMayHoldDevices)
{
    public static HardwareDiscoveryReport Empty(IReadOnlyList<string> processes) =>
        new(processes, Array.Empty<HidInterfaceReport>(), Array.Empty<HidInterfaceReport>(), Array.Empty<HidRejectionReport>(),
            Array.Empty<SlotReport>(), 0, processes.Count > 0);
}

/// <summary>Optional capability of a hardware service: run a claim pass now and describe what discovery sees. The simulator need not implement it.</summary>
public interface IDiscoverableHardware
{
    /// <summary>Runs one discovery/claim pass immediately (starts the service when it is not started).</summary>
    Task DiscoverNowAsync(CancellationToken cancellationToken);

    /// <summary>Read-only snapshot: HID enumeration, adapter matching and slot states. Never claims.</summary>
    HardwareDiscoveryReport DescribeDiscovery(IReadOnlyList<string> logitechProcesses);
}
