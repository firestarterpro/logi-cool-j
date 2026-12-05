using LogiCoolJ.Contracts.Hardware;

namespace LogiCoolJ.Runtime.Tests;

/// <summary>Small in-test fake of <see cref="IHardwareSimulator"/>: tap, hold, chord and rotate only. Host and Dashboard use the Hardware worker's simulator.</summary>
public sealed class MinimalSimulator : IHardwareSimulator
{
    public const string KeypadId = "sim-keypad";
    public const string DialpadId = "sim-dialpad";
    private readonly object _gate = new();
    private readonly Dictionary<string, DeviceStatus> _devices = new();
    private readonly Dictionary<string, Dictionary<int, Bitmap32>> _tiles = new();
    private readonly Dictionary<(string, ControlId), long> _down = new();
    private readonly HashSet<(string, ControlId)> _holding = new();
    private readonly HashSet<(string, ControlId)> _chorded = new();
    private readonly GestureOptions _options = GestureOptions.Default;
    private long _now; // ticks of virtual time
    private long _seq;

    public IReadOnlyList<DeviceStatus> Devices { get { lock (_gate) return _devices.Values.ToList(); } }
    public event EventHandler<DeviceStatus>? DeviceStatusChanged;
    public event EventHandler<RawInputEvent>? RawInput;
    public event EventHandler<GestureEvent>? Gesture;

    public List<RenderBatch> Rendered { get; } = new();

    public DeviceCapabilities? GetCapabilities(string deviceId) => deviceId switch
    {
        KeypadId => new(DeviceKind.Keypad, 3, 3, 90, 90, 270, 270, true, 0, 100, true, true, false,
            Enumerable.Range(0, 9).Select(i => new ControlId(ControlKind.LcdKey, i)).Concat(new[] { new ControlId(ControlKind.PageKey, 0), new ControlId(ControlKind.PageKey, 1) }).ToList()),
        DialpadId => new(DeviceKind.Dialpad, 0, 0, 0, 0, 0, 0, false, 0, 0, false, false, true,
            new[] { new ControlId(ControlKind.Dial, 0), new ControlId(ControlKind.Roller, 0) }.Concat(Enumerable.Range(0, 4).Select(i => new ControlId(ControlKind.Button, i))).ToList()),
        _ => null,
    };

    public Task StartAsync(CancellationToken cancellationToken) { Connect(DeviceKind.Keypad); Connect(DeviceKind.Dialpad); return Task.CompletedTask; }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        foreach (var k in new[] { DeviceKind.Keypad, DeviceKind.Dialpad }) SetState(k, ConnectionState.Released, "Released for Logitech software.");
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static string IdOf(DeviceKind k) => k == DeviceKind.Keypad ? KeypadId : DialpadId;

    private void SetState(DeviceKind kind, ConnectionState state, string? detail)
    {
        DeviceStatus st;
        lock (_gate)
        {
            var id = IdOf(kind);
            var name = kind == DeviceKind.Keypad ? "Simulated Keypad" : "Simulated Dialpad";
            var old = _devices.GetValueOrDefault(id);
            st = new DeviceStatus(new DeviceIdentity(id, kind, "simulator", name), state, old?.BatteryPercent ?? 100, old?.Charging ?? false, DateTimeOffset.UtcNow, detail);
            _devices[id] = st;
        }
        DeviceStatusChanged?.Invoke(this, st);
    }

    public void Connect(DeviceKind kind) => SetState(kind, ConnectionState.Claimed, "Simulator");
    public void Disconnect(DeviceKind kind) => SetState(kind, ConnectionState.Absent, "Disconnected");

    public void SetBattery(string deviceId, int percent, bool charging)
    {
        DeviceStatus st;
        lock (_gate)
        {
            if (!_devices.TryGetValue(deviceId, out var old)) return;
            st = old with { BatteryPercent = percent, Charging = charging, ObservedAt = DateTimeOffset.UtcNow };
            _devices[deviceId] = st;
        }
        DeviceStatusChanged?.Invoke(this, st);
    }

