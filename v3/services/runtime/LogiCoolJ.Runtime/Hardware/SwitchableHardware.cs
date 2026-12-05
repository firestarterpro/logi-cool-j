using LogiCoolJ.Contracts.Hardware;

namespace LogiCoolJ.Runtime.Hardware;

/// <summary>
/// Stable <see cref="IHardwareService"/> the runtime holds while the underlying service changes (simulator now, direct
/// after the owner closes Options+ and chooses Take over). Forwards events and calls to the active service.
/// </summary>
public sealed class SwitchableHardware : IHardwareService, IDiscoverableHardware
{
    private readonly object _gate = new();
    private IHardwareService _active;
    public string Mode { get; private set; }
    /// <summary>True after a hand back (StopAsync) until the devices are started again. Mode alone cannot tell "claiming" from "released".</summary>
    public bool Released { get; private set; }
    /// <summary>Host-supplied refusal check run before every (re)start of a non-simulated service: returns a message to refuse, or null.</summary>
    public Func<string?>? StartGuard { get; set; }

    public event EventHandler<DeviceStatus>? DeviceStatusChanged;
    public event EventHandler<RawInputEvent>? RawInput;
    public event EventHandler<GestureEvent>? Gesture;

    public SwitchableHardware(IHardwareService initial, string mode)
    {
        _active = initial; Mode = mode;
        Wire(initial);
    }

    public IHardwareService Active { get { lock (_gate) return _active; } }
    public IHardwareSimulator? Simulator => Active as IHardwareSimulator;
    public IReadOnlyList<DeviceStatus> Devices => Active.Devices;
    public DeviceCapabilities? GetCapabilities(string deviceId) => Active.GetCapabilities(deviceId);
    public async Task StartAsync(CancellationToken ct)
    {
        if (Active is not IHardwareSimulator && StartGuard?.Invoke() is { } refusal) throw new InvalidOperationException(refusal);
        await Active.StartAsync(ct).ConfigureAwait(false);
        Released = false;
    }

    public async Task StopAsync(CancellationToken ct)
    {
        await Active.StopAsync(ct).ConfigureAwait(false);
        Released = true;
    }
    /// <summary>Runs a claim pass now when the active service supports it; otherwise starts it (guarded) like a take-over.</summary>
    public async Task DiscoverNowAsync(CancellationToken ct)
    {
        if (Active is IDiscoverableHardware d) await d.DiscoverNowAsync(ct).ConfigureAwait(false);
        else await StartAsync(ct).ConfigureAwait(false);
        Released = false;
    }

    public HardwareDiscoveryReport DescribeDiscovery(IReadOnlyList<string> logitechProcesses) =>
        Active is IDiscoverableHardware d ? d.DescribeDiscovery(logitechProcesses) : HardwareDiscoveryReport.Empty(logitechProcesses);

    public Task<RenderResult> RenderAsync(RenderBatch batch, CancellationToken ct) => Active.RenderAsync(batch, ct);
    public Task<RenderResult?> RepaintAsync(string deviceId, CancellationToken ct) => Active.RepaintAsync(deviceId, ct);

    private void Wire(IHardwareService s)
    {
        s.DeviceStatusChanged += (_, e) => { if (ReferenceEquals(Active, s)) DeviceStatusChanged?.Invoke(this, e); };
        s.RawInput += (_, e) => { if (ReferenceEquals(Active, s)) RawInput?.Invoke(this, e); };
        s.Gesture += (_, e) => { if (ReferenceEquals(Active, s)) Gesture?.Invoke(this, e); };
    }

    /// <summary>Releases the current service, starts <paramref name="next"/> and announces its devices.</summary>
    public async Task SwitchAsync(IHardwareService next, string mode, CancellationToken ct)
    {
        IHardwareService old;
        if (next is not IHardwareSimulator && StartGuard?.Invoke() is { } refusal) throw new InvalidOperationException(refusal);
        lock (_gate) old = _active;
        await old.StopAsync(ct).ConfigureAwait(false);
        Wire(next);
        lock (_gate) { _active = next; Mode = mode; }
        await next.StartAsync(ct).ConfigureAwait(false);
        Released = false;
        foreach (var d in next.Devices) DeviceStatusChanged?.Invoke(this, d);
        if (old is IAsyncDisposable ad) await ad.DisposeAsync().ConfigureAwait(false);
    }

    public ValueTask DisposeAsync() => Active.DisposeAsync();
}
