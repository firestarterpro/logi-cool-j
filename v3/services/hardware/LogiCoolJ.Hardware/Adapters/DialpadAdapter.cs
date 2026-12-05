using LogiCoolJ.Contracts.Hardware;
using LogiCoolJ.Hardware.Hid;
using LogiCoolJ.Hardware.Protocol;
using LogiCoolJ.Hardware.Time;

namespace LogiCoolJ.Hardware.Adapters;

/// <summary>MX Creative Dialpad over Bluetooth HID++ 2.0 (vendor collection FF43:0202). Features are found by id, never by hard-coded index.</summary>
public sealed class DialpadAdapter : AdapterBase
{
    private readonly HeldSetTracker<ushort> _buttons = new();
    private IHidCollection? _col;
    private HidppClient? _hidpp;
    private byte? _reprogIndex, _encoderIndex, _batteryIndex;
    private CidDivert? _divert;
    private bool _encodersEnabled;
    private bool _claimed;

    public DialpadAdapter(IHidProvider provider, IMonotonicClock clock, string deviceId = "dialpad-1") : base(provider, clock, deviceId) { }

    public override DeviceKind Kind => DeviceKind.Dialpad;

    public static DeviceCapabilities Capabilities { get; } = new(
        DeviceKind.Dialpad, 0, 0, 0, 0, 0, 0, SupportsBrightness: false, BrightnessMin: 0, BrightnessMax: 0,
        SupportsEdgeGlow: false, SupportsRegionRender: false, ReportsBattery: true,
        Controls: new[]
        {
            new ControlId(ControlKind.Dial, 0), new ControlId(ControlKind.Roller, 0),
            new ControlId(ControlKind.Button, 0), new ControlId(ControlKind.Button, 1),
            new ControlId(ControlKind.Button, 2), new ControlId(ControlKind.Button, 3),
        });

    /// <summary>Preferred usage FF43:0202; fallback as the probes did: any FF43 collection with a 20-byte output report. Shared with the discovery report.</summary>
    public static HidCollectionInfo? SelectCollection(IEnumerable<HidCollectionInfo> dialpadInterfaces) =>
        dialpadInterfaces.FirstOrDefault(i => i.UsagePage == DialpadProtocol.VendorUsagePage && i.Usage == DialpadProtocol.HidppUsage)
        ?? dialpadInterfaces.FirstOrDefault(i => i.UsagePage == DialpadProtocol.VendorUsagePage && i.OutputReportLength == 20);

