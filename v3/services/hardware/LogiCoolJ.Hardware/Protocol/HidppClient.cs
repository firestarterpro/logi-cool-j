namespace LogiCoolJ.Hardware.Protocol;

/// <summary>Raised for a HID++ 2.0 error reply (0xFF, feature index, function/sw byte, error code).</summary>
public sealed class HidppException : Exception
{
    public HidppException(byte featureIndex, byte errorCode)
        : base($"HID++ error 0x{errorCode:X2} for feature index 0x{featureIndex:X2}.") { FeatureIndex = featureIndex; ErrorCode = errorCode; }
    public byte FeatureIndex { get; }
    public byte ErrorCode { get; }
}

/// <summary>
/// HID++ 2.0 request/response over a long (0x11) report with device index 0xFF, software id 0x0B (as the probes).
/// The adapter's reader loop passes every inbound report to <see cref="TryHandleReport"/>; reports that answer the
/// in-flight request complete it, everything else is left for the input decoder.
/// </summary>
public sealed class HidppClient
{
    public const byte ReportId = 0x11, DeviceIndex = 0xFF, SoftwareId = 0x0B;
    public const int MaxParams = 16;

    private readonly Func<byte[], CancellationToken, Task> _write;
    private readonly int _outputLength;
    private readonly SemaphoreSlim _one = new(1, 1);
    private readonly object _gate = new();
    private (byte Feature, byte FnSw, byte[] Echo, TaskCompletionSource<byte[]> Tcs)? _inflight;

    public HidppClient(Func<byte[], CancellationToken, Task> write, int outputReportLength = 20)
    {
        _write = write;
        _outputLength = Math.Max(20, outputReportLength);
    }

    public static byte[] BuildRequest(byte featureIndex, int function, ReadOnlySpan<byte> parameters, int length = 20)
    {
        if (parameters.Length > MaxParams) throw new ArgumentException("Too many parameters.", nameof(parameters));
        var req = new byte[Math.Max(20, length)];
        req[0] = ReportId; req[1] = DeviceIndex; req[2] = featureIndex;
        req[3] = (byte)(((function & 0x0F) << 4) | SoftwareId);
        parameters.CopyTo(req.AsSpan(4));
        return req;
    }

    /// <summary>Sends a request and returns the reply parameters (bytes from offset 4).</summary>
    /// <param name="echoBytes">Number of leading request parameter bytes the reply must echo (e.g. 2 for a CID). A late reply to an earlier
    /// request with different parameters is then ignored instead of completing this one.</param>
    public async Task<byte[]> RequestAsync(byte featureIndex, int function, byte[]? parameters, TimeSpan timeout, CancellationToken ct, int echoBytes = 0)
    {
        await _one.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var req = BuildRequest(featureIndex, function, parameters ?? Array.Empty<byte>(), _outputLength);
            var tcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            var echo = echoBytes > 0 && parameters != null ? parameters.AsSpan(0, Math.Min(echoBytes, parameters.Length)).ToArray() : Array.Empty<byte>();
            lock (_gate) _inflight = (featureIndex, req[3], echo, tcs);
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(timeout);
                try { await _write(req, cts.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    throw new TimeoutException($"HID++ write timeout for feature index 0x{featureIndex:X2} function {function}.");
                }
                using var reg = cts.Token.Register(() => tcs.TrySetCanceled(cts.Token));
                try { return await tcs.Task.ConfigureAwait(false); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    throw new TimeoutException($"HID++ timeout for feature index 0x{featureIndex:X2} function {function}.");
                }
            }
            finally { lock (_gate) _inflight = null; }
        }
        finally { _one.Release(); }
    }

    /// <summary>True when the report answered the in-flight request (reply or error) and was consumed.</summary>
    public bool TryHandleReport(ReadOnlySpan<byte> report)
    {
        if (report.Length < 6 || report[0] != ReportId || report[1] != DeviceIndex) return false;
        (byte Feature, byte FnSw, byte[] Echo, TaskCompletionSource<byte[]> Tcs)? pending;
        lock (_gate) pending = _inflight;
        if (pending is not { } p) return false;
        if (report[2] == p.Feature && report[3] == p.FnSw)
        {
            if (p.Echo.Length > 0 && (report.Length < 4 + p.Echo.Length || !report.Slice(4, p.Echo.Length).SequenceEqual(p.Echo)))
                return true; // stale reply for an earlier request: consume, do not complete this one
            p.Tcs.TrySetResult(report[4..].ToArray());
            return true;
        }
        if (report[2] == 0xFF && report[3] == p.Feature && report[4] == p.FnSw)
        {
            p.Tcs.TrySetException(new HidppException(p.Feature, report[5]));
            return true;
        }
        return false;
    }
}

/// <summary>Resolves HID++ 2.0 feature ids to indices by enumerating the FeatureSet (0x0001), as the Phase 4 probes did.</summary>
public sealed class HidppFeatureTable
{
    public const ushort FeatureSetId = 0x0001;
    private readonly Dictionary<ushort, byte> _byId = new();

    public IReadOnlyDictionary<ushort, byte> Features => _byId;

    public bool TryGetIndex(ushort featureId, out byte index) => _byId.TryGetValue(featureId, out index);

    public static async Task<HidppFeatureTable> LoadAsync(HidppClient client, TimeSpan timeout, CancellationToken ct)
    {
        var table = new HidppFeatureTable();
        // IRoot (index 0) function 0: GetFeature(id) -> index. The probes asked it for FeatureSet 0x0001.
        var root = await client.RequestAsync(0x00, 0, new byte[] { 0x00, 0x01, 0x00 }, timeout, ct).ConfigureAwait(false);
        var featureSetIndex = root[0];
        if (featureSetIndex == 0) return table;
        var count = (await client.RequestAsync(featureSetIndex, 0, null, timeout, ct).ConfigureAwait(false))[0];
        table._byId[0x0000] = 0;
        // Feature indices run 1..count (index 0 is IRoot, which is not counted).
        for (var i = 1; i <= count; i++)
        {
            var answer = await client.RequestAsync(featureSetIndex, 1, new[] { (byte)i }, timeout, ct).ConfigureAwait(false);
            table._byId[(ushort)((answer[0] << 8) | answer[1])] = (byte)i;
        }
        return table;
    }
}
