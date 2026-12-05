using LogiCoolJ.Contracts.Hardware;
using LogiCoolJ.Hardware;
using LogiCoolJ.Hardware.Adapters;
using LogiCoolJ.Hardware.Simulator;
using LogiCoolJ.Runtime.Hardware;

namespace LogiCoolJ.Host;

/// <summary>
/// --simulator: simulator. --direct: direct HID (even while Logitech runs; the owner asked for it). Auto: direct only when a
/// device is present AND no Logitech process runs; otherwise the simulator. We never stop Logitech processes ourselves.
/// </summary>
public sealed class HardwareFactory
{
    private readonly Action<string> _log;
    public SwitchableHardware Hardware { get; private set; } = null!;
    public bool StartedAlready { get; private set; }
    /// <summary>True only for an explicit --direct launch: the owner asked to claim even while Logitech software runs.</summary>
    public bool ExplicitDirect { get; private set; }

    /// <summary>Refusal text while a non-explicit direct service would claim devices next to running Logitech software, else null.</summary>
    public string? ClaimRefusal()
    {
        if (ExplicitDirect) return null;
        var running = LogitechProcesses();
        return running.Count == 0 ? null
            : "Logitech software is running (" + string.Join(", ", running) + "). Use Close Logitech (tray or Settings) and confirm, or close Options+ yourself, then try again.";
    }

    public HardwareFactory(Action<string> log) => _log = log;

    public static IReadOnlyList<string> LogitechProcesses() { try { return LogitechProcessDetector.Running(); } catch { return Array.Empty<string>(); } }

    public async Task<SwitchableHardware> CreateAsync(HardwareMode mode)
    {
        ExplicitDirect = mode == HardwareMode.Direct;
        if (mode == HardwareMode.Simulator) return Hardware = Guarded(new SwitchableHardware(new SimulatedHardwareService(), "simulator"));
        if (mode == HardwareMode.Direct)
        {
            _log("explicit --direct launch: AllowClaimWhileLogitech=true (the owner chose to claim even while Logitech software runs).");
            return Hardware = Guarded(new SwitchableHardware(new DirectHardwareService(diagnostics: _log, allowClaimWhileLogitech: true), "direct"));
        }
        if (LogitechProcesses().Count == 0)
        {
            var direct = new DirectHardwareService(diagnostics: _log);
            try
            {
                await direct.StartAsync(CancellationToken.None);
                var deadline = DateTime.UtcNow.AddSeconds(3);
                while (DateTime.UtcNow < deadline)
                {
                    if (direct.Devices.Any(d => d.State == ConnectionState.Claimed)) { StartedAlready = true; return Hardware = Guarded(new SwitchableHardware(direct, "direct")); }
                    await Task.Delay(250);
                }
                await direct.StopAsync(CancellationToken.None);
            }
            catch (Exception ex) { _log("direct hardware unavailable: " + ex.GetType().Name); }
            await direct.DisposeAsync();
        }
        return Hardware = Guarded(new SwitchableHardware(new SimulatedHardwareService(), "simulator"));
    }

    private SwitchableHardware Guarded(SwitchableHardware h) { h.StartGuard = ClaimRefusal; return h; }

    /// <summary>Set by the host once diagnostics exist: level, component, code, message.</summary>
    public Action<LogiCoolJ.Contracts.Runtime.DiagnosticLevel, string, string, string>? Recorder { get; set; }

    private TakeoverCoordinator? _takeover;
    private TakeoverCoordinator Coordinator => _takeover ??= new TakeoverCoordinator(Hardware, LogitechProcesses,
        () => new DirectHardwareService(diagnostics: _log), () => ExplicitDirect) { Record = (l, c, k, m) => Recorder?.Invoke(l, c, k, m) };

    /// <summary>
    /// Take over from Logitech: waits at most ~6 s for Logitech processes that are still visible right after the owner's close,
    /// refuses if they remain, then claims once. Success means a device is actually Claimed (see TakeoverCoordinator).
    /// </summary>
    public Task<TakeoverResult> TakeOverAsync() => Coordinator.TakeOverAsync();

    /// <summary>Non-sensitive discovery report (no claim).</summary>
    public HardwareDiscoveryReport Discovery() => Hardware.DescribeDiscovery(LogitechProcesses());

    public async Task<string> BackToSimulatorAsync()
    {
        await Hardware.SwitchAsync(new SimulatedHardwareService(), "simulator", CancellationToken.None);
        return "Simulator mode.";
    }
}