    public override async Task ClaimAsync(CancellationToken ct)
    {
        if (_claimed) return;
        var mine = Provider.Enumerate().Where(i => i.VendorId == DialpadProtocol.VendorId && i.ProductId == DialpadProtocol.ProductId).ToList();
        if (mine.Count == 0) throw new HardwareClaimException("Dialpad not present.", notPresent: true);
        var info = SelectCollection(mine);
        if (info == null) throw new HardwareClaimException("Dialpad has no HID++ vendor collection.");

        ResetLost();
        try
        {
            try { _col = Provider.Open(info, HidAccess.ReadWriteShared); }
            catch (IOException ex) { throw new HardwareClaimException("Could not open the Dialpad: " + ex.Message, inner: ex); }
            var writer = _col;
            _hidpp = new HidppClient((r, t) => writer.WriteAsync(r, t).AsTask(), info.OutputReportLength);
            StartReader(_col, OnReport);

            var notes = new List<string>();
            var features = await HidppFeatureTable.LoadAsync(_hidpp, HidppTimeout, ct).ConfigureAwait(false);
            notes.Add($"{features.Features.Count - 1} features");

            if (features.TryGetIndex(Hidpp.FeatureBattery, out var bat))
            {
                _batteryIndex = bat;
                await ReadBatteryCoreAsync(ct).ConfigureAwait(false);
                notes.Add(BatteryPercent is { } p ? $"battery {p}%" : "battery unreadable");
            }
            else notes.Add("battery 0x1004 not found");

            if (features.TryGetIndex(Hidpp.FeatureReprog, out var reprog))
            {
                _reprogIndex = reprog;
                _divert = new CidDivert(_hidpp, reprog);
                await _divert.EngageAsync(DialpadProtocol.ButtonCids, ct).ConfigureAwait(false);
                notes.Add("buttons diverted");
            }
            else notes.Add("REPROG 0x1B04 not found");

            if (features.TryGetIndex(Hidpp.FeatureDialpadEncoder, out var enc))
            {
                _encoderIndex = enc;
                _encodersEnabled = true; // set before enabling so a failure halfway still switches both off
                foreach (var e in new[] { DialpadProtocol.EncoderRoller, DialpadProtocol.EncoderDial })
                    await _hidpp.RequestAsync(enc, Hidpp.EncoderSetReporting, new byte[] { e, 0x01 }, HidppTimeout, ct).ConfigureAwait(false);
                notes.Add("encoder reporting on");
            }
            else notes.Add("encoder 0x4610 not found");

            ClaimNotes = string.Join("; ", notes);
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
        if (_col == null) return;
        _claimed = false;
        var report = new List<string>();
        if (_hidpp != null && _encodersEnabled && _encoderIndex is { } enc)
        {
            foreach (var e in new[] { DialpadProtocol.EncoderRoller, DialpadProtocol.EncoderDial })
            {
                try
                {
                    await _hidpp.RequestAsync(enc, Hidpp.EncoderSetReporting, new byte[] { e, 0x00 }, RestoreTimeout, ct).ConfigureAwait(false);
                    report.Add($"encoder {e} reporting off (no read-back function known)");
                }
                catch (Exception ex) { report.Add($"encoder {e} restore failed: {ex.GetType().Name}"); }
            }
        }
        if (_hidpp != null && _divert is { Active: true })
        {
            try { report.Add(await _divert.RestoreAsync(ct).ConfigureAwait(false)); }
            catch (Exception ex) { report.Add("button restore failed: " + ex.GetType().Name); }
        }
        await TearDownAsync().ConfigureAwait(false);
        ReleaseReport = report.Count == 0 ? "released" : "released; " + string.Join("; ", report);
    }

    private async Task TearDownAsync()
    {
        await StopReadersAsync().ConfigureAwait(false);
        await SafeDispose(_col).ConfigureAwait(false);
        _col = null; _hidpp = null; _divert = null;
        _reprogIndex = _encoderIndex = _batteryIndex = null;
        _encodersEnabled = false;
        _buttons.Clear();
        _claimed = false;
    }

    public override async Task RefreshBatteryAsync(CancellationToken ct)
    {
        if (!_claimed) return;
        try { await ReadBatteryCoreAsync(ct).ConfigureAwait(false); } catch (Exception ex) when (ex is TimeoutException or HidppException) { }
    }

    private async Task ReadBatteryCoreAsync(CancellationToken ct)
    {
        if (_hidpp == null || _batteryIndex is not { } idx) return;
        try
        {
            var reply = await _hidpp.RequestAsync(idx, Hidpp.BatteryGetStatus, null, HidppTimeout, ct).ConfigureAwait(false);
            (BatteryPercent, var charging) = DialpadProtocol.ParseBattery(reply);
            Charging = charging;
        }
        catch (Exception ex) when (ex is TimeoutException or HidppException) { }
    }

    private void OnReport(ReadOnlySpan<byte> report)
    {
        if (_hidpp?.TryHandleReport(report) == true) return;
        if (_encoderIndex is { } enc && DialpadProtocol.ParseEncoder(report, enc) is { } rot)
        {
            Emit(rot.Control, InputKind.Rotate, rot.Delta);
            return;
        }
        if (_reprogIndex is { } idx && DialpadProtocol.ParseButtons(report, idx) is { } held)
        {
            var (down, up) = _buttons.Update(held);
            foreach (var cid in down) Emit(DialpadProtocol.Button(cid), InputKind.Down);
            foreach (var cid in up) Emit(DialpadProtocol.Button(cid), InputKind.Up);
        }
    }
}
