using LogiCoolJ.Contracts.Hardware;

namespace LogiCoolJ.Runtime.Hardware;

/// <summary>
/// Stable <see cref="IHardwareService"/> the runtime holds while the underlying service changes (simulator now, direct
/// after the owner closes Options+ and chooses Take over). Forwards events and calls to the active service.
/// </summary>
public sealed class SwitchableHardware : IHardwareService
{
    private readonly object _gate = new();
    private IHardwareService _active;
    public string Mode { get; private set; }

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
    public Task StartAsync(CancellationToken ct) => Active.StartAsync(ct);
    public Task StopAsync(CancellationToken ct) => Active.StopAsync(ct);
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
        lock (_gate) old = _active;
        await old.StopAsync(ct).ConfigureAwait(false);
        Wire(next);
        lock (_gate) { _active = next; Mode = mode; }
        await next.StartAsync(ct).ConfigureAwait(false);
        foreach (var d in next.Devices) DeviceStatusChanged?.Invoke(this, d);
        if (old is IAsyncDisposable ad) await ad.DisposeAsync().ConfigureAwait(false);
    }

    public ValueTask DisposeAsync() => Active.DisposeAsync();
}
