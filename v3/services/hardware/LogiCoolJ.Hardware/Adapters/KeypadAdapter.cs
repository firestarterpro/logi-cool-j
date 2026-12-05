using LogiCoolJ.Contracts.Hardware;
using LogiCoolJ.Hardware.Hid;
using LogiCoolJ.Hardware.Protocol;
using LogiCoolJ.Hardware.Render;
using LogiCoolJ.Hardware.Time;

namespace LogiCoolJ.Hardware.Adapters;

/// <summary>Waits for the Col02 commit acknowledgement of the last LCD frame; stale acknowledgements are discarded by <see cref="Reset"/>.</summary>
public sealed class CommitAckWaiter
{
    private TaskCompletionSource _tcs = New();
    private static TaskCompletionSource New() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    public void Reset() => Interlocked.Exchange(ref _tcs, New());
    public void Signal() => Volatile.Read(ref _tcs).TrySetResult();

    /// <summary>True when the acknowledgement arrived inside the timeout.</summary>
    public async Task<bool> WaitAsync(TimeSpan timeout, IMonotonicClock clock, CancellationToken ct)
    {
        var tcs = Volatile.Read(ref _tcs);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var delay = clock.DelayAsync(timeout, cts.Token);
        var winner = await Task.WhenAny(tcs.Task, delay).ConfigureAwait(false);
        cts.Cancel();
        if (winner == tcs.Task) return true;
        ct.ThrowIfCancellationRequested();
        return false;
    }
}

/// <summary>MX Creative Keypad over Win32 HID: Col01 (HID++/page keys), Col02 (keys + ACK), Col03 (LCD).</summary>
public sealed class KeypadAdapter : AdapterBase, IRenderSink
{
    /// <summary>True when the LCD collection was opened shared (keep-options mode fallback).</summary>
    public bool LcdShared { get; private set; }

    public static readonly TimeSpan DefaultAckTimeout = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan WriteTimeout = TimeSpan.FromMilliseconds(2500);
    public const int DefaultJpegQuality = 70; // probes: q65-75 gives ~82 fps single tile, ~69 fps full canvas at ~4.3 KB
    /// <summary>Largest JPEG the probes proved the device accepts and acknowledges (8 parts); larger frames are re-encoded at lower quality.</summary>
    public const int MaxProvenJpegBytes = 30_938;

    private readonly IJpegEncoder _jpeg;
    private readonly TimeSpan _ackTimeout;
    private readonly CanvasCompositor _compositor = new();
    private readonly CommitAckWaiter _ack = new();
    private readonly HeldSetTracker<int> _lcd = new();
    private readonly HeldSetTracker<ushort> _pages = new();
    private IHidCollection? _col1, _col2, _col3;
    private HidppClient? _hidpp;
    private byte? _reprogIndex, _brightnessIndex;
    private CidDivert? _divert;
    private int? _brightnessOriginal;
    private bool _brightnessChanged;
    private bool _claimed;

    public KeypadAdapter(IHidProvider provider, IMonotonicClock clock, IJpegEncoder? jpeg = null, string deviceId = "keypad-1", TimeSpan? ackTimeout = null)
        : base(provider, clock, deviceId)
    {
        _jpeg = jpeg ?? new GdiJpegEncoder();
        _ackTimeout = ackTimeout ?? DefaultAckTimeout;
    }

    public override DeviceKind Kind => DeviceKind.Keypad;
    public override IRenderSink? RenderSink => this;
    public bool IsAvailable => _claimed;
    public int? BrightnessRead => _brightnessOriginal;

    public static DeviceCapabilities Capabilities { get; } = new(
        DeviceKind.Keypad, KeypadGeometry.Columns, KeypadGeometry.Rows, KeypadGeometry.TileSize, KeypadGeometry.TileSize,
        KeypadGeometry.CanvasSize, KeypadGeometry.CanvasSize, SupportsBrightness: true, BrightnessMin: 10, BrightnessMax: 100,
        SupportsEdgeGlow: true, SupportsRegionRender: true, ReportsBattery: false,
        Controls: Enumerable.Range(0, 9).Select(i => new ControlId(ControlKind.LcdKey, i))
            .Concat(new[] { new ControlId(ControlKind.PageKey, 0), new ControlId(ControlKind.PageKey, 1) }).ToList());

