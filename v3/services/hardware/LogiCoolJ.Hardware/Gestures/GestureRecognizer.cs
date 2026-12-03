using LogiCoolJ.Contracts.Hardware;
using LogiCoolJ.Hardware.Time;

namespace LogiCoolJ.Hardware.Gestures;

/// <summary>
/// Shared gesture state machine used by the simulator and the real adapters. It owns no timers: callers feed
/// <see cref="OnInput"/> with normalized reports and call <see cref="Tick"/> from a ticker (real) or from the
/// simulated clock. All times are ticks of one clock (see <see cref="IMonotonicClock"/>).
///
/// Rules:
///  * Tap: down then up before HoldThreshold, not part of a chord or swipe. Emitted on up.
///  * Hold: a lone press reaching HoldThreshold emits HoldStart (stamped down+threshold); HoldEnd on up.
///    Repeat events start RepeatInitialDelay after HoldStart, then every RepeatInterval (Magnitude = 1-based count).
///  * Chord: a second control pressed within ChordWindow of a still-held control forms a chord (extra presses within
///    the same window grow it, each growth emits an updated Chord). A held PageKey plus any non-page press is a chord
///    immediately, with no window (Controls = held page keys + the new control). Chord members never tap.
///  * Swipe: three LCD keys pressed in sequence, each an orthogonal neighbour of the last in one straight line, each hop
///    within SwipeWindow and longer than ChordWindow. Diagonals are not recognized (contract has four directions).
///    While a pair of neighbours is a swipe candidate their taps are deferred until the swipe completes or the window
///    expires; a tap already emitted before the second key was pressed cannot be retracted.
///  * Rotate: deltas of one control inside RotateCoalesceWindow (from the first delta) are summed into one event.
/// </summary>
public sealed class GestureRecognizer
{
    private sealed class Held
    {
        public required ControlId Id;
        public long Down;
        public bool Consumed;
        public bool Hold;
        public bool InChain;
        public int Repeats;
        public long NextRepeat;
    }

    private readonly record struct PendingTap(ControlId Id, long Up, long Duration);

    private readonly object _gate = new();
    private readonly string _deviceId;
    private readonly long _freq;
    private readonly long _hold, _repeatDelay, _repeatInterval, _chordWindow, _swipeWindow, _rotateWindow;
    private readonly Action<GestureEvent> _sink;
    private readonly Dictionary<ControlId, Held> _held = new();
    private readonly List<(ControlId Id, long Down)> _chain = new();
    private readonly List<PendingTap> _pendingTaps = new();
    private readonly Dictionary<ControlId, (long Start, long Last, int Sum)> _rotate = new();
    private List<ControlId> _group = new();
    private long _groupStart;
    private long _sequence;
    private List<GestureEvent> _out = new();

    public GestureRecognizer(string deviceId, GestureOptions options, long clockFrequency, Action<GestureEvent> sink)
    {
        _deviceId = deviceId;
        _freq = clockFrequency;
        _sink = sink;
        _hold = ClockExtensions.ToTicks(options.HoldThreshold, clockFrequency);
        _repeatDelay = ClockExtensions.ToTicks(options.RepeatInitialDelay, clockFrequency);
        _repeatInterval = Math.Max(1, ClockExtensions.ToTicks(options.RepeatInterval, clockFrequency));
        _chordWindow = ClockExtensions.ToTicks(options.ChordWindow, clockFrequency);
        _swipeWindow = ClockExtensions.ToTicks(options.SwipeWindow, clockFrequency);
        _rotateWindow = ClockExtensions.ToTicks(options.RotateCoalesceWindow, clockFrequency);
    }

    public void OnInput(RawInputEvent input)
    {
        List<GestureEvent> ready;
        lock (_gate)
        {
            var t = input.TimestampTicks;
            TickCore(t);
            switch (input.Kind)
            {
                case InputKind.Rotate: Rotate(input); break;
                case InputKind.Down: FlushRotate(force: true); Down(input.Control, t); break;
                case InputKind.Up: FlushRotate(force: true); Up(input.Control, t); break;
            }
            ready = Drain();
        }
        Raise(ready);
    }

