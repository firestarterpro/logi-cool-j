using LogiCoolJ.Contracts.Devices;

namespace LogiCoolJ.Hardware.Settings;

public sealed record LogitechPnpDevice(string PnpDeviceId, string Name);

/// <summary>Thrown by a backend when a write needs elevation. The engine treats it like any write failure and rolls back.</summary>
public sealed class PowerAccessDeniedException(string message) : Exception(message);

/// <summary>The only seam to the OS for Windows power settings.</summary>
public interface ISystemPowerBackend
{
    /// <summary>USB selective suspend index for the current scheme: "0" disabled, "1" enabled, "2" (Windows 11) enabled and ignores device.</summary>
    Task<string> ReadUsbSelectiveSuspendAsync(bool ac, CancellationToken ct = default);
    Task WriteUsbSelectiveSuspendAsync(bool ac, string value, CancellationToken ct = default);
    Task<IReadOnlyList<LogitechPnpDevice>> ListLogitechDevicesAsync(CancellationToken ct = default);
    /// <summary>"true" / "false" for "allow the computer to turn off this device".</summary>
    Task<string> ReadAllowTurnOffAsync(string pnpDeviceId, CancellationToken ct = default);
    Task WriteAllowTurnOffAsync(string pnpDeviceId, bool allow, CancellationToken ct = default);
}

/// <summary>Tier 3 family: Windows power settings that can make Logitech devices drop off.</summary>
public static class WindowsPowerSettings
{
    public const string UsbSuspendAc = "power.usb-selective-suspend.ac";
    public const string UsbSuspendDc = "power.usb-selective-suspend.dc";
    public const string DevicePrefix = "power.device.";
    public const string Disabled = "0";

    public static async Task<IReadOnlyList<IReversibleSetting>> CreateAsync(ISystemPowerBackend backend, CancellationToken ct = default)
    {
        var list = new List<IReversibleSetting> { new UsbSuspend(backend, true), new UsbSuspend(backend, false) };
        foreach (var d in await backend.ListLogitechDevicesAsync(ct)) list.Add(new DeviceTurnOff(backend, d));
        return list;
    }

    /// <summary>Setting id to desired value for the "fix": suspend disabled, allow-turn-off false per device.</summary>
    public static IReadOnlyDictionary<string, string> FixValues(IEnumerable<IReversibleSetting> settings)
    {
        var map = new Dictionary<string, string>();
        foreach (var s in settings)
        {
            var id = s.Descriptor.Id;
            if (id == UsbSuspendAc || id == UsbSuspendDc) map[id] = Disabled;
            else if (id.StartsWith(DevicePrefix, StringComparison.Ordinal)) map[id] = "false";
        }
        return map;
    }

    private sealed class UsbSuspend(ISystemPowerBackend b, bool ac) : IReversibleSetting
    {
        public SettingDescriptor Descriptor { get; } = new(
            ac ? UsbSuspendAc : UsbSuspendDc, "Windows power scheme (current)",
            ac ? "USB selective suspend, plugged in" : "USB selective suspend, on battery",
            SettingTier.SystemSnapshot, "Stored in the active power scheme until changed.",
            "Restore writes the captured index back; or set it in Power Options > Advanced > USB settings.");
        public Task<string> ReadAsync(CancellationToken ct = default) => b.ReadUsbSelectiveSuspendAsync(ac, ct);
        public Task WriteAsync(string value, CancellationToken ct = default) => b.WriteUsbSelectiveSuspendAsync(ac, value, ct);
        public bool Validate(string readValue, string desired) => readValue.Trim() == desired.Trim();
    }

    private sealed class DeviceTurnOff : IReversibleSetting
    {
        private readonly ISystemPowerBackend _b; private readonly LogitechPnpDevice _d;
        public DeviceTurnOff(ISystemPowerBackend b, LogitechPnpDevice d)
        {
            _b = b; _d = d;
            Descriptor = new(DevicePrefix + Hash(d.PnpDeviceId), "Logitech PnP device", $"Allow the computer to turn off: {d.Name}",
                SettingTier.SystemSnapshot, "Stored by Windows per device until changed. Needs administrator to write.",
                "Restore writes the captured value back; or Device Manager > Power Management.");
        }
        public SettingDescriptor Descriptor { get; }
        public Task<string> ReadAsync(CancellationToken ct = default) => _b.ReadAllowTurnOffAsync(_d.PnpDeviceId, ct);
        public Task WriteAsync(string value, CancellationToken ct = default) => _b.WriteAllowTurnOffAsync(_d.PnpDeviceId, bool.Parse(value), ct);
        public bool Validate(string readValue, string desired) => string.Equals(readValue.Trim(), desired.Trim(), StringComparison.OrdinalIgnoreCase);
        private static string Hash(string s) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(s)))[..8].ToLowerInvariant();
    }
}
