using LogiCoolJ.Hardware.Hid;
using LogiCoolJ.Hardware.Protocol;

namespace LogiCoolJ.Hardware.Adapters;

/// <summary>One REPROG_CONTROLS_V4 control as the device reports it (getCidInfo).</summary>
public sealed record ControlInfo(ushort Cid, string Name, bool Divertable, bool RawXyCapable);

/// <summary>The controls of one device, read live. <see cref="Connected"/> is false when the device was not found or did not answer.</summary>
public sealed record DeviceControls(ushort ProductId, bool Connected, IReadOnlyList<ControlInfo> Controls);

/// <summary>Reads the reprogrammable control list of devices. Read-only by contract.</summary>
public interface IControlInventory
{
    Task<IReadOnlyList<DeviceControls>> ReadAsync(IReadOnlyCollection<ushort> productIds, CancellationToken ct);
}

/// <summary>
/// HID++ implementation: sends only IRoot/FeatureSet lookups and REPROG_CONTROLS_V4 getCount (fn 0) and getCidInfo (fn 1). Never a
/// setter (the same getters the InputProbe inventory uses). Opens the collection shared, like Options+ does.
/// </summary>
public sealed class HidppControlInventory : IControlInventory
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);
    private readonly IHidProvider _provider;
    public HidppControlInventory(IHidProvider provider) => _provider = provider;

    public async Task<IReadOnlyList<DeviceControls>> ReadAsync(IReadOnlyCollection<ushort> productIds, CancellationToken ct)
    {
        var result = new List<DeviceControls>();
        foreach (var pid in productIds)
        {
            IReadOnlyList<ControlInfo>? controls = null;
            try { controls = await ReadDeviceAsync(pid, ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or TimeoutException or HidppException or ObjectDisposedException) { }
            result.Add(new DeviceControls(pid, controls != null, controls ?? Array.Empty<ControlInfo>()));
        }
        return result;
    }

    private async Task<IReadOnlyList<ControlInfo>?> ReadDeviceAsync(ushort pid, CancellationToken ct)
    {
        var info = HidppCollections.Find(_provider, pid);
        if (info == null) return null;
        await using var col = _provider.Open(info, HidAccess.ReadWriteShared);
        var client = new HidppClient((r, t) => col.WriteAsync(r, t).AsTask(), info.OutputReportLength);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var reader = Task.Run(async () =>
        {
            var buf = new byte[Math.Max(64, info.InputReportLength)];
            while (!stop.IsCancellationRequested)
            {
                int n;
                try { n = await col.ReadAsync(buf, stop.Token).ConfigureAwait(false); } catch { return; }
                if (n > 0) client.TryHandleReport(buf.AsSpan(0, n));
            }
        }, CancellationToken.None);
        try
        {
            var table = await HidppFeatureTable.LoadAsync(client, Timeout, ct).ConfigureAwait(false);
            if (!table.TryGetIndex(Hidpp.FeatureReprog, out var reprog)) return null;
            var count = (await client.RequestAsync(reprog, 0, null, Timeout, ct).ConfigureAwait(false))[0];
            var list = new List<ControlInfo>();
            for (var i = 0; i < count; i++)
            {
                var r = await client.RequestAsync(reprog, 1, new[] { (byte)i }, Timeout, ct).ConfigureAwait(false);
                var cid = (ushort)((r[0] << 8) | r[1]);
                var flags = r[4];
                var addl = r.Length > 8 ? r[8] : (byte)0;
                list.Add(new ControlInfo(cid, ControlNames.Name(cid), (flags & 0x20) != 0, (addl & 0x01) != 0));
            }
            return list;
        }
        finally { stop.Cancel(); await Task.WhenAny(reader, Task.Delay(500)).ConfigureAwait(false); }
    }
}