    public void Tick(long nowTicks)
    {
        List<GestureEvent> ready;
        lock (_gate)
        {
            TickCore(nowTicks);
            ready = Drain();
        }
        Raise(ready);
    }

    /// <summary>Connection lost: started holds end, everything else is dropped.</summary>
    public void Reset(long nowTicks)
    {
        List<GestureEvent> ready;
        lock (_gate)
        {
            FlushRotate(force: true);
            foreach (var h in _held.Values.OrderBy(h => h.Down))
                if (h.Hold) Emit(GestureKind.HoldEnd, new[] { h.Id }, 0, nowTicks - h.Down, null, nowTicks);
            _held.Clear();
            _chain.Clear();
            _pendingTaps.Clear();
            _rotate.Clear();
            _group = new();
            ready = Drain();
        }
        Raise(ready);
    }

    private void Raise(List<GestureEvent> events)
    {
        foreach (var e in events) _sink(e);
    }

    private List<GestureEvent> Drain()
    {
        var ready = _out.OrderBy(e => e.TimestampTicks).ToList(); // stable
        _out = new List<GestureEvent>();
        for (var i = 0; i < ready.Count; i++)
            ready[i] = ready[i] with { Sequence = ++_sequence };
        return ready;
    }

    private void Emit(GestureKind kind, IReadOnlyList<ControlId> controls, int magnitude, long durationTicks, SwipeDirection? dir, long ts) =>
        _out.Add(new GestureEvent(_deviceId, kind, controls, magnitude,
            ClockExtensions.ToTimeSpan(Math.Max(0, durationTicks), _freq), dir, ts, 0));

    private void TickCore(long now)
    {
        if (_chain.Count > 0 && now - _chain[^1].Down > _swipeWindow) BreakChain();
        foreach (var h in _held.Values.OrderBy(h => h.Down).ToList())
        {
            if (h.Consumed || h.InChain) continue;
            if (!h.Hold && now - h.Down >= _hold)
            {
                h.Hold = true;
                var start = h.Down + _hold;
                Emit(GestureKind.HoldStart, new[] { h.Id }, 0, _hold, null, start);
                h.NextRepeat = start + _repeatDelay;
            }
            if (h.Hold)
            {
                while (h.NextRepeat <= now)
                {
                    h.Repeats++;
                    Emit(GestureKind.Repeat, new[] { h.Id }, h.Repeats, h.NextRepeat - h.Down, null, h.NextRepeat);
                    h.NextRepeat += _repeatInterval;
                }
            }
        }
        FlushRotate(force: false, now);
    }

    private void Rotate(RawInputEvent input)
    {
        var t = input.TimestampTicks;
        if (input.Delta == 0) return;
        _rotate[input.Control] = _rotate.TryGetValue(input.Control, out var r)
            ? (r.Start, t, r.Sum + input.Delta)
            : (t, t, input.Delta);
        if (_rotateWindow <= 0) FlushRotate(force: true);
    }

    private void FlushRotate(bool force, long now = 0)
    {
        if (_rotate.Count == 0) return;
        foreach (var (control, r) in _rotate.ToList())
        {
            if (!force && now - r.Start < _rotateWindow) continue;
            _rotate.Remove(control);
            if (r.Sum != 0) Emit(GestureKind.Rotate, new[] { control }, r.Sum, 0, null, r.Last);
        }
    }

