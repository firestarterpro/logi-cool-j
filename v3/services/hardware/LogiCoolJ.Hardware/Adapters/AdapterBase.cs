using LogiCoolJ.Contracts.Hardware;
using LogiCoolJ.Hardware.Hid;
using LogiCoolJ.Hardware.Protocol;
using LogiCoolJ.Hardware.Render;
using LogiCoolJ.Hardware.Time;

namespace LogiCoolJ.Hardware.Adapters;

public sealed class HardwareClaimException : Exception
{
    public HardwareClaimException(string message, bool notPresent = false, Exception? inner = null) : base(message, inner) => NotPresent = notPresent;
    /// <summary>True when the device simply is not plugged in or paired (not a fault).</summary>
    public bool NotPresent { get; }
}

public delegate void ReportHandler(ReadOnlySpan<byte> report);

/// <summary>One device on the wire: claims on <see cref="ClaimAsync"/>, restores and releases on <see cref="ReleaseAsync"/>.</summary>
public interface IDeviceAdapter : IAsyncDisposable
{
    DeviceKind Kind { get; }
    string DeviceId { get; }
    IRenderSink? RenderSink { get; }
    int? BatteryPercent { get; }
    bool? Charging { get; }
    /// <summary>Human-readable, path-free summary of what claim did (feature indices found, divert state).</summary>
    string ClaimNotes { get; }
    /// <summary>Human-readable summary of the last release including read-back results.</summary>
    string ReleaseReport { get; }
    event Action<RawInputEvent>? Input;
    /// <summary>Raised once when a read or write shows the device went away.</summary>
    event Action<string>? Lost;
    /// <summary>True once <see cref="Lost"/> was raised, even if nobody was subscribed yet.</summary>
    bool IsLost => false;
    Task ClaimAsync(CancellationToken cancellationToken);
    Task ReleaseAsync(CancellationToken cancellationToken);
    Task RefreshBatteryAsync(CancellationToken cancellationToken);
}

public abstract class AdapterBase : IDeviceAdapter
{
    protected static readonly TimeSpan HidppTimeout = TimeSpan.FromSeconds(2);
    protected static readonly TimeSpan RestoreTimeout = TimeSpan.FromMilliseconds(500);

    protected readonly IHidProvider Provider;
    protected readonly IMonotonicClock Clock;
    private readonly List<(IHidCollection Collection, Task Loop)> _readers = new();
    private CancellationTokenSource? _readCts;
    private long _sequence;
    private int _lostRaised;

    protected AdapterBase(IHidProvider provider, IMonotonicClock clock, string deviceId)
    {
        Provider = provider; Clock = clock; DeviceId = deviceId;
    }

    public abstract DeviceKind Kind { get; }
    public string DeviceId { get; }
    public virtual IRenderSink? RenderSink => null;
    public int? BatteryPercent { get; protected set; }
    public bool? Charging { get; protected set; }
    public string ClaimNotes { get; protected set; } = "";
    public string ReleaseReport { get; protected set; } = "";

    public event Action<RawInputEvent>? Input;
    public event Action<string>? Lost;
    public bool IsLost => Volatile.Read(ref _lostRaised) == 1;

    public abstract Task ClaimAsync(CancellationToken cancellationToken);
    public abstract Task ReleaseAsync(CancellationToken cancellationToken);
    public virtual Task RefreshBatteryAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    protected void Emit(ControlId control, InputKind kind, int delta = 0) =>
        Input?.Invoke(new RawInputEvent(DeviceId, control, kind, Clock.Ticks, delta, Interlocked.Increment(ref _sequence)));

    protected void ResetLost() => Interlocked.Exchange(ref _lostRaised, 0);

    protected void RaiseLost(string reason)
    {
        if (Interlocked.Exchange(ref _lostRaised, 1) == 0) Lost?.Invoke(reason);
    }