    /// <summary>Collection selection and validation shared by ClaimAsync and the discovery report (one matcher).</summary>
    public readonly record struct Selection(HidCollectionInfo? Col1, HidCollectionInfo? Col2, HidCollectionInfo? Col3, bool NotPresent, string? Problem);

    public static Selection Select(IEnumerable<HidCollectionInfo> all)
    {
        var list = all as IReadOnlyList<HidCollectionInfo> ?? all.ToList();
        var i1 = Find(list, KeypadProtocol.VendorId, KeypadProtocol.ProductId, 1);
        var i2 = Find(list, KeypadProtocol.VendorId, KeypadProtocol.ProductId, 2);
        var i3 = Find(list, KeypadProtocol.VendorId, KeypadProtocol.ProductId, 3);
        if (i1 == null && i2 == null && i3 == null) return new(null, null, null, true, "Keypad not present.");
        if (i1 == null || i2 == null || i3 == null) return new(i1, i2, i3, false, "Keypad is missing a vendor collection.");
        if (i1.UsagePage != KeypadProtocol.VendorUsagePage || i1.Usage != KeypadProtocol.Col01Usage
            || i2.UsagePage != KeypadProtocol.VendorUsagePage || i2.Usage != KeypadProtocol.Col02Usage
            || i3.UsagePage != KeypadProtocol.VendorUsagePage || i3.Usage != KeypadProtocol.Col03Usage
            || i3.OutputReportLength != KeypadProtocol.Col03OutputBytes)
            return new(i1, i2, i3, false, "Keypad collections do not match the expected usages.");
        return new(i1, i2, i3, false, null);
    }

    public override async Task ClaimAsync(CancellationToken ct)
    {
        if (_claimed) return;
        var sel = Select(Provider.Enumerate());
        if (sel.NotPresent) throw new HardwareClaimException("Keypad not present.", notPresent: true);
        if (sel.Problem != null) throw new HardwareClaimException(sel.Problem);
        var i1 = sel.Col1!; var i3 = sel.Col3!; var i2 = sel.Col2!;

        ResetLost();
        LcdShared = false;
        try
        {
            try
            {
                try { _col3 = Provider.Open(i3, HidAccess.WriteExclusive); }
                catch (IOException) when (LogitechProcessDetector.KeepOptionsMode)
                {
                    // keep-options mode: another process (the Options+ agent) keeps a handle on the LCD collection.
                    // Fall back to a shared write handle; the Logi Plugin Service, which paints the LCD, must be stopped.
                    _col3 = Provider.Open(i3, HidAccess.WriteShared);
                    LcdShared = true;
                }
                _col1 = Provider.Open(i1, HidAccess.ReadWriteShared);
                _col2 = Provider.Open(i2, HidAccess.ReadShared);
            }
            catch (IOException ex)
            {
                throw new HardwareClaimException("Could not open the Keypad exclusively (is Logitech software holding it?): " + ex.Message, inner: ex);
            }
            var writer = _col1;
            _hidpp = new HidppClient((r, t) => writer.WriteAsync(r, t).AsTask(), i1.OutputReportLength);
            StartReader(_col1, OnCol01);
            StartReader(_col2, OnCol02);

            var notes = new List<string>();
            var features = await HidppFeatureTable.LoadAsync(_hidpp, HidppTimeout, ct).ConfigureAwait(false);
            if (features.TryGetIndex(Hidpp.FeatureReprog, out var reprog))
            {
                _reprogIndex = reprog;
                _divert = new CidDivert(_hidpp, reprog);
                await _divert.EngageAsync(KeypadProtocol.PageKeyCids, ct).ConfigureAwait(false);
                notes.Add("page keys diverted");
            }
            else notes.Add("REPROG 0x1B04 not found: page keys not diverted");

            if (features.TryGetIndex(Hidpp.FeatureBrightness, out var bright))
            {
                _brightnessIndex = bright;
                try
                {
                    // Getter is NOT proven by the probes; treat any odd answer as "unknown".
                    var reply = await _hidpp.RequestAsync(bright, Hidpp.BrightnessGet, null, RestoreTimeout, ct).ConfigureAwait(false);
                    if (reply[0] is >= 10 and <= 100) _brightnessOriginal = reply[0];
                }
                catch (Exception ex) when (ex is TimeoutException or HidppException) { }
                notes.Add(_brightnessOriginal is { } b ? $"brightness {b} read" : "brightness present, level not readable");
            }
            else notes.Add("brightness 0x8040 not found");

            if (LcdShared) notes.Add("LCD opened shared (keep-options)"); ClaimNotes = string.Join("; ", notes);
            _claimed = true;
        }
        catch
        {
            // Undo whatever was already engaged (divert, encoders) before closing handles; ReleaseAsync is bounded by the restore timeouts.
            try { await ReleaseAsync(CancellationToken.None).ConfigureAwait(false); } catch { /* best effort */ }
            await TearDownAsync().ConfigureAwait(false);
            throw;
        }
    }

