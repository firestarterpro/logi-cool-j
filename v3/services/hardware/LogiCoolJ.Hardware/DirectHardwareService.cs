using LogiCoolJ.Contracts.Hardware;
using LogiCoolJ.Hardware.Adapters;
using LogiCoolJ.Hardware.Gestures;
using LogiCoolJ.Hardware.Hid;
using LogiCoolJ.Hardware.Protocol;
using LogiCoolJ.Hardware.Render;
using LogiCoolJ.Hardware.Time;

namespace LogiCoolJ.Hardware;

/// <summary>
/// Direct Keypad + Dialpad ownership. A discovery loop claims devices when they appear and releases them when they go;
/// per-connection gesture state is cleared on disconnect and the last good LCD frame is repainted after reconnect.
/// Logitech software is only detected and reported (DeviceStatus.Detail), never stopped or reconfigured.
/// Events are raised on reader/ticker threads.
/// </summary>
public sealed class DirectHardwareService : IHardwareService, IDiscoverableHardware
{
    public const string KeypadId = "keypad-1", DialpadId = "dialpad-1";

    private sealed class Slot
    {
        public required DeviceKind Kind;
        public required string Id;
        public required DeviceCapabilities Capabilities;
        public required Func<IDeviceAdapter> Factory;
        public IDeviceAdapter? Adapter;
        public required RenderQueue Queue;
        public required SlotSink Sink;
        public required GestureRecognizer Recognizer;
        public DeviceStatus Status = default!;
        public DateTimeOffset NextAttempt;
        public DateTimeOffset LastBattery;
        /// <summary>Non-sensitive reason of the last failed claim (held by another process, other error); null when none.</summary>
        public string? LastClaimFailure;
        public bool LastClaimHeld;
        public readonly SemaphoreSlim Gate = new(1, 1); // serializes claim and release per slot
    }

    private sealed class SlotSink : IRenderSink
    {
        public IRenderSink? Target;
        public bool IsAvailable => Target?.IsAvailable == true;
        public Task<(RenderOutcome, string?)> ExecuteAsync(RenderCommand command, CancellationToken ct) =>
            Target is { } t ? t.ExecuteAsync(command, ct) : Task.FromResult<(RenderOutcome, string?)>((RenderOutcome.DeviceUnavailable, "Device not claimed."));
    }

    private readonly IHidProvider _provider;
    private readonly IMonotonicClock _clock;
    private readonly TimeSpan _discoveryInterval;
    private readonly Func<IReadOnlyList<string>> _processProbe;
    private readonly Action<string>? _diagnostics;
    private volatile bool _allowClaimWhileLogitech;

    /// <summary>
    /// False (default): discovery never claims a device while Logitech software runs (replug / Bluetooth return included).
    /// The host sets it true only for an explicit --direct or Take over; it may be changed while running.
    /// </summary>
    public bool AllowClaimWhileLogitech { get => _allowClaimWhileLogitech; set => _allowClaimWhileLogitech = value; }
    private readonly List<Slot> _slots = new();
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private CancellationTokenSource? _cts;
    private Task? _discoveryLoop, _tickLoop;

    public DirectHardwareService(
        IHidProvider? provider = null, IMonotonicClock? clock = null, GestureOptions? gestureOptions = null,
        IJpegEncoder? jpeg = null, TimeSpan? discoveryInterval = null, Func<IReadOnlyList<string>>? processProbe = null,
        Action<string>? diagnostics = null, bool allowClaimWhileLogitech = false)
    {
        _allowClaimWhileLogitech = allowClaimWhileLogitech;
        provider ??= new WindowsHidProvider();
        _provider = provider;
        _clock = clock ?? SystemClock.Instance;
        _discoveryInterval = discoveryInterval ?? TimeSpan.FromSeconds(2);
        _processProbe = processProbe ?? LogitechProcessDetector.Running;
        _diagnostics = diagnostics;
        var options = gestureOptions ?? GestureOptions.Default;
        jpeg ??= new GdiJpegEncoder();

        AddSlot(DeviceKind.Keypad, KeypadId, KeypadAdapter.Capabilities, () => new KeypadAdapter(provider, _clock, jpeg, KeypadId), options);
        AddSlot(DeviceKind.Dialpad, DialpadId, DialpadAdapter.Capabilities, () => new DialpadAdapter(provider, _clock, DialpadId), options);
    }

    private void AddSlot(DeviceKind kind, string id, DeviceCapabilities caps, Func<IDeviceAdapter> factory, GestureOptions options)
    {
        var sink = new SlotSink();
        Slot? slot = null;
        var recognizer = new GestureRecognizer(id, options, _clock.Frequency, e => Gesture?.Invoke(this, e));
        slot = new Slot
        {
            Kind = kind, Id = id, Capabilities = caps, Factory = factory, Sink = sink, Recognizer = recognizer,
            Queue = new RenderQueue(id, sink, _clock),
        };
        slot.Status = NewStatus(slot, ConnectionState.Absent, null, null, null);
        _slots.Add(slot);
    }

