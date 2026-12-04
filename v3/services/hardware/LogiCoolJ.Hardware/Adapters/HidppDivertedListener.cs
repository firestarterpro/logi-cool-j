using LogiCoolJ.Hardware.Hid;
using LogiCoolJ.Hardware.Protocol;

namespace LogiCoolJ.Hardware.Adapters;

/// <summary>
/// Listen-only reader of REPROG_CONTROLS_V4 notifications from Logitech keyboards/mice (LIFT_GESTURE_ASSESSMENT.md Stage A).
/// Opens the device's HID++ collection shared (Options+ keeps its own handle), sends only GET requests to find the feature index,
/// and raises diverted-button (event 0) and raw-XY (event 1) notifications. It never changes device settings. Reconnects by
/// polling while the device is absent or asleep.
/// </summary>
public sealed class HidppDivertedListener : IAsyncDisposable
{
    private const ushort Vendor = 0x046D;
    private readonly IHidProvider _provider;
    private readonly IReadOnlyList<ushort> _productIds;
    private readonly Action<string, string> _diag;
    private readonly TimeSpan _retry;
    private CancellationTokenSource? _cts;
    private Task? _loop;

    public HidppDivertedListener(IHidProvider provider, IReadOnlyList<ushort> productIds, Action<string, string> diag, TimeSpan? retry = null)
    {
        _provider = provider; _productIds = productIds; _diag = diag; _retry = retry ?? TimeSpan.FromSeconds(2);
    }

    /// <summary>(productId, held control ids). Raised on the reader thread.</summary>
    public event Action<ushort, IReadOnlySet<ushort>>? Held;
    /// <summary>(productId, dx, dy). Raised on the reader thread.</summary>
    public event Action<ushort, int, int>? RawXY;
    /// <summary>(productId) when a device's reader stops (unplug, sleep).</summary>
    public event Action<ushort>? Lost;

    public bool Running => _cts != null;

    public void Start()
    {
        if (_cts != null || _productIds.Count == 0) return;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _loop = Task.WhenAll(_productIds.Select(pid => Task.Run(() => RunDeviceAsync(pid, ct))));
    }

    public async Task StopAsync()
    {
        var cts = _cts; _cts = null;
        if (cts == null) return;
        cts.Cancel();
        if (_loop != null) { try { await _loop.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); } catch { } }
        cts.Dispose();
    }

    private async Task RunDeviceAsync(ushort pid, CancellationToken ct)
    {
        var announced = false;
        while (!ct.IsCancellationRequested)
        {
            var info = _provider.Enumerate().FirstOrDefault(i => i.VendorId == Vendor && i.ProductId == pid && i.UsagePage == 0xFF43 && i.OutputReportLength == 20);
            if (info != null)
            {
                try { await ListenAsync(pid, info, ct, () => { if (!announced) { _diag("info", $"Listening to device {pid:X4} gestures (read-only)."); announced = true; } }).ConfigureAwait(false); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
                catch (Exception ex) when (ex is IOException or TimeoutException or HidppException or ObjectDisposedException) { }
                try { Lost?.Invoke(pid); } catch { }
            }
            try { await Task.Delay(_retry, ct).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
        }
    }

    private async Task ListenAsync(ushort pid, HidCollectionInfo info, CancellationToken ct, Action onReady)
    {
        await using var col = _provider.Open(info, HidAccess.ReadWriteShared);
        var client = new HidppClient((r, t) => col.WriteAsync(r, t).AsTask(), info.OutputReportLength);
        byte reprog = 0xFF;
        var readerDone = new TaskCompletionSource();
        var reader = Task.Run(async () =>
        {
            var buf = new byte[Math.Max(64, info.InputReportLength)];
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    var n = await col.ReadAsync(buf, ct).ConfigureAwait(false);
                    if (n < 8 || client.TryHandleReport(buf.AsSpan(0, n))) continue;
                    if (buf[0] != HidppClient.ReportId || buf[2] != reprog) continue;
                    var ev = buf[3] >> 4;
                    try
                    {
                        if (ev == 0) Held?.Invoke(pid, Hidpp.ParseHeldCids(buf.AsSpan(0, n)));
                        else if (ev == 1) RawXY?.Invoke(pid, (short)((buf[4] << 8) | buf[5]), (short)((buf[6] << 8) | buf[7]));
                    }
                    catch { /* a handler failure never stops the reader */ }
                }
            }
            catch (Exception ex) { readerDone.TrySetException(ex); return; }
            readerDone.TrySetResult();
        }, CancellationToken.None);

        var table = await HidppFeatureTable.LoadAsync(client, TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
        if (!table.TryGetIndex(Hidpp.FeatureReprog, out var idx)) throw new IOException("Device has no REPROG_CONTROLS_V4.");
        reprog = idx;
        onReady();
        await readerDone.Task.ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);
}