    private void Down(ControlId c, long t)
    {
        if (_held.ContainsKey(c)) return; // duplicate report
        var h = new Held { Id = c, Down = t };

        // Page-key chord: a held page key modifies any other press, no window.
        var pages = _held.Values.Where(x => x.Id.Kind == ControlKind.PageKey).OrderBy(x => x.Id.Index).ToList();
        if (c.Kind != ControlKind.PageKey && pages.Count > 0)
        {
            BreakChain();
            var controls = pages.Select(p => p.Id).Append(c).ToList();
            foreach (var p in pages) p.Consumed = true;
            h.Consumed = true;
            _held[c] = h;
            Emit(GestureKind.Chord, controls, 0, 0, null, t);
            return;
        }

        // Window chord.
        List<ControlId>? chord = null;
        if (_group.Count > 0 && _group.All(_held.ContainsKey) && t - _groupStart <= _chordWindow)
        {
            _group.Add(c);
            chord = _group;
        }
        else
        {
            var anchor = _held.Values.Where(x => !x.Consumed && t - x.Down <= _chordWindow).OrderBy(x => x.Down).FirstOrDefault();
            if (anchor != null)
            {
                _group = new List<ControlId> { anchor.Id, c };
                _groupStart = anchor.Down;
                chord = _group;
            }
        }
        if (chord != null)
        {
            BreakChain();
            h.Consumed = true;
            _held[c] = h;
            foreach (var id in chord) if (_held.TryGetValue(id, out var m)) m.Consumed = true;
            Emit(GestureKind.Chord, chord.ToList(), 0, 0, null, t);
            return;
        }

        _held[c] = h;
        if (c.Kind == ControlKind.LcdKey) UpdateChain(h, t);
    }

    private static bool Neighbour(int a, int b)
    {
        var dr = Math.Abs(a / 3 - b / 3);
        var dc = Math.Abs(a % 3 - b % 3);
        return dr + dc == 1;
    }

    private void UpdateChain(Held h, long t)
    {
        var idx = h.Id.Index;
        if (_chain.Count > 0 && t - _chain[^1].Down <= _swipeWindow && Neighbour(_chain[^1].Id.Index, idx))
        {
            if (_chain.Count >= 2 && (idx - _chain[^1].Id.Index) != (_chain[^1].Id.Index - _chain[^2].Id.Index))
            {
                // Turned a corner: restart the chain from the previous key.
                DropFromChain(_chain[0].Id);
                _chain.RemoveAt(0);
            }
            _chain.Add((h.Id, t));
        }
        else
        {
            BreakChain();
            _chain.Add((h.Id, t));
        }

        if (_chain.Count >= 3)
        {
            var ids = _chain.Select(c => c.Id).ToList();
            var step = ids[1].Index - ids[0].Index;
            var dir = step switch { 1 => SwipeDirection.Right, -1 => SwipeDirection.Left, 3 => SwipeDirection.Down, _ => SwipeDirection.Up };
            foreach (var id in ids)
            {
                if (_held.TryGetValue(id, out var m)) { m.Consumed = true; m.InChain = false; }
                _pendingTaps.RemoveAll(p => p.Id == id);
            }
            _chain.Clear();
            Emit(GestureKind.Swipe, ids, 0, 0, dir, t);
        }
        else if (_chain.Count == 2)
        {
            foreach (var (id, _) in _chain)
                if (_held.TryGetValue(id, out var m) && !m.Consumed) m.InChain = true;
        }
    }

    private void DropFromChain(ControlId id)
    {
        if (_held.TryGetValue(id, out var m)) m.InChain = false;
        for (var i = _pendingTaps.Count - 1; i >= 0; i--)
        {
            if (_pendingTaps[i].Id != id) continue;
            var p = _pendingTaps[i];
            _pendingTaps.RemoveAt(i);
            Emit(GestureKind.Tap, new[] { id }, 0, p.Duration, null, p.Up);
        }
    }

    /// <summary>Gives up on a swipe candidate: deferred taps are released, holds resume.</summary>
    private void BreakChain()
    {
        foreach (var p in _pendingTaps) Emit(GestureKind.Tap, new[] { p.Id }, 0, p.Duration, null, p.Up);
        _pendingTaps.Clear();
        foreach (var (id, _) in _chain) if (_held.TryGetValue(id, out var m)) m.InChain = false;
        _chain.Clear();
    }

    private void Up(ControlId c, long t)
    {
        if (!_held.Remove(c, out var h)) return;
        var duration = t - h.Down;
        if (h.Hold) Emit(GestureKind.HoldEnd, new[] { c }, 0, duration, null, t);
        else if (h.Consumed) { /* part of a chord or swipe */ }
        else if (h.InChain) _pendingTaps.Add(new PendingTap(c, t, duration));
        else Emit(GestureKind.Tap, new[] { c }, 0, duration, null, t);

        if (_group.Count > 0 && !_group.Any(_held.ContainsKey)) _group = new();
    }
}
