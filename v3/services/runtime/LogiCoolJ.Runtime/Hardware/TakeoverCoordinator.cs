using LogiCoolJ.Contracts.Hardware;
using LogiCoolJ.Contracts.Runtime;

namespace LogiCoolJ.Runtime.Hardware;

public sealed record TakeoverResult(bool Ok, string Message, HardwareDiscoveryReport Discovery);

/// <summary>
/// Take over from Logitech. Success means at least one device is Claimed, never just "mode is direct".
/// Waits at most <see cref="MaxWait"/> for Logitech processes that are still visible right after the owner's close
/// (the quiet-mode sweep ends them within about 1 to 5 s), then makes one claim pass. No other retries.
/// </summary>
public sealed class TakeoverCoordinator
{
    private readonly SwitchableHardware _hw;
    private readonly Func<IReadOnlyList<string>> _processes;
    private readonly Func<IHardwareService> _newDirect;
    private readonly Func<bool> _explicitDirect;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    public TimeSpan MaxWait { get; init; } = TimeSpan.FromSeconds(6);
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMilliseconds(250);
    /// <summary>level, component, code, message. Set by the host once diagnostics exist.</summary>
    public Action<DiagnosticLevel, string, string, string>? Record { get; set; }

    public TakeoverCoordinator(SwitchableHardware hw, Func<IReadOnlyList<string>> processes, Func<IHardwareService> newDirect,
        Func<bool> explicitDirect, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _hw = hw; _processes = processes; _newDirect = newDirect; _explicitDirect = explicitDirect;
        _delay = delay ?? ((t, ct) => Task.Delay(t, ct));
    }

    private int Claimed => _hw.Devices.Count(d => d.State == ConnectionState.Claimed);
    private HardwareDiscoveryReport Report() => _hw.DescribeDiscovery(_processes());

    public async Task<TakeoverResult> TakeOverAsync(CancellationToken ct = default)
    {
        if (_hw.Mode == "direct" && !_hw.Released && Claimed > 0)
            return Finish(true, "Already in direct mode.");

        if (!_explicitDirect())
        {
            var running = _processes();
            var waited = TimeSpan.Zero;
            while (running.Count > 0 && waited < MaxWait)
            {
                await _delay(PollInterval, ct).ConfigureAwait(false);
                waited += PollInterval;
                running = _processes();
            }
            if (running.Count > 0)
                return Finish(false, "Logitech software is running (" + string.Join(", ", running)
                    + "). Use Close Logitech (tray or Settings) and confirm, or close Options+ yourself, then try again.");
        }

        try
        {
            if (_hw.Mode != "direct") await _hw.SwitchAsync(_newDirect(), "direct", ct).ConfigureAwait(false);
            else if (_hw.Released) await _hw.StartAsync(ct).ConfigureAwait(false); // handed back earlier: claim the same service again
            else await _hw.DiscoverNowAsync(ct).ConfigureAwait(false);              // direct but nothing claimed: one claim pass now
        }
        catch (InvalidOperationException ex) { return Finish(false, ex.Message); }

        var claimed = Claimed;
        if (claimed > 0) return Finish(true, $"Direct mode. {claimed} device(s) claimed. Use Hand back to Logitech to release the devices.");
        var rep = Report();
        return Finish(false, rep.OptionsPlusMayHoldDevices
            ? "Direct mode is on but no device was claimed. Another process may still hold the devices; see the discovery report."
            : "Direct mode is on but no device was claimed. No supported device was found or it did not answer (a Bluetooth Dialpad may be asleep: press a button on it), then try again.");
    }

    private TakeoverResult Finish(bool ok, string message)
    {
        var rep = Report();
        Record?.Invoke(ok ? DiagnosticLevel.Info : DiagnosticLevel.Warning, "hardware", "hardware.takeover",
            $"Take over {(ok ? "ok" : "failed")}: claimed={rep.DevicesClaimed}, interfaces={rep.InterfacesDiscovered.Count}, matched={rep.InterfacesMatched.Count}, rejected={rep.Rejected.Count}, logitechProcesses={rep.LogitechProcesses.Count}. {message}");
        return new TakeoverResult(ok, message, rep);
    }
}
