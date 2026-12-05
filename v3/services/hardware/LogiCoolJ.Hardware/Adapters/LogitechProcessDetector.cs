using System.Diagnostics;
using LogiCoolJ.Hardware.Protocol;

namespace LogiCoolJ.Hardware.Adapters;

/// <summary>Reports (never stops) running Logitech software. Names only: no paths, no command lines.</summary>
public static class LogitechProcessDetector
{
    /// <summary>
    /// Which running Logitech processes block a direct claim. Default ("strict"): all of Options+ and Logi Plugin Service.
    /// With env LOGICOOLJ_LOGITECH_MODE=keep-options only Logi Plugin Service (which drives the Creative Console) blocks,
    /// so the Options+ agent can keep serving keyboard and mouse presets. Coexistence is under owner test (2026-12-04).
    /// </summary>
    public static IReadOnlyList<string> ConflictingNames() =>
        string.Equals(Environment.GetEnvironmentVariable("LOGICOOLJ_LOGITECH_MODE"), "keep-options", StringComparison.OrdinalIgnoreCase)
            ? KeypadProtocol.LogitechPluginServiceNames
            : KeypadProtocol.LogitechProcessNames;

    public static bool KeepOptionsMode =>
        string.Equals(Environment.GetEnvironmentVariable("LOGICOOLJ_LOGITECH_MODE"), "keep-options", StringComparison.OrdinalIgnoreCase);

    /// <summary>True while the Options+ agent runs: it owns keyboard/mouse diverts and performs its own assignments.</summary>
    public static bool OptionsAgentRunning() => Find(new[] { "logioptionsplus_agent" }).Count > 0;

    /// <summary>All Logitech processes currently running (for display).</summary>
    public static IReadOnlyList<string> AllRunning() => Find(KeypadProtocol.LogitechProcessNames);

    /// <summary>Running Logitech processes that block a direct claim under the current mode.</summary>
    public static IReadOnlyList<string> Running() => Find(ConflictingNames());

    private static IReadOnlyList<string> Find(IReadOnlyList<string> names)
    {
        var found = new List<string>();
        foreach (var name in names)
        {
            Process[] processes;
            try { processes = Process.GetProcessesByName(name); }
            catch { continue; }
            if (processes.Length > 0) found.Add(name);
            foreach (var p in processes) p.Dispose();
        }
        return found;
    }
}