    public override async Task ReleaseAsync(CancellationToken ct)
    {
        if (_col1 == null && _col2 == null && _col3 == null) return;
        _claimed = false;
        var report = new List<string>();
        // Restore reporting while the Col01 reader still runs (replies arrive through it).
        if (_hidpp != null && _divert is { Active: true } && _col1 != null)
        {
            try { report.Add(await _divert.RestoreAsync(ct).ConfigureAwait(false)); }
            catch (Exception ex) { report.Add("page-key restore failed: " + ex.GetType().Name); }
        }
        if (_hidpp != null && _brightnessIndex is { } bi && _brightnessChanged)
        {
            var level = _brightnessOriginal ?? 100;
            try
            {
                await _hidpp.RequestAsync(bi, Hidpp.BrightnessSet, Hidpp.BrightnessParams(level), RestoreTimeout, ct).ConfigureAwait(false);
                report.Add($"brightness restored to {level}{(_brightnessOriginal == null ? " (assumed default)" : "")}");
            }
            catch (Exception ex) { report.Add("brightness restore failed: " + ex.GetType().Name); }
        }
        await TearDownAsync().ConfigureAwait(false);
        ReleaseReport = report.Count == 0 ? "released" : "released; " + string.Join("; ", report);
    }

    private async Task TearDownAsync()
    {
        await StopReadersAsync().ConfigureAwait(false);
        await SafeDispose(_col1).ConfigureAwait(false);
        await SafeDispose(_col2).ConfigureAwait(false);
        await SafeDispose(_col3).ConfigureAwait(false);
        _col1 = _col2 = _col3 = null;
        _hidpp = null; _divert = null; _reprogIndex = _brightnessIndex = null;
        _lcd.Clear(); _pages.Clear();
        _brightnessChanged = false;
        _claimed = false;
    }

    private void OnCol01(ReadOnlySpan<byte> report)
    {
        if (_hidpp?.TryHandleReport(report) == true) return;
        if (_reprogIndex is not { } idx) return;
        var held = KeypadProtocol.ParsePageKeys(report, idx);
        if (held == null) return;
        var (down, up) = _pages.Update(held);
        foreach (var cid in down) Emit(KeypadProtocol.PageKey(cid), InputKind.Down);
        foreach (var cid in up) Emit(KeypadProtocol.PageKey(cid), InputKind.Up);
    }

    private void OnCol02(ReadOnlySpan<byte> report)
    {
        if (LcdPacketBuilder.IsCommitAck(report)) { _ack.Signal(); return; }
        var keys = KeypadProtocol.ParseLcdKeys(report);
        if (keys == null) return;
        var (down, up) = _lcd.Update(keys);
        foreach (var k in down.OrderBy(k => k)) Emit(new ControlId(ControlKind.LcdKey, k), InputKind.Down);
        foreach (var k in up.OrderBy(k => k)) Emit(new ControlId(ControlKind.LcdKey, k), InputKind.Up);
    }

