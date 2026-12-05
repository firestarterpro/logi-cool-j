using LogiCoolJ.Hardware.Hid;
using LogiCoolJ.Hardware.Protocol;

namespace LogiCoolJ.Hardware.Adapters;

/// <summary>
/// Stage B (LIFT_GESTURE_ASSESSMENT.md): makes sure a gesture control is diverted with raw XY so the device reports the hold and
/// the movement over HID++ (and keeps the pointer still) without Logitech software.
///
/// - If the control is already diverted with raw XY (Options+ "Gestures" assignment), nothing is written.
/// - Otherwise it writes a non-persistent setCidReporting (divert + raw XY) and remembers what it found.
/// - It re-checks every few seconds: non-persistent reporting resets when the device reconnects or wakes.
/// - When deactivated (layer off, kill chord, Hand Back, quit) it writes back exactly what it found, for the controls it changed.
/// If the process is killed, the device returns to its own default on its next reconnect or power cycle (nothing is persistent).
/// Click-only controls (no direction slots, e.g. Lift Forward or the top button) are diverted without raw XY, so the pointer
/// keeps moving while they are held; only gesture controls get raw XY.
/// </summary>
public sealed class ControlClaimService : IAsyncDisposable
{
    private const ushort Vendor = 0x046D;
    private const byte RawXyBit = 0x10, RawXyValid = 0x20;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);
    private readonly IHidProvider _provider;
    private readonly IReadOnlyList<ReleasedControl> _controls;
    private readonly Action<string, string> _diag;
    private readonly TimeSpan _interval;
    private readonly HashSet<ReleasedControl> _withoutRawXy;
    /// <summary>Checked every pass. False = leave the control to its owner (e.g. Options+ is running) and put back anything we changed.</summary>
    private readonly Func<ReleasedControl, bool> _claimNow;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<ushort, Device> _devices = new();
    private CancellationTokenSource? _loop;

    private sealed class Device
    {
        public required IHidCollection Collection { get; init; }
        public required HidppClient Client { get; init; }
        public required CancellationTokenSource ReaderStop { get; init; }
        public byte ReprogIndex { get; set; }
        /// <summary>Reporting found before this service changed a control (only controls it changed).</summary>
        public Dictionary<ushort, CidReporting> Originals { get; } = new();
    }

    /// <param name="withoutRawXy">Controls to divert as plain buttons (no raw XY). All others get divert + raw XY.</param>
    public ControlClaimService(IHidProvider provider, IReadOnlyList<ReleasedControl> controls, Action<string, string> diag, TimeSpan? interval = null,
                               IReadOnlyCollection<ReleasedControl>? withoutRawXy = null, Func<ReleasedControl, bool>? claimNow = null)
    {
        _claimNow = claimNow ?? (_ => true);
        _provider = provider; _controls = controls; _diag = diag; _interval = interval ?? TimeSpan.FromSeconds(3);
        _withoutRawXy = new HashSet<ReleasedControl>(withoutRawXy ?? Array.Empty<ReleasedControl>());
    }

    /// <summary>Times a control was routed again after the device dropped the divert (reconnect or wake). Diagnostics and tests.</summary>
    public int Reapplied { get; private set; }

    public bool Active { get; private set; }
    /// <summary>Controls this service has diverted itself (as opposed to finding them already diverted).</summary>
    public int ClaimedCount { get { lock (_devices) return _devices.Values.Sum(d => d.Originals.Count); } }

    public async Task SetActiveAsync(bool active)
    {
        if (_controls.Count == 0 || active == Active) return;
        Active = active;
        if (active)
        {
            _loop = new CancellationTokenSource();
            var ct = _loop.Token;
            _ = Task.Run(async () =>
            {
                while (!ct.IsCancellationRequested)
                {
                    await CheckAsync().ConfigureAwait(false);
                    try { await Task.Delay(_interval, ct).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
                }
            });
        }
        else
        {
            _loop?.Cancel(); _loop = null;
            await RestoreAllAsync().ConfigureAwait(false);
        }
    }

    /// <summary>One pass over the configured controls. Public for tests.</summary>
    public async Task CheckAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            foreach (var group in _controls.GroupBy(c => c.ProductId))
            {
                var dev = await OpenAsync(group.Key).ConfigureAwait(false);
                if (dev == null) continue;
                try
                {
                    foreach (var c in group)
                    {
                        if (!_claimNow(c))
                        {
                            if (dev.Originals.Remove(c.Cid, out var orig)) await WriteBackAsync(dev, group.Key, c.Cid, orig).ConfigureAwait(false);
                            continue;
                        }
                        var rawXy = !_withoutRawXy.Contains(c);
                        var now = await ReadAsync(dev, c.Cid).ConfigureAwait(false);
                        if ((now.Flags & Hidpp.DivertBit) != 0 && (!rawXy || (now.Flags & RawXyBit) != 0)) continue; // already routed (Options+ or us)
                        var first = !dev.Originals.ContainsKey(c.Cid);
                        if (first) dev.Originals[c.Cid] = now;
                        else Reapplied++; // we set it before and the device dropped it (reconnect or wake)
                        var flags = rawXy ? (byte)(Hidpp.DivertBit | Hidpp.DivertValidBit | RawXyBit | RawXyValid)
                                          : (byte)(Hidpp.DivertBit | Hidpp.DivertValidBit);
                        await dev.Client.RequestAsync(dev.ReprogIndex, Hidpp.ReprogSetCidReporting,
                            Hidpp.SetCidReporting(c.Cid, new CidReporting(flags, 0, 0)), Timeout, CancellationToken.None).ConfigureAwait(false);
                        _diag("info", $"Routed control 0x{c.Cid:X4} on device {group.Key:X4} to Logi Cool J ({(rawXy ? "divert + raw XY" : "divert")}, not persistent{(first ? "" : ", again after a reconnect or wake")}).");
                    }
                }
                catch (Exception ex) when (ex is IOException or TimeoutException or HidppException or ObjectDisposedException)
                {
                    await CloseAsync(group.Key, keepOriginals: true).ConfigureAwait(false);
                }
            }
        }
        finally { _gate.Release(); }
    }

    private async Task RestoreAllAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            foreach (var pid in _controls.Select(c => c.ProductId).Distinct().ToList())
            {
                var pending = _pendingOriginals.TryGetValue(pid, out var p) ? p : null;
                var dev = _devices.TryGetValue(pid, out var d) ? d : pending != null ? await OpenAsync(pid).ConfigureAwait(false) : null;
                if (dev == null) continue;
                if (pending != null) { foreach (var kv in pending) dev.Originals.TryAdd(kv.Key, kv.Value); _pendingOriginals.Remove(pid); }
                foreach (var (cid, original) in dev.Originals) await WriteBackAsync(dev, pid, cid, original).ConfigureAwait(false);
                dev.Originals.Clear();
            }
            foreach (var pid in _devices.Keys.ToList()) await CloseAsync(pid, keepOriginals: false).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    private async Task WriteBackAsync(Device dev, ushort pid, ushort cid, CidReporting original)
    {
        try
        {
            var flags = (byte)((original.Flags & (Hidpp.DivertBit | RawXyBit)) | Hidpp.DivertValidBit | RawXyValid);
            await dev.Client.RequestAsync(dev.ReprogIndex, Hidpp.ReprogSetCidReporting, Hidpp.SetCidReporting(cid, new CidReporting(flags, 0, 0)), Timeout, CancellationToken.None).ConfigureAwait(false);
            _diag("info", $"Returned control 0x{cid:X4} on device {pid:X4} to how it was.");
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or HidppException or ObjectDisposedException)
        {
            _diag("warning", $"Could not return control 0x{cid:X4} on device {pid:X4} ({ex.Message}); it returns to default when the device reconnects or is switched off and on.");
        }
    }

    // Originals survive a reopen after the device dropped (sleep/reconnect), so the restore still knows what was there first.
    private readonly Dictionary<ushort, Dictionary<ushort, CidReporting>> _pendingOriginals = new();

    private async Task<CidReporting> ReadAsync(Device dev, ushort cid) =>
        Hidpp.ParseCidReporting(await dev.Client.RequestAsync(dev.ReprogIndex, Hidpp.ReprogGetCidReporting, Hidpp.GetCidParams(cid), Timeout, CancellationToken.None, echoBytes: 2).ConfigureAwait(false));

    private async Task<Device?> OpenAsync(ushort pid)
    {
        if (_devices.TryGetValue(pid, out var existing)) return existing;
        var info = _provider.Enumerate().FirstOrDefault(i => i.VendorId == Vendor && i.ProductId == pid && i.UsagePage == 0xFF43 && i.OutputReportLength == 20);
        if (info == null) return null;
        IHidCollection col;
        try { col = _provider.Open(info, HidAccess.ReadWriteShared); } catch (IOException) { return null; }
        var client = new HidppClient((r, t) => col.WriteAsync(r, t).AsTask(), info.OutputReportLength);
        var stop = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            var buf = new byte[Math.Max(64, info.InputReportLength)];
            while (!stop.IsCancellationRequested)
            {
                int n;
                try { n = await col.ReadAsync(buf, stop.Token).ConfigureAwait(false); } catch { return; }
                if (n > 0) client.TryHandleReport(buf.AsSpan(0, n));
            }
        });
        var dev = new Device { Collection = col, Client = client, ReaderStop = stop };
        try
        {
            var table = await HidppFeatureTable.LoadAsync(client, Timeout, CancellationToken.None).ConfigureAwait(false);
            if (!table.TryGetIndex(Hidpp.FeatureReprog, out var idx)) { await DisposeDevice(dev).ConfigureAwait(false); return null; }
            dev.ReprogIndex = idx;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or HidppException)
        {
            await DisposeDevice(dev).ConfigureAwait(false);
            return null;
        }
        if (_pendingOriginals.Remove(pid, out var kept)) foreach (var kv in kept) dev.Originals.TryAdd(kv.Key, kv.Value);
        lock (_devices) _devices[pid] = dev;
        return dev;
    }

    private async Task CloseAsync(ushort pid, bool keepOriginals)
    {
        Device? dev;
        lock (_devices) { if (!_devices.Remove(pid, out dev)) return; }
        if (keepOriginals && dev.Originals.Count > 0) _pendingOriginals[pid] = new Dictionary<ushort, CidReporting>(dev.Originals);
        await DisposeDevice(dev).ConfigureAwait(false);
    }

    private static async Task DisposeDevice(Device dev)
    {
        dev.ReaderStop.Cancel();
        try { await dev.Collection.DisposeAsync().ConfigureAwait(false); } catch { }
    }

    public async ValueTask DisposeAsync() => await SetActiveAsync(false).ConfigureAwait(false);
}
