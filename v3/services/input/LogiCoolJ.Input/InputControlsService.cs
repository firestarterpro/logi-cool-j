using System.Globalization;
using System.Text.Json.Serialization;
using LogiCoolJ.Contracts.Input;
using LogiCoolJ.Hardware.Adapters;
using LogiCoolJ.Hardware.Protocol;

namespace LogiCoolJ.Input;

/// <summary>One control row for the "Keys &amp; Buttons" page: the live capability plus its current input.json assignment.</summary>
public sealed record ControlView(string Cid, string Name, bool Divertable, bool RawXy, bool Live, DeviceGestureDefinition? Assignment);

/// <summary>A device card. <see cref="Connected"/> false means the controls shown are only those already in input.json.</summary>
public sealed record DeviceControlsView(string ProductId, string Name, string Kind, bool Connected, IReadOnlyList<ControlView> Controls);

/// <summary>Merges the live HID++ control list with input.json. The device read sits behind <see cref="IControlInventory"/> (fakeable).</summary>
public sealed class InputControlsService
{
    /// <summary>Devices this page knows about: (product id, name, kind).</summary>
    public static readonly IReadOnlyList<(ushort ProductId, string Name, string Kind)> KnownDevices = new[]
    {
        ((ushort)0xB35B, "MX Keys", "keyboard"),
        ((ushort)0xB031, "MX Lift", "mouse"),
    };

    private readonly IControlInventory _inventory;
    public InputControlsService(IControlInventory inventory) => _inventory = inventory;

    public async Task<IReadOnlyList<DeviceControlsView>> GetAsync(InputProfile? profile, CancellationToken ct = default)
    {
        var live = await _inventory.ReadAsync(KnownDevices.Select(d => d.ProductId).ToList(), ct).ConfigureAwait(false);
        return Merge(live, profile);
    }

    public static IReadOnlyList<DeviceControlsView> Merge(IReadOnlyList<DeviceControls> live, InputProfile? profile)
    {
        var result = new List<DeviceControlsView>();
        foreach (var (pid, name, kind) in KnownDevices)
        {
            var dev = live.FirstOrDefault(d => d.ProductId == pid);
            var pidText = pid.ToString("X4", CultureInfo.InvariantCulture);
            var defs = (profile?.DeviceGestures ?? Array.Empty<DeviceGestureDefinition>())
                .Where(d => string.Equals(d.ProductId, pidText, StringComparison.OrdinalIgnoreCase)).ToList();
            var rows = new List<ControlView>();
            var seen = new HashSet<ushort>();
            if (dev is { Connected: true })
                foreach (var c in dev.Controls)
                {
                    if (!seen.Add(c.Cid)) continue;
                    rows.Add(new ControlView(c.Cid.ToString("X4", CultureInfo.InvariantCulture), c.Name, c.Divertable, c.RawXyCapable, true, Find(defs, c.Cid)));
                }
            // Controls already in input.json but not reported (device absent, or an id the device does not list) stay visible so they can be edited or removed.
            foreach (var d in defs)
                if (ushort.TryParse(d.Control, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var cid) && seen.Add(cid))
                    rows.Add(new ControlView(cid.ToString("X4", CultureInfo.InvariantCulture), ControlNames.Name(cid), true,
                        d.Up != null || d.Down != null || d.Left != null || d.Right != null, false, d));
            result.Add(new DeviceControlsView(pidText, name, kind, dev is { Connected: true }, rows));
        }
        return result;
    }

    private static DeviceGestureDefinition? Find(List<DeviceGestureDefinition> defs, ushort cid) =>
        defs.FirstOrDefault(d => ushort.TryParse(d.Control, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var c) && c == cid);
}