    // ---- IRenderSink ----

    public async Task<(RenderOutcome Outcome, string? Detail)> ExecuteAsync(RenderCommand command, CancellationToken ct)
    {
        if (!_claimed || _col3 == null) return (RenderOutcome.DeviceUnavailable, "Keypad not claimed.");
        try
        {
            if (command is BrightnessSet b) return await SetBrightnessAsync(b.Level, ct).ConfigureAwait(false);
            IReadOnlyList<DirtyRegion> dirty;
            try { dirty = _compositor.Apply(command); }
            catch (ArgumentException ex) { return (RenderOutcome.Failed, ex.Message); }

            var unacked = false;
            foreach (var region in dirty)
            {
                var ok = await SendImageAsync(region, ct).ConfigureAwait(false);
                if (!ok) unacked = true;
            }
            return unacked ? (RenderOutcome.SubmittedUnacknowledged, "No commit ACK within timeout.") : (RenderOutcome.Acknowledged, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is IOException or TimeoutException or ObjectDisposedException or InvalidOperationException)
        {
            RaiseLost(ex.GetType().Name);
            return (RenderOutcome.Failed, ex.GetType().Name + ": " + ex.Message);
        }
    }

    private async Task<(RenderOutcome, string?)> SetBrightnessAsync(int level, CancellationToken ct)
    {
        if (_hidpp == null || _brightnessIndex is not { } idx) return (RenderOutcome.Failed, "Brightness feature not available.");
        try
        {
            await _hidpp.RequestAsync(idx, Hidpp.BrightnessSet, Hidpp.BrightnessParams(level), HidppTimeout, ct).ConfigureAwait(false);
            _brightnessChanged = true;
            return (RenderOutcome.Acknowledged, null);
        }
        catch (TimeoutException)
        {
            _brightnessChanged = true;
            return (RenderOutcome.SubmittedUnacknowledged, "No HID++ reply within timeout.");
        }
        catch (HidppException ex) { return (RenderOutcome.Failed, ex.Message); }
    }

    /// <summary>Encodes (reducing quality if the frame would exceed the proven size) and sends one rectangle. True when ACKed.</summary>
    private async Task<bool> SendImageAsync(DirtyRegion region, CancellationToken ct)
    {
        var jpeg = EncodeFit(region.Image);
        var packets = LcdPacketBuilder.Build(region.X, region.Y, region.Image.Width, region.Image.Height, jpeg);
        var col3 = _col3!;
        _ack.Reset();
        foreach (var packet in packets)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(WriteTimeout);
            try { await col3.WriteAsync(packet, cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new TimeoutException("LCD write timed out."); }
        }
        return await _ack.WaitAsync(_ackTimeout, Clock, ct).ConfigureAwait(false);
    }

    private static readonly int[] QualityLadder = { DefaultJpegQuality, 60, 50, 40, 30 };
    private readonly Dictionary<(int W, int H), int> _acceptedQuality = new();

    /// <summary>Starts at the last quality that fit for this image size (not always q70) and only steps down when a frame is too big.</summary>
    internal byte[] EncodeFit(Bitmap32 image)
    {
        var key = (image.Width, image.Height);
        var start = _acceptedQuality.TryGetValue(key, out var last) ? last : DefaultJpegQuality;
        foreach (var q in QualityLadder)
        {
            if (q > start) continue;
            var jpeg = _jpeg.Encode(image, q);
            if (jpeg.Length <= MaxProvenJpegBytes)
            {
                if (_acceptedQuality.Count >= 64) _acceptedQuality.Clear();
                _acceptedQuality[key] = q;
                return jpeg;
            }
        }
        _acceptedQuality.Remove(key);
        throw new InvalidOperationException("Frame does not fit in the proven JPEG size even at low quality.");
    }
}