    public void Press(string deviceId, ControlId control)
    {
        GestureEvent? chord = null;
        lock (_gate)
        {
            _down[(deviceId, control)] = _now;
            if (control.Kind == ControlKind.PageKey)
            {
                var other = new ControlId(ControlKind.PageKey, 1 - control.Index);
                if (_down.TryGetValue((deviceId, other), out var t) && _now - t <= _options.ChordWindow.Ticks + 1)
                {
                    _chorded.Add((deviceId, control)); _chorded.Add((deviceId, other));
                    chord = new GestureEvent(deviceId, GestureKind.Chord, new[] { other, control }, 0, TimeSpan.Zero, null, _now, ++_seq);
                }
            }
        }
        RawInput?.Invoke(this, new RawInputEvent(deviceId, control, InputKind.Down, _now, 0, Interlocked.Increment(ref _seq)));
        if (chord is not null) Gesture?.Invoke(this, chord);
    }

    public void Release(string deviceId, ControlId control)
    {
        GestureEvent? g = null; long start;
        lock (_gate)
        {
            if (!_down.Remove((deviceId, control), out start)) return;
            var dur = TimeSpan.FromTicks(_now - start);
            if (_chorded.Remove((deviceId, control))) { }
            else if (_holding.Remove((deviceId, control))) g = new GestureEvent(deviceId, GestureKind.HoldEnd, new[] { control }, 0, dur, null, _now, ++_seq);
            else g = new GestureEvent(deviceId, GestureKind.Tap, new[] { control }, 0, dur, null, _now, ++_seq);
        }
        RawInput?.Invoke(this, new RawInputEvent(deviceId, control, InputKind.Up, _now, 0, Interlocked.Increment(ref _seq)));
        if (g is not null) Gesture?.Invoke(this, g);
    }

    public void Rotate(string deviceId, ControlId control, int delta)
    {
        RawInput?.Invoke(this, new RawInputEvent(deviceId, control, InputKind.Rotate, _now, delta, Interlocked.Increment(ref _seq)));
        Gesture?.Invoke(this, new GestureEvent(deviceId, GestureKind.Rotate, new[] { control }, delta, TimeSpan.Zero, null, _now, Interlocked.Increment(ref _seq)));
    }

    public void AdvanceTime(TimeSpan elapsed)
    {
        var started = new List<GestureEvent>();
        lock (_gate)
        {
            _now += elapsed.Ticks;
            foreach (var kv in _down.ToList())
                if (!_holding.Contains(kv.Key) && !_chorded.Contains(kv.Key) && _now - kv.Value >= _options.HoldThreshold.Ticks)
                {
                    _holding.Add(kv.Key);
                    started.Add(new GestureEvent(kv.Key.Item1, GestureKind.HoldStart, new[] { kv.Key.Item2 }, 0, TimeSpan.FromTicks(_now - kv.Value), null, _now, ++_seq));
                }
        }
        foreach (var g in started) Gesture?.Invoke(this, g);
    }

    public Task<RenderResult> RenderAsync(RenderBatch batch, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            Rendered.Add(batch);
            if (!_devices.TryGetValue(batch.DeviceId, out var d) || d.State != ConnectionState.Claimed)
                return Task.FromResult(new RenderResult(batch.DeviceId, batch.Generation, RenderOutcome.DeviceUnavailable, 0, TimeSpan.Zero, "Not connected"));
            if (!_tiles.TryGetValue(batch.DeviceId, out var t)) _tiles[batch.DeviceId] = t = new();
            foreach (var c in batch.Commands) if (c is TileRender tr) t[tr.TileIndex] = tr.Image;
        }
        return Task.FromResult(new RenderResult(batch.DeviceId, batch.Generation, RenderOutcome.Acknowledged, batch.Commands.Count, TimeSpan.Zero, null));
    }

    public Task<RenderResult?> RepaintAsync(string deviceId, CancellationToken cancellationToken) =>
        Task.FromResult<RenderResult?>(new RenderResult(deviceId, 0, RenderOutcome.Acknowledged, 0, TimeSpan.Zero, "Simulator keeps its last frame."));

    public IReadOnlyDictionary<int, Bitmap32> CurrentTiles(string deviceId)
    {
        lock (_gate) return _tiles.TryGetValue(deviceId, out var t) ? new Dictionary<int, Bitmap32>(t) : new Dictionary<int, Bitmap32>();
    }
}
