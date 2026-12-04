using System.Globalization;
using LogiCoolJ.Contracts.Input;

namespace LogiCoolJ.Input;

/// <summary>
/// Pure recognizer for gestures read from a device over HID++ (diverted-button + raw-XY reports). Separate from
/// <see cref="RemapEngine"/> on purpose: it never sees Windows input and never suppresses anything; the device itself keeps the
/// pointer still because raw XY is diverted. Callers serialize calls.
/// </summary>
public sealed class DeviceGestureRecognizer
{
    /// <summary>Raw-XY reports with a component above this are treated as glitches and ignored (E10).</summary>
    public const int MaxCountsPerReport = 2000;
    public const long HoldTimeoutMs = 10_000;

    private readonly Dictionary<(ushort Pid, ushort Cid), DeviceGestureDefinition> _defs = new();
    private readonly List<string> _issues = new();
    private (ushort Pid, ushort Cid, long At)? _held;
    private int _dx, _dy;

    public DeviceGestureRecognizer(IEnumerable<DeviceGestureDefinition> definitions)
    {
        foreach (var d in definitions)
        {
            if (!ushort.TryParse(d.ProductId, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var pid) ||
                !ushort.TryParse(d.Control, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var cid))
            { _issues.Add($"device gesture '{d.Id}': productId and control must be hex (e.g. B031, 0053); ignored."); continue; }
            if (!_defs.TryAdd((pid, cid), d with { ThresholdCounts = Math.Clamp(d.ThresholdCounts, 10, 20000) }))
                _issues.Add($"device gesture '{d.Id}': {d.ProductId}/{d.Control} already has a gesture; ignored.");
        }
    }

    public IReadOnlyList<string> Issues => _issues;
    public int Count => _defs.Count;
    public IEnumerable<ushort> ProductIds => _defs.Keys.Select(k => k.Pid).Distinct();
    public bool Holding => _held != null;

    /// <summary>Diverted-buttons report: the full set of currently held controls on that device.</summary>
    public TriggeredAction? OnHeld(ushort pid, IReadOnlySet<ushort> held, long nowMs)
    {
        if (_held is { } h && h.Pid == pid && !held.Contains(h.Cid))
        {
            _held = null;
            return Resolve(_defs[(h.Pid, h.Cid)]);
        }
        if (_held == null)
            foreach (var cid in held)
                if (_defs.ContainsKey((pid, cid))) { _held = (pid, cid, nowMs); _dx = _dy = 0; break; }
        return null;
    }

    public void OnRawXY(ushort pid, int dx, int dy)
    {
        if (_held is not { } h || h.Pid != pid) return;
        if (Math.Abs(dx) > MaxCountsPerReport || Math.Abs(dy) > MaxCountsPerReport) return;
        _dx += dx; _dy += dy;
    }

    /// <summary>Device gone, sleep, disable: forget the hold without acting.</summary>
    public void Reset() { _held = null; _dx = _dy = 0; }

    /// <summary>Drops a hold whose release never arrived.</summary>
    public bool Tick(long nowMs)
    {
        if (_held is { } h && nowMs - h.At > HoldTimeoutMs) { Reset(); return true; }
        return false;
    }

    private TriggeredAction? Resolve(DeviceGestureDefinition d)
    {
        var ax = Math.Abs(_dx); var ay = Math.Abs(_dy);
        string dir; GestureSlot? slot;
        if (Math.Max(ax, ay) < d.ThresholdCounts) { dir = "click"; slot = d.Click; }
        else if (ax >= ay) { dir = _dx > 0 ? "right" : "left"; slot = _dx > 0 ? d.Right : d.Left; }
        else { dir = _dy > 0 ? "down" : "up"; slot = _dy > 0 ? d.Down : d.Up; }
        _dx = _dy = 0;
        return slot is { ActionId.Length: > 0 } ? new TriggeredAction(slot.ActionId, slot.Arguments, $"DeviceGesture:{d.Id}:{dir}", FromMouse: true) : null;
    }
}
