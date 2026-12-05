using System.Globalization;
using LogiCoolJ.Contracts.Input;
using LogiCoolJ.Hardware.Adapters;
using LogiCoolJ.Hardware.Hid;

namespace LogiCoolJ.Input;

/// <summary>
/// The HID++ side of input.json (<c>deviceGestures</c>): listener + recognizer + control claim for every listed device
/// (Lift buttons and divertable MX Keys keys alike, one path). <see cref="RebuildAsync"/> tears the three down and rebuilds them
/// from the current profile, so a saved profile takes effect without a restart.
/// </summary>
public sealed class DeviceGestureRuntime : IAsyncDisposable
{
    private readonly IHidProvider _provider;
    private readonly Func<InputProfile?> _profile;
    private readonly Func<TriggeredAction, Task> _dispatch;
    private readonly Action<string, string> _diag;
    private readonly Func<bool> _optionsAgentRunning;
    private readonly TimeSpan? _claimInterval, _listenRetry;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _recGate = new();
    private bool _on;

    public DeviceGestureRuntime(IHidProvider provider, Func<InputProfile?> profile, Func<TriggeredAction, Task> dispatch,
        Action<string, string> diag, Func<bool> optionsAgentRunning, TimeSpan? claimInterval = null, TimeSpan? listenRetry = null)
    {
        _provider = provider; _profile = profile; _dispatch = dispatch; _diag = diag; _optionsAgentRunning = optionsAgentRunning;
        _claimInterval = claimInterval; _listenRetry = listenRetry;
    }

    public ControlClaimService? Claim { get; private set; }
    public HidppDivertedListener? Listener { get; private set; }
    public DeviceGestureRecognizer? Recognizer { get; private set; }
    /// <summary>How many times the stack was (re)built. Diagnostics and tests.</summary>
    public int Builds { get; private set; }

    public async Task RebuildAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await TearDownAsync().ConfigureAwait(false);
            Builds++;
            var defs = _profile()?.DeviceGestures ?? Array.Empty<DeviceGestureDefinition>();
            if (defs.Count == 0) return;
            var rec = new DeviceGestureRecognizer(defs);
            foreach (var i in rec.Issues) _diag("warning", "input.json: " + i);
            if (rec.Count == 0) return;
            Recognizer = rec;
            var listener = new HidppDivertedListener(_provider, rec.ProductIds.ToList(), _diag, _listenRetry);
            listener.Held += (pid, held) =>
            {
                TriggeredAction? a;
                lock (_recGate) a = rec.OnHeld(pid, held, Environment.TickCount64);
                if (a != null) _ = DispatchAsync(a);
            };
            listener.RawXY += (pid, dx, dy) => { lock (_recGate) rec.OnRawXY(pid, dx, dy); };
            listener.Lost += _ => { lock (_recGate) rec.Reset(); };
            Listener = listener;

            var parsed = new List<(DeviceGestureDefinition Def, ReleasedControl Control)>();
            foreach (var d in defs.Where(d => d.Route))
                if (ushort.TryParse(d.ProductId, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var pid) &&
                    ushort.TryParse(d.Control, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var cid))
                    parsed.Add((d, new ReleasedControl(pid, cid)));
            var routed = parsed.Select(x => x.Control).Distinct().ToList();
            // Click-only controls (Forward, the top button, most keyboard keys) need no raw XY: the pointer keeps moving while they are held.
            var clickOnly = parsed.Where(x => x.Def.Up == null && x.Def.Down == null && x.Def.Left == null && x.Def.Right == null).Select(x => x.Control).ToList();
            var closedOnly = parsed.Where(x => x.Def.OnlyWhenLogitechClosed).Select(x => x.Control).ToHashSet();
            if (routed.Count > 0)
                Claim = new ControlClaimService(_provider, routed, _diag, _claimInterval, withoutRawXy: clickOnly,
                    claimNow: c => !closedOnly.Contains(c) || !_optionsAgentRunning());
            await ApplyAsync().ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    /// <summary>Layer on = listen and claim; off = stop and put the device back.</summary>
    public async Task SetActiveAsync(bool on)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try { _on = on; await ApplyAsync().ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    private async Task ApplyAsync()
    {
        if (Claim != null) await Claim.SetActiveAsync(_on).ConfigureAwait(false);
        if (Listener != null)
        {
            if (_on) Listener.Start();
            else { await Listener.StopAsync().ConfigureAwait(false); lock (_recGate) Recognizer?.Reset(); }
        }
    }

    private async Task TearDownAsync()
    {
        if (Listener != null) { try { await Listener.DisposeAsync().ConfigureAwait(false); } catch { } Listener = null; }
        if (Claim != null) { try { await Claim.DisposeAsync().ConfigureAwait(false); } catch { } Claim = null; }
        Recognizer = null;
    }

    private async Task DispatchAsync(TriggeredAction a)
    {
        // "DeviceGesture:<id>:<slot>": a control marked onlyWhenLogitechClosed belongs to Options+ while its agent runs.
        var parts = a.Trigger.Split(':');
        if (parts.Length >= 2 && parts[0] == "DeviceGesture"
            && (_profile()?.DeviceGestures?.Any(d => d.Id == parts[1] && d.OnlyWhenLogitechClosed) ?? false)
            && _optionsAgentRunning())
            return;
        try { await _dispatch(a).ConfigureAwait(false); }
        catch (Exception ex) { _diag("warning", $"Action '{a.ActionId}' from {a.Trigger} failed: {ex.Message}"); }
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try { _on = false; await TearDownAsync().ConfigureAwait(false); }
        finally { _gate.Release(); }
    }
}
