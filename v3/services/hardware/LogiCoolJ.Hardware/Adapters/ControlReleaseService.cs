using LogiCoolJ.Hardware.Hid;
using LogiCoolJ.Hardware.Protocol;

namespace LogiCoolJ.Hardware.Adapters;

/// <summary>One keyboard/mouse control to take back from Logitech software (HID++ product id + REPROG_CONTROLS_V4 CID).</summary>
public readonly record struct ReleasedControl(ushort ProductId, ushort Cid);

/// <summary>
/// Keeps chosen controls un-diverted while the keyboard/mouse layer is active (INPUT_LAYER.md, D27).
///
/// Options+ diverts a control on the device and re-injects it as an instant click, so a held button never reaches Windows as a
/// hold. While active, this service clears the divert bit (non-persistent setCidReporting) and re-checks every few seconds, so
/// the firmware reports the control natively even after a reconnect, sleep or Options+ re-applying its settings.
/// When deactivated (layer off, kill chord, quit) it puts back the reporting it found, so Options+ handles the control again.
/// It never writes persistent settings, never touches other controls and never opens the Creative Console.
/// </summary>
public sealed class ControlReleaseService : IAsyncDisposable
{
    private const ushort Vendor = 0x046D;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);
    private readonly IHidProvider _provider;
    private readonly IReadOnlyList<ReleasedControl> _controls;
    private readonly Action<string, string> _diag;
    private readonly TimeSpan _interval;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<ushort, Device> _devices = new();
    private CancellationTokenSource? _loop;
    private bool _active;

    private sealed class Device
    {
        public required IHidCollection Collection { get; init; }
        public required HidppClient Client { get; init; }
        public required CancellationTokenSource ReaderStop { get; init; }
        public byte ReprogIndex { get; set; }
        public Dictionary<ushort, CidReporting> Originals { get; } = new();
        /// <summary>LOWRES_WHEEL index (0x2130) when present; only used in the Logitech-closed form.</summary>
        public byte? WheelIndex { get; set; }
        /// <summary>Wheel reporting byte found before we sent the wheel back to Windows.</summary>
        public byte? WheelOriginal { get; set; }
    }

    public ControlReleaseService(IHidProvider provider, IReadOnlyList<ReleasedControl> controls, Action<string, string> diag, TimeSpan? interval = null)
    {
        _provider = provider; _controls = controls; _diag = diag; _interval = interval ?? TimeSpan.FromSeconds(3);
    }

    /// <summary>
    /// "Everything Logitech captured" form, for the Logitech-closed mode: on each listed device, every divertable control that is
    /// diverted is released to its built-in behaviour, except <paramref name="except"/> (controls Logi Cool J routes itself).
    /// </summary>
    public ControlReleaseService(IHidProvider provider, IReadOnlyList<ushort> productIds, IReadOnlyCollection<ReleasedControl> except, Action<string, string> diag, TimeSpan? interval = null)
        : this(provider, productIds.Select(p => new ReleasedControl(p, AllControls)).ToList(), diag, interval)
    {
        _except = except.ToHashSet();
    }

    /// <summary>Placeholder CID meaning "every divertable control on this device".</summary>
    private const ushort AllControls = 0xFFFF;
    private readonly HashSet<ReleasedControl>? _except;

    private async Task<IReadOnlyList<ushort>> ExpandAsync(Device dev, ushort pid, IEnumerable<ushort> cids)
    {
        var list = cids.Where(c => c != AllControls).ToList();
        if (!cids.Contains(AllControls)) return list;
        var count = (await dev.Client.RequestAsync(dev.ReprogIndex, 0, null, Timeout, CancellationToken.None).ConfigureAwait(false))[0];
        for (var i = 0; i < count; i++)
        {
            var info = await dev.Client.RequestAsync(dev.ReprogIndex, 1, new[] { (byte)i }, Timeout, CancellationToken.None).ConfigureAwait(false);
            var cid = (ushort)((info[0] << 8) | info[1]);
            if ((info[4] & 0x20) != 0 && !(_except?.Contains(new ReleasedControl(pid, cid)) ?? false)) list.Add(cid);
        }
        return list;
    }

    public bool Active => _active;

    /// <summary>Starts (release + periodic re-check) or stops (restore what was found) the release.</summary>
    public async Task SetActiveAsync(bool active)
    {
        if (_controls.Count == 0) return;
        if (active == _active) return;
        _active = active;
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

    /// <summary>One pass: make sure every configured control is un-diverted. Public for tests.</summary>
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
                    foreach (var cid in await ExpandAsync(dev, group.Key, group.Select(c => c.Cid)).ConfigureAwait(false))
                    {
                        var c = new ReleasedControl(group.Key, cid);
                        var now = await ReadAsync(dev, c.Cid).ConfigureAwait(false);
                        if ((now.Flags & Hidpp.DivertBit) == 0) continue;
                        dev.Originals.TryAdd(c.Cid, now); // keep what Logitech had first, to put back later
                        await dev.Client.RequestAsync(dev.ReprogIndex, Hidpp.ReprogSetCidReporting,
                            Hidpp.SetCidReporting(c.Cid, new CidReporting((byte)(Hidpp.DivertValidBit | RawXyValid), 0, 0)), Timeout, CancellationToken.None).ConfigureAwait(false);
                        _diag("info", $"Released control 0x{c.Cid:X4} on device {group.Key:X4} from Logitech diversion.");
                    }
                    await ReleaseWheelAsync(dev, group.Key).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or TimeoutException or HidppException or ObjectDisposedException)
                {
                    await CloseAsync(group.Key).ConfigureAwait(false); // reopen next pass (device asleep or reconnecting)
                }
            }
        }
        finally { _gate.Release(); }
    }

    private const byte RawXyValid = 0x20;

    /// <summary>
    /// Logitech-closed form only: Options+ diverts the wheel to HID++ (smooth scrolling) and re-injects it. With Options+ closed a
    /// diverted wheel scrolls nothing, so the wheel goes back to Windows (LOWRES_WHEEL fn1 bit0 = 0, not persistent).
    /// </summary>
    private async Task ReleaseWheelAsync(Device dev, ushort pid)
    {
        if (dev.WheelIndex is not { } wi) return;
        var now = (await dev.Client.RequestAsync(wi, 0, null, Timeout, CancellationToken.None).ConfigureAwait(false))[0];
        if ((now & 0x01) == 0) return;
        dev.WheelOriginal ??= now;
        await dev.Client.RequestAsync(wi, 1, new[] { (byte)(now & ~0x01) }, Timeout, CancellationToken.None).ConfigureAwait(false);
        _diag("info", $"Sent the wheel on device {pid:X4} back to Windows (Logitech had it diverted).");
    }

    private async Task RestoreAllAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            foreach (var (pid, dev) in _devices.ToList())
            {
                foreach (var (cid, original) in dev.Originals)
                {
                    try
                    {
                        // Divert bit back on (with its valid bit); raw-XY back as it was.
                        var flags = (byte)(Hidpp.DivertBit | Hidpp.DivertValidBit | RawXyValid | (original.Flags & 0x10));
                        await dev.Client.RequestAsync(dev.ReprogIndex, Hidpp.ReprogSetCidReporting, Hidpp.SetCidReporting(cid, new CidReporting(flags, 0, 0)), Timeout, CancellationToken.None).ConfigureAwait(false);
                        _diag("info", $"Handed control 0x{cid:X4} on device {pid:X4} back to Logitech.");
                    }
                    catch (Exception ex) when (ex is IOException or TimeoutException or HidppException or ObjectDisposedException)
                    {
                        _diag("warning", $"Could not hand control 0x{cid:X4} on device {pid:X4} back ({ex.Message}); Options+ re-applies it on reconnect.");
                    }
                }
                dev.Originals.Clear();
                if (dev.WheelIndex is { } wi && dev.WheelOriginal is { } wo)
                {
                    try
                    {
                        await dev.Client.RequestAsync(wi, 1, new[] { wo }, Timeout, CancellationToken.None).ConfigureAwait(false);
                        _diag("info", $"Handed the wheel on device {pid:X4} back to Logitech.");
                    }
                    catch (Exception ex) when (ex is IOException or TimeoutException or HidppException or ObjectDisposedException)
                    {
                        _diag("warning", $"Could not hand the wheel on device {pid:X4} back ({ex.Message}); Options+ re-applies it on start.");
                    }
                    dev.WheelOriginal = null;
                }
            }
            foreach (var pid in _devices.Keys.ToList()) await CloseAsync(pid).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    private async Task<CidReporting> ReadAsync(Device dev, ushort cid) =>
        Hidpp.ParseCidReporting(await dev.Client.RequestAsync(dev.ReprogIndex, Hidpp.ReprogGetCidReporting, Hidpp.GetCidParams(cid), Timeout, CancellationToken.None, echoBytes: 2).ConfigureAwait(false));

    private async Task<Device?> OpenAsync(ushort pid)
    {
        if (_devices.TryGetValue(pid, out var existing)) return existing;
        var info = _provider.Enumerate().FirstOrDefault(i => i.VendorId == Vendor && i.ProductId == pid && i.UsagePage == 0xFF43 && i.OutputReportLength == 20);
        if (info == null) return null; // not connected right now
        IHidCollection col;
        try { col = _provider.Open(info, HidAccess.ReadWriteShared); }
        catch (IOException) { return null; }
        var client = new HidppClient((r, t) => col.WriteAsync(r, t).AsTask(), info.OutputReportLength);
        var stop = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            var buf = new byte[Math.Max(64, info.InputReportLength)];
            while (!stop.IsCancellationRequested)
            {
                int n;
                try { n = await col.ReadAsync(buf, stop.Token).ConfigureAwait(false); } catch { return; }
                if (n > 0) client.TryHandleReport(buf.AsSpan(0, n)); // diverted-button notifications are ignored here
            }
        });
        var dev = new Device { Collection = col, Client = client, ReaderStop = stop };
        try
        {
            var table = await HidppFeatureTable.LoadAsync(client, Timeout, CancellationToken.None).ConfigureAwait(false);
            if (!table.TryGetIndex(Hidpp.FeatureReprog, out var idx)) { await DisposeDevice(dev).ConfigureAwait(false); return null; }
            dev.ReprogIndex = idx;
            if (_except != null && table.TryGetIndex(Hidpp.FeatureLowResWheel, out var wheel)) dev.WheelIndex = wheel;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or HidppException)
        {
            await DisposeDevice(dev).ConfigureAwait(false);
            return null;
        }
        _devices[pid] = dev;
        return dev;
    }

    private async Task CloseAsync(ushort pid)
    {
        if (_devices.Remove(pid, out var dev)) await DisposeDevice(dev).ConfigureAwait(false);
    }

    private static async Task DisposeDevice(Device dev)
    {
        dev.ReaderStop.Cancel();
        try { await dev.Collection.DisposeAsync().ConfigureAwait(false); } catch { }
    }

    public async ValueTask DisposeAsync() => await SetActiveAsync(false).ConfigureAwait(false);
}
