using LogiCoolJ.Contracts.Hardware;
using LogiCoolJ.Hardware.Adapters;
using LogiCoolJ.Hardware.Gestures;
using LogiCoolJ.Hardware.Render;
using LogiCoolJ.Hardware.Time;

namespace LogiCoolJ.Hardware.Simulator;

public sealed record SimulatorOptions
{
    /// <summary>StartAsync connects both devices (a desk with both plugged in). Default true.</summary>
    public bool ConnectOnStart { get; init; } = true;

    /// <summary>
    /// Simulated time to paint one command. Zero (default) paints immediately on a worker task. Above zero, every command
    /// waits for the simulated clock, so tests drive coalescing deterministically with AdvanceTime.
    /// </summary>
    public TimeSpan RenderLatency { get; init; } = TimeSpan.Zero;

    /// <summary>Optional per-command outcome: return SubmittedUnacknowledged to simulate a missed commit ACK (the pixels still paint) or Failed to reject the command.</summary>
    public Func<RenderCommand, RenderOutcome>? AckPolicy { get; init; }

    public int InitialDialpadBattery { get; init; } = 95;
}

/// <summary>
/// In-memory <see cref="IHardwareSimulator"/>: a Keypad and a Dialpad with the real capabilities (480x480 canvas, 3x3 tiles
/// of 118 px, brightness 10-100, battery on the Dialpad), driven by <see cref="Press"/>/<see cref="Release"/>/<see cref="Rotate"/>
/// and an injectable <see cref="ManualClock"/>. Raw and gesture events are raised synchronously on the calling thread (including
/// the thread that calls <see cref="AdvanceTime"/>). Timestamps are ticks of the simulator clock (<see cref="ManualClock.Frequency"/>).
/// </summary>
public sealed class SimulatedHardwareService : IHardwareSimulator
{
    public const string KeypadId = "sim-keypad", DialpadId = "sim-dialpad";

    private sealed class SimSink : IRenderSink
    {
        private readonly SimulatedHardwareService _owner;
        public readonly CanvasCompositor Compositor = new();
        public volatile bool Connected;
        public int Brightness = 100;
        public SimSink(SimulatedHardwareService owner) => _owner = owner;
        public bool IsAvailable => Connected;

        public async Task<(RenderOutcome Outcome, string? Detail)> ExecuteAsync(RenderCommand command, CancellationToken ct)
        {
            if (_owner._options.RenderLatency > TimeSpan.Zero)
                await _owner.Clock.DelayAsync(_owner._options.RenderLatency, ct).ConfigureAwait(false);
            if (!Connected) return (RenderOutcome.DeviceUnavailable, "Device unplugged.");
            var policy = _owner._options.AckPolicy?.Invoke(command) ?? RenderOutcome.Acknowledged;
            if (policy == RenderOutcome.Failed) return (RenderOutcome.Failed, "Rejected by AckPolicy.");
            try
            {
                if (command is BrightnessSet b) Brightness = Math.Clamp(b.Level, 10, 100);
                else Compositor.Apply(command);
            }
            catch (ArgumentException ex) { return (RenderOutcome.Failed, ex.Message); }
            return (policy, null);
        }
    }

    private sealed class Slot
    {
        public required DeviceKind Kind;
        public required string Id;
        public required DeviceCapabilities Capabilities;
        public required GestureRecognizer Recognizer;
        public required SimSink Sink;
        public required RenderQueue Queue;
        public readonly HashSet<ControlId> Held = new();
        public long Sequence;
        public DeviceStatus Status = default!;
        public int? Battery;
        public bool Charging;
        public Task Repaint = Task.CompletedTask;
    }

    private readonly SimulatorOptions _options;
    private readonly object _gate = new();
    private readonly List<Slot> _slots = new();
    private bool _started;

    public SimulatedHardwareService(ManualClock? clock = null, GestureOptions? gestureOptions = null, SimulatorOptions? options = null)
    {
        Clock = clock ?? new ManualClock();
        _options = options ?? new SimulatorOptions();
        var gestures = gestureOptions ?? GestureOptions.Default;
        _slots.Add(MakeSlot(DeviceKind.Keypad, KeypadId, KeypadAdapter.Capabilities, gestures));
        _slots.Add(MakeSlot(DeviceKind.Dialpad, DialpadId, DialpadAdapter.Capabilities, gestures));
        _slots[1].Battery = _options.InitialDialpadBattery;
    }

