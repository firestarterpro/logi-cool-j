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

    public HardwareFactory(Action<string> log) => _log = log;

    public static IReadOnlyList<string> LogitechProcesses() { try { return LogitechProcessDetector.Running(); } catch { return Array.Empty<string>(); } }

    public async Task<SwitchableHardware> CreateAsync(HardwareMode mode)
    {
        if (mode == HardwareMode.Simulator) return Hardware = new SwitchableHardware(new SimulatedHardwareService(), "simulator");
        if (mode == HardwareMode.Direct) return Hardware = new SwitchableHardware(new DirectHardwareService(diagnostics: _log), "direct");
        if (LogitechProcesses().Count == 0)
        {
            var direct = new DirectHardwareService(diagnostics: _log);
            try
            {
                await direct.StartAsync(CancellationToken.None);
                var deadline = DateTime.UtcNow.AddSeconds(3);
                while (DateTime.UtcNow < deadline)
                {
                    if (direct.Devices.Any(d => d.State == ConnectionState.Claimed)) { StartedAlready = true; return Hardware = new SwitchableHardware(direct, "direct"); }
                    await Task.Delay(250);
                }
                await direct.StopAsync(CancellationToken.None);
            }
            catch (Exception ex) { _log("direct hardware unavailable: " + ex.GetType().Name); }
            await direct.DisposeAsync();
        }
        return Hardware = new SwitchableHardware(new SimulatedHardwareService(), "simulator");
    }

    /// <summary>Take over from Logitech: refused while any Logitech process runs. The owner closes Options+ first.</summary>
    public async Task<(bool Ok, string Message)> TakeOverAsync()
    {
        var running = LogitechProcesses();
        if (Hardware.Mode == "direct") return (true, "Already in direct mode.");
        if (running.Count > 0)
            return (false, "Logitech software is running (" + string.Join(", ", running) + "). Close Logitech Options+ yourself (Logi Cool J never stops Logitech processes), then try again.");
        await Hardware.SwitchAsync(new DirectHardwareService(diagnostics: _log), "direct", CancellationToken.None);
        return (true, "Direct mode. Use Hand back to Logitech to release the devices.");
    }

    public async Task<string> BackToSimulatorAsync()
    {
        await Hardware.SwitchAsync(new SimulatedHardwareService(), "simulator", CancellationToken.None);
        return "Simulator mode.";
    }
}
