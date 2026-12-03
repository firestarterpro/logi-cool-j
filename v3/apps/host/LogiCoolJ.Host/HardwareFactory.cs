using LogiCoolJ.Contracts.Hardware;
using LogiCoolJ.Hardware;
using LogiCoolJ.Hardware.Simulator;

namespace LogiCoolJ.Host;

public static class HardwareFactory
{
    /// <summary>
    /// --simulator: simulator. --direct: direct HID. Default (auto): try direct for a few seconds and fall back to the
    /// simulator when no device is claimed. The simulator is also always the choice when the direct adapter cannot start.
    /// </summary>
    public static async Task<(IHardwareService Service, string Mode, bool AlreadyStarted)> CreateAsync(HardwareMode mode, Action<string> log)
    {
        if (mode == HardwareMode.Simulator) return (new SimulatedHardwareService(), "simulator", false);
        var direct = new DirectHardwareService(diagnostics: log);
        if (mode == HardwareMode.Direct) return (direct, "direct", false);
        try
        {
            await direct.StartAsync(CancellationToken.None);
            var deadline = DateTime.UtcNow.AddSeconds(3);
            while (DateTime.UtcNow < deadline)
            {
                if (direct.Devices.Any(d => d.State == ConnectionState.Claimed)) return (direct, "direct", true);
                await Task.Delay(250);
            }
            await direct.StopAsync(CancellationToken.None);
        }
        catch (Exception ex) { log("direct hardware unavailable: " + ex.GetType().Name); }
        await direct.DisposeAsync();
        return (new SimulatedHardwareService(), "simulator", false);
    }
}
