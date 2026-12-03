using System.Diagnostics;
using LogiCoolJ.Hardware.Protocol;

namespace LogiCoolJ.Hardware.Adapters;

/// <summary>Reports (never stops) running Logitech software. Names only: no paths, no command lines.</summary>
public static class LogitechProcessDetector
{
    public static IReadOnlyList<string> Running()
    {
        var found = new List<string>();
        foreach (var name in KeypadProtocol.LogitechProcessNames)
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