    private Slot MakeSlot(DeviceKind kind, string id, DeviceCapabilities caps, GestureOptions gestures)
    {
        var sink = new SimSink(this);
        var slot = new Slot
        {
            Kind = kind, Id = id, Capabilities = caps, Sink = sink,
            Recognizer = new GestureRecognizer(id, gestures, Clock.Frequency, e => Gesture?.Invoke(this, e)),
            Queue = new RenderQueue(id, sink, Clock),
        };
        slot.Status = MakeStatus(slot, ConnectionState.Absent, "Not connected (simulated).");
        return slot;
    }

    /// <summary>The simulator clock. Time only moves through <see cref="AdvanceTime"/>.</summary>
    public ManualClock Clock { get; }

    public event EventHandler<DeviceStatus>? DeviceStatusChanged;
    public event EventHandler<RawInputEvent>? RawInput;
    public event EventHandler<GestureEvent>? Gesture;

    public IReadOnlyList<DeviceStatus> Devices
    {
        get { lock (_gate) return _slots.Select(s => s.Status).Where(s => s.State != ConnectionState.Absent).ToList(); }
    }

    public DeviceCapabilities? GetCapabilities(string deviceId) => _slots.FirstOrDefault(s => s.Id == deviceId)?.Capabilities;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        lock (_gate) { if (_started) return Task.CompletedTask; _started = true; }
        foreach (var s in _slots) s.Queue.Resume();
        if (_options.ConnectOnStart) { Connect(DeviceKind.Keypad); Connect(DeviceKind.Dialpad); }
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        lock (_gate) { if (!_started) return Task.CompletedTask; _started = false; }
        foreach (var s in _slots)
        {
            bool wasConnected;
            lock (_gate) { wasConnected = s.Sink.Connected; s.Sink.Connected = false; s.Held.Clear(); }
            s.Recognizer.Reset(Clock.Ticks);
            s.Queue.Stop("Simulator stopped.");
            if (wasConnected) SetStatus(s, ConnectionState.Released, "Released.");
        }
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => new(StopAsync(CancellationToken.None));

    public void Connect(DeviceKind kind)
    {
        var s = SlotFor(kind);
        lock (_gate) { if (s.Sink.Connected) return; s.Sink.Connected = true; s.Held.Clear(); }
        s.Recognizer.Reset(Clock.Ticks);
        s.Queue.Resume();
        SetStatus(s, ConnectionState.Claimed, "Connected (simulated).");
        if (kind == DeviceKind.Keypad)
        {
            var repaint = s.Queue.RepaintAsync(CancellationToken.None);
            lock (_gate) s.Repaint = repaint;
        }
    }

    public void Disconnect(DeviceKind kind)
    {
        var s = SlotFor(kind);
        lock (_gate) { if (!s.Sink.Connected) return; s.Sink.Connected = false; s.Held.Clear(); }
        s.Recognizer.Reset(Clock.Ticks);
        SetStatus(s, ConnectionState.Absent, "Disconnected (simulated).");
    }

    public void Press(string deviceId, ControlId control) => Input(deviceId, control, InputKind.Down, 0);
    public void Release(string deviceId, ControlId control) => Input(deviceId, control, InputKind.Up, 0);

    public void Rotate(string deviceId, ControlId control, int delta)
    {
        if (control.Kind is not (ControlKind.Dial or ControlKind.Roller))
            throw new ArgumentException("Only Dial and Roller rotate.", nameof(control));
        Input(deviceId, control, InputKind.Rotate, delta);
    }

    /// <summary>Moves the simulated clock, emits time-driven gestures (hold, repeat, coalesced rotate, swipe expiry) and releases delayed renders.</summary>
    public void AdvanceTime(TimeSpan elapsed)
    {
        Clock.Advance(elapsed);
        var now = Clock.Ticks;
        foreach (var s in _slots) if (s.Sink.Connected) s.Recognizer.Tick(now);
    }

    public void SetBattery(string deviceId, int percent, bool charging)
    {
        var s = Find(deviceId);
        if (!s.Capabilities.ReportsBattery) throw new InvalidOperationException("This device has no battery.");
        s.Battery = Math.Clamp(percent, 0, 100);
        s.Charging = charging;
        if (s.Sink.Connected) SetStatus(s, ConnectionState.Claimed, "Connected (simulated).");
    }