    public event EventHandler<DeviceStatus>? DeviceStatusChanged;
    public event EventHandler<RawInputEvent>? RawInput;
    public event EventHandler<GestureEvent>? Gesture;

    public IReadOnlyList<DeviceStatus> Devices =>
        _slots.Select(s => Volatile.Read(ref s.Status)).Where(s => s.State != ConnectionState.Absent).ToList();

    public DeviceCapabilities? GetCapabilities(string deviceId) => _slots.FirstOrDefault(s => s.Id == deviceId)?.Capabilities;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await _lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_cts != null) return;
            _cts = new CancellationTokenSource();
            foreach (var s in _slots) s.Queue.Resume();
            await DiscoverOnce(_cts.Token).ConfigureAwait(false);
            _discoveryLoop = Task.Run(() => DiscoveryLoop(_cts.Token));
            _tickLoop = Task.Run(() => TickLoop(_cts.Token));
        }
        finally { _lifecycle.Release(); }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _lifecycle.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            var cts = _cts;
            if (cts == null) return;
            _cts = null;
            cts.Cancel();
            foreach (var loop in new[] { _discoveryLoop, _tickLoop })
                if (loop != null) { try { await loop.ConfigureAwait(false); } catch (OperationCanceledException) { } }
            _discoveryLoop = _tickLoop = null;
            foreach (var s in _slots)
            {
                s.Queue.Stop("Hardware service stopped.");
                s.Sink.Target = null;
                var adapter = s.Adapter;
                s.Adapter = null;
                string? report = null;
                if (adapter != null)
                {
                    adapter.Input -= OnAdapterInput;
                    try { await adapter.ReleaseAsync(CancellationToken.None).ConfigureAwait(false); report = adapter.ReleaseReport; }
                    catch (Exception ex) { report = "release error: " + ex.GetType().Name; }
                    try { await adapter.DisposeAsync().ConfigureAwait(false); } catch { }
                }
                s.Recognizer.Reset(_clock.Ticks);
                if (s.Status.State != ConnectionState.Absent) SetStatus(s, ConnectionState.Released, null, null, report);
            }
            cts.Dispose();
        }
        finally { _lifecycle.Release(); }
    }

    public Task<RenderResult> RenderAsync(RenderBatch batch, CancellationToken cancellationToken)
    {
        var slot = _slots.FirstOrDefault(s => s.Id == batch.DeviceId);
        if (slot == null)
            return Task.FromResult(new RenderResult(batch.DeviceId, batch.Generation, RenderOutcome.Failed, 0, TimeSpan.Zero, "Unknown device id."));
        if (slot.Kind != DeviceKind.Keypad)
            return Task.FromResult(new RenderResult(batch.DeviceId, batch.Generation, RenderOutcome.Failed, 0, TimeSpan.Zero, "This device has no display."));
        return slot.Queue.EnqueueAsync(batch, cancellationToken);
    }

    public Task<RenderResult?> RepaintAsync(string deviceId, CancellationToken cancellationToken)
    {
        var slot = _slots.FirstOrDefault(s => s.Id == deviceId && s.Kind == DeviceKind.Keypad);
        return slot == null ? Task.FromResult<RenderResult?>(null) : slot.Queue.RepaintAsync(cancellationToken);
    }

    public async ValueTask DisposeAsync() => await StopAsync(CancellationToken.None).ConfigureAwait(false);

    // ---- on-demand discovery (Take over) ----

    /// <summary>
    /// Runs one discovery/claim pass now, under the lifecycle lock when the service is started; starts the service otherwise.
    /// Slots in a retry back-off are tried immediately. No retries: one pass.
    /// </summary>
    public async Task DiscoverNowAsync(CancellationToken cancellationToken)
    {
        await _lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        bool started;
        try
        {
            started = _cts != null;
            if (started)
            {
                foreach (var s in _slots) if (s.Adapter == null && s.NextAttempt != DateTimeOffset.MaxValue) s.NextAttempt = DateTimeOffset.MinValue;
                await DiscoverOnce(_cts!.Token).ConfigureAwait(false);
            }
        }
        finally { _lifecycle.Release(); }
        if (!started) await StartAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Read-only report: Logitech HID interfaces, which adapter matched, rejections with reasons, slot states. No device paths or serials.</summary>
    public HardwareDiscoveryReport DescribeDiscovery(IReadOnlyList<string> logitechProcesses)
    {
        var discovered = new List<HidInterfaceReport>();
        var matched = new List<HidInterfaceReport>();
        var rejected = new List<HidRejectionReport>();
        IReadOnlyList<HidCollectionInfo> all;
        try { all = _provider.Enumerate(); }
        catch (Exception ex) { all = Array.Empty<HidCollectionInfo>(); rejected.Add(new(null, null, null, null, "HID enumeration failed: " + ex.GetType().Name)); }
        var logi = all.Where(i => i.VendorId == KeypadProtocol.VendorId).ToList();

        var keypad = logi.Where(i => i.ProductId == KeypadProtocol.ProductId).ToList();
        var dialpad = logi.Where(i => i.ProductId == DialpadProtocol.ProductId).ToList();
        var ksel = KeypadAdapter.Select(keypad);
        var keypadOk = !ksel.NotPresent && ksel.Problem == null;
        var dsel = DialpadAdapter.SelectCollection(dialpad);

        foreach (var i in logi)
        {
            string role; string? adapter = null; string? reject = null;
            if (i.ProductId == KeypadProtocol.ProductId)
            {
                adapter = "keypad";
                role = i.CollectionNumber switch { 1 => "keypad.col01-hidpp", 2 => "keypad.col02-keys", 3 => "keypad.col03-lcd", _ => "keypad.other" };
                if (i.CollectionNumber is < 1 or > 3) reject = "wrong collection (not Col01 to Col03)";
                else if (!keypadOk) reject = ksel.Problem;
            }
            else if (i.ProductId == DialpadProtocol.ProductId)
            {
                adapter = "dialpad";
                var isSel = ReferenceEquals(i, dsel);
                role = isSel ? "dialpad.hidpp" : "dialpad.other";
                if (!isSel) reject = "wrong collection (not the HID++ vendor collection)";
            }
            else { role = "other"; reject = "not a Creative Console PID"; }

            var rep = new HidInterfaceReport(Pid(i), Usage(i), i.CollectionNumber, role);
            discovered.Add(rep);
            if (reject == null) matched.Add(rep); // the role prefix names the adapter
            else rejected.Add(new(adapter, rep.Pid, rep.Usage, rep.Collection, reject));
        }

        var slots = new List<SlotReport>();
        var claimed = 0;
        var held = false;
        foreach (var s in _slots)
        {
            var st = Volatile.Read(ref s.Status);
            if (st.State == ConnectionState.Claimed) claimed++;
            slots.Add(new SlotReport(s.Id, s.Kind.ToString().ToLowerInvariant(), st.State.ToString().ToLowerInvariant(), st.Detail));
            if (s.LastClaimFailure != null)
            {
                held |= s.LastClaimHeld;
                rejected.Add(new(s.Kind.ToString().ToLowerInvariant(), null, null, null, s.LastClaimFailure));
            }
        }
        return new HardwareDiscoveryReport(logitechProcesses, discovered, matched, rejected, slots, claimed, logitechProcesses.Count > 0 || held);
    }

    private static string Pid(HidCollectionInfo i) => i.ProductId.ToString("X4");
    private static string Usage(HidCollectionInfo i) => i.UsagePage.ToString("X4") + ":" + i.Usage.ToString("X4");

    // ---- discovery ----

    private async Task DiscoveryLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await _clock.DelayAsync(_discoveryInterval, ct).ConfigureAwait(false); await DiscoverOnce(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { _diagnostics?.Invoke("discovery pass failed: " + ex.GetType().Name); }
        }
    }

    private async Task TickLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await _clock.DelayAsync(TimeSpan.FromMilliseconds(10), ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            var now = _clock.Ticks;
            foreach (var s in _slots) if (s.Adapter != null) s.Recognizer.Tick(now);
        }
    }

    private async Task DiscoverOnce(CancellationToken ct)
    {
        var logitech = _processProbe();
        var note = logitech.Count == 0 ? null : "Logitech software running: " + string.Join(", ", logitech);
        foreach (var s in _slots)
        {
            ct.ThrowIfCancellationRequested();
            if (s.Adapter != null)
            {
                if (_clock.Frequency > 0 && DateTimeOffset.UtcNow - s.LastBattery > TimeSpan.FromMinutes(1))
                {
                    s.LastBattery = DateTimeOffset.UtcNow;
                    try { await s.Adapter.RefreshBatteryAsync(ct).ConfigureAwait(false); }
                    catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                    { _diagnostics?.Invoke("battery refresh failed: " + ex.GetType().Name); } // never abort the pass for the other slot
                    SetStatus(s, ConnectionState.Claimed, s.Adapter.BatteryPercent, s.Adapter.Charging, Join(s.Adapter.ClaimNotes, note));
                }
                continue;
            }
            if (DateTimeOffset.UtcNow < s.NextAttempt) continue;
            if (logitech.Count > 0 && !_allowClaimWhileLogitech)
            {
                if (s.Status.State is not ConnectionState.Absent)
                    SetStatus(s, ConnectionState.Released, null, null, note + " (not claiming without take-over)");
                continue;
            }
            if (!await s.Gate.WaitAsync(0, ct).ConfigureAwait(false)) continue; // a claim or release is already running
            try { await TryClaim(s, note, ct).ConfigureAwait(false); }
            finally { s.Gate.Release(); }
        }
    }

    private static string? Join(string? a, string? b) =>
        string.IsNullOrEmpty(a) ? b : string.IsNullOrEmpty(b) ? a : a + " | " + b;

    private async Task TryClaim(Slot s, string? note, CancellationToken ct)
    {
        var adapter = s.Factory();
        try
        {
            await adapter.ClaimAsync(ct).ConfigureAwait(false);
        }
        catch (HardwareClaimException ex) when (ex.NotPresent)
        {
            await adapter.DisposeAsync().ConfigureAwait(false);
            s.LastClaimFailure = null; s.LastClaimHeld = false;
            if (s.Status.State is ConnectionState.Faulted or ConnectionState.Connecting) SetStatus(s, ConnectionState.Absent, null, null, null);
            return;
        }
        catch (OperationCanceledException) { await adapter.DisposeAsync().ConfigureAwait(false); throw; }
        catch (Exception ex)
        {
            try { await adapter.DisposeAsync().ConfigureAwait(false); } catch { }
            s.NextAttempt = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(5);
            s.LastClaimHeld = ex.InnerException is IOException or UnauthorizedAccessException;
            s.LastClaimFailure = s.LastClaimHeld ? "already open/held by another process (sharing violation or access denied)" : "claim failed: " + ex.GetType().Name;
            SetStatus(s, ConnectionState.Faulted, null, null, Join(ex.Message, note));
            return;
        }

        s.LastClaimFailure = null; s.LastClaimHeld = false;
        s.Recognizer.Reset(_clock.Ticks); // fresh per-connection gesture state
        s.Adapter = adapter;
        s.LastBattery = DateTimeOffset.UtcNow;
        adapter.Input += OnAdapterInput;
        adapter.Lost += reason => _ = OnLost(s, adapter, reason);
        s.Sink.Target = adapter.RenderSink;
        if (adapter.IsLost) _ = OnLost(s, adapter, "lost during claim"); // Lost fired before we subscribed; it waits for the gate
        SetStatus(s, ConnectionState.Claimed, adapter.BatteryPercent, adapter.Charging, Join(adapter.ClaimNotes, note));
        if (s.Kind == DeviceKind.Keypad) _ = s.Queue.RepaintAsync(CancellationToken.None); // repaint last good frame after (re)connect
    }

    private async Task OnLost(Slot s, IDeviceAdapter adapter, string reason)
    {
        await s.Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!ReferenceEquals(s.Adapter, adapter)) return;
            s.Adapter = null;
            s.Sink.Target = null;
            s.NextAttempt = DateTimeOffset.MaxValue; // no re-claim while the old adapter is still releasing (gate also blocks it)
            adapter.Input -= OnAdapterInput;
            s.Recognizer.Reset(_clock.Ticks);
            try { await adapter.ReleaseAsync(CancellationToken.None).ConfigureAwait(false); } catch { }
            try { await adapter.DisposeAsync().ConfigureAwait(false); } catch { }
            s.NextAttempt = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(1);
            SetStatus(s, ConnectionState.Absent, null, null, "Lost: " + reason);
        }
        finally { s.Gate.Release(); }
    }

    private void OnAdapterInput(RawInputEvent e)
    {
        RawInput?.Invoke(this, e);
        var slot = _slots.FirstOrDefault(s => s.Id == e.DeviceId);
        slot?.Recognizer.OnInput(e);
    }

    private DeviceStatus NewStatus(Slot s, ConnectionState state, int? battery, bool? charging, string? detail) =>
        new(new DeviceIdentity(s.Id, s.Kind, s.Kind == DeviceKind.Keypad ? "USB HID" : "Bluetooth HID++",
                s.Kind == DeviceKind.Keypad ? "MX Creative Keypad" : "MX Creative Dialpad"),
            state, battery, charging, DateTimeOffset.UtcNow, detail);

    private void SetStatus(Slot s, ConnectionState state, int? battery, bool? charging, string? detail)
    {
        var next = NewStatus(s, state, battery, charging, detail);
        var prev = s.Status;
        Volatile.Write(ref s.Status, next);
        if (prev.State != next.State || prev.BatteryPercent != next.BatteryPercent || prev.Charging != next.Charging || prev.Detail != next.Detail)
            DeviceStatusChanged?.Invoke(this, next);
    }
}