    protected void StartReader(IHidCollection collection, ReportHandler handler)
    {
        _readCts ??= new CancellationTokenSource();
        var ct = _readCts.Token;
        var loop = Task.Run(async () =>
        {
            var buffer = new byte[Math.Max(collection.Info.InputReportLength, 20)];
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    var n = await collection.ReadAsync(buffer, ct).ConfigureAwait(false);
                    if (n > 0) handler(buffer.AsSpan(0, n));
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception ex) { RaiseLost(ex.GetType().Name); }
        });
        _readers.Add((collection, loop));
    }

    /// <summary>Cancels every reader, waits for them, then disposes the collections handed to <see cref="StartReader"/>.</summary>
    protected async Task StopReadersAsync()
    {
        var cts = _readCts;
        _readCts = null;
        cts?.Cancel();
        foreach (var (_, loop) in _readers)
        {
            try { await loop.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch { /* best effort */ }
        }
        _readers.Clear();
        cts?.Dispose();
    }

    protected static HidCollectionInfo? Find(IEnumerable<HidCollectionInfo> all, ushort vid, ushort pid, int col) =>
        all.FirstOrDefault(i => i.VendorId == vid && i.ProductId == pid && i.CollectionNumber == col);

    protected static async Task SafeDispose(IHidCollection? c)
    {
        if (c == null) return;
        try { await c.DisposeAsync().ConfigureAwait(false); } catch { /* released */ }
    }

    public virtual async ValueTask DisposeAsync() => await ReleaseAsync(CancellationToken.None).ConfigureAwait(false);

    /// <summary>Snapshot, divert, and later restore + read back for a list of CIDs through feature 0x1B04.</summary>
    protected sealed class CidDivert
    {
        private readonly HidppClient _client;
        private readonly byte _index;
        private readonly List<(ushort Cid, CidReporting Original)> _snapshots = new();
        public CidDivert(HidppClient client, byte index) { _client = client; _index = index; }
        public bool Active => _snapshots.Count > 0;

        public async Task EngageAsync(IEnumerable<ushort> cids, CancellationToken ct)
        {
            foreach (var cid in cids)
            {
                var reply = await _client.RequestAsync(_index, Hidpp.ReprogGetCidReporting, Hidpp.GetCidParams(cid), HidppTimeout, ct, echoBytes: 2).ConfigureAwait(false);
                var original = Hidpp.ParseCidReporting(reply).AsOriginal();
                _snapshots.Add((cid, original)); // before the set: a set that times out may still have taken effect, so restore must try
                await _client.RequestAsync(_index, Hidpp.ReprogSetCidReporting, Hidpp.SetCidReporting(cid, original.Diverted()), HidppTimeout, ct).ConfigureAwait(false);
            }
        }

        /// <summary>Writes the original reporting back and reads it to compare. Returns a one-line report per CID.</summary>
        public async Task<string> RestoreAsync(CancellationToken ct)
        {
            var lines = new List<string>();
            foreach (var (cid, original) in _snapshots)
            {
                string result;
                try
                {
                    await _client.RequestAsync(_index, Hidpp.ReprogSetCidReporting, Hidpp.SetCidReporting(cid, original.ForRestore()), RestoreTimeout, ct).ConfigureAwait(false);
                    try
                    {
                        var back = Hidpp.ParseCidReporting(await _client.RequestAsync(_index, Hidpp.ReprogGetCidReporting, Hidpp.GetCidParams(cid), RestoreTimeout, ct, echoBytes: 2).ConfigureAwait(false));
                        result = back.Remap == original.Remap && (back.Flags & Hidpp.DivertBit) == 0 ? "restored, read-back matches" : "restored, read-back DIFFERS";
                    }
                    catch (Exception) { result = "restored, read-back unavailable"; }
                }
                catch (Exception ex) { result = "restore failed: " + ex.GetType().Name; }
                lines.Add($"cid 0x{cid:X4} {result}");
            }
            _snapshots.Clear();
            return string.Join("; ", lines);
        }
    }
}