    /// <summary>Tile images for previews: always 9 tiles for the Keypad (black until painted), empty for the Dialpad.</summary>
    public IReadOnlyDictionary<int, Bitmap32> CurrentTiles(string deviceId)
    {
        var s = Find(deviceId);
        if (s.Kind != DeviceKind.Keypad) return new Dictionary<int, Bitmap32>();
        lock (s.Sink.Compositor) return Enumerable.Range(0, 9).ToDictionary(i => i, i => s.Sink.Compositor.GetTile(i));
    }

    /// <summary>Whole 480x480 canvas, for a full-device preview.</summary>
    public Bitmap32 CurrentCanvas(string deviceId) { var s = Find(deviceId); lock (s.Sink.Compositor) return s.Sink.Compositor.Snapshot(); }

    public int CurrentBrightness(string deviceId) => Find(deviceId).Sink.Brightness;

    public Task<RenderResult> RenderAsync(RenderBatch batch, CancellationToken cancellationToken)
    {
        var s = _slots.FirstOrDefault(x => x.Id == batch.DeviceId);
        if (s == null)
            return Task.FromResult(new RenderResult(batch.DeviceId, batch.Generation, RenderOutcome.Failed, 0, TimeSpan.Zero, "Unknown device id."));
        if (s.Kind != DeviceKind.Keypad)
            return Task.FromResult(new RenderResult(batch.DeviceId, batch.Generation, RenderOutcome.Failed, 0, TimeSpan.Zero, "This device has no display."));
        return s.Queue.EnqueueAsync(batch, cancellationToken);
    }

    public Task<RenderResult?> RepaintAsync(string deviceId, CancellationToken cancellationToken)
    {
        var s = _slots.FirstOrDefault(x => x.Id == deviceId && x.Kind == DeviceKind.Keypad);
        return s == null ? Task.FromResult<RenderResult?>(null) : s.Queue.RepaintAsync(cancellationToken);
    }

    /// <summary>Completes when the automatic repaint started by the last <see cref="Connect"/> has finished.</summary>
    public async Task SettleAsync()
    {
        foreach (var s in _slots)
        {
            Task t; lock (_gate) t = s.Repaint;
            try { await t.ConfigureAwait(false); } catch { }
        }
    }

    private void Input(string deviceId, ControlId control, InputKind kind, int delta)
    {
        var s = Find(deviceId);
        if (!s.Capabilities.Controls.Contains(control))
            throw new ArgumentException($"{control} does not exist on {s.Kind}.", nameof(control));
        RawInputEvent ev;
        lock (_gate)
        {
            if (!s.Sink.Connected) return; // an unplugged device sends nothing
            if (kind == InputKind.Down && !s.Held.Add(control)) return;
            if (kind == InputKind.Up && !s.Held.Remove(control)) return;
            ev = new RawInputEvent(s.Id, control, kind, Clock.Ticks, delta, ++s.Sequence);
        }
        RawInput?.Invoke(this, ev);
        s.Recognizer.OnInput(ev);
    }

    private Slot SlotFor(DeviceKind kind) => _slots.First(s => s.Kind == kind);
    private Slot Find(string deviceId) => _slots.FirstOrDefault(s => s.Id == deviceId)
        ?? throw new ArgumentException("Unknown device id.", nameof(deviceId));

    private DeviceStatus MakeStatus(Slot s, ConnectionState state, string? detail) =>
        new(new DeviceIdentity(s.Id, s.Kind, "Simulator", s.Kind == DeviceKind.Keypad ? "MX Creative Keypad (simulated)" : "MX Creative Dialpad (simulated)"),
            state, s.Capabilities.ReportsBattery && state == ConnectionState.Claimed ? s.Battery : null,
            s.Capabilities.ReportsBattery && state == ConnectionState.Claimed ? s.Charging : null,
            new DateTimeOffset(DateTime.UnixEpoch.AddTicks(Clock.Ticks), TimeSpan.Zero), detail);

    private void SetStatus(Slot s, ConnectionState state, string? detail)
    {
        var next = MakeStatus(s, state, detail);
        lock (_gate) s.Status = next;
        DeviceStatusChanged?.Invoke(this, next);
    }
}
