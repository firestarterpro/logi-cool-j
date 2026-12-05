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

    /// <summary>
    /// Take over from Logitech: refused while any Logitech process runs (the owner closes Options+ first). Works again after a
    /// hand back, because "already direct" means the devices are actually claimed, not just that the mode string says direct.
    /// </summary>
    public async Task<(bool Ok, string Message)> TakeOverAsync()
    {
        if (Hardware.Mode == "direct" && !Hardware.Released) return (true, "Already in direct mode.");
        var refusal = ClaimRefusal();
        if (refusal is not null) return (false, refusal);
        try
        {
            if (Hardware.Mode == "direct") await Hardware.StartAsync(CancellationToken.None); // released earlier: claim the same service again
            else await Hardware.SwitchAsync(new DirectHardwareService(diagnostics: _log), "direct", CancellationToken.None);
        }
        catch (InvalidOperationException ex) { return (false, ex.Message); }
        return (true, "Direct mode. Use Hand back to Logitech to release the devices.");
    }

    public async Task<string> BackToSimulatorAsync()
    {
        await Hardware.SwitchAsync(new SimulatedHardwareService(), "simulator", CancellationToken.None);
        return "Simulator mode.";
    }
}
