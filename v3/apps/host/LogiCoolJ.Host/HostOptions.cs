namespace LogiCoolJ.Host;

public enum HardwareMode { Auto, Simulator, Direct }

/// <summary>Command line: --simulator | --direct, --headless (API only, for tests), --port N, --token T, --dashboard-dir PATH, --serve-dashboard.</summary>
public sealed class HostOptions
{
    public HardwareMode Hardware { get; private set; } = HardwareMode.Auto;
    public bool Headless { get; private set; }
    public bool ServeDashboard { get; private set; }
    public int Port { get; private set; }
    public string? Token { get; private set; }
    public string? DashboardDir { get; private set; }
    /// <summary>--api-info-file PATH: after start, write the loopback base URL and bearer token there (JSON) so a local helper such as the desk-session runner can call the API. The caller owns and deletes the file.</summary>
    public string? ApiInfoFile { get; private set; }

    public static HostOptions Parse(string[] args)
    {
        var o = new HostOptions();
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--simulator": o.Hardware = HardwareMode.Simulator; break;
                case "--direct": o.Hardware = HardwareMode.Direct; break;
                case "--headless": o.Headless = true; o.ServeDashboard = true; break;
                case "--serve-dashboard": o.ServeDashboard = true; break;
                case "--port" when i + 1 < args.Length && int.TryParse(args[i + 1], out var p): o.Port = p; i++; break;
                case "--token" when i + 1 < args.Length: o.Token = args[++i]; break;
                case "--api-info-file" when i + 1 < args.Length: o.ApiInfoFile = args[++i]; break;
                case "--dashboard-dir" when i + 1 < args.Length: o.DashboardDir = args[++i]; break;
            }
        }
        // A fixed port or token is only for headless test runs; a normal launch always uses a random port and a fresh token.
        if (!o.Headless) { o.Port = 0; o.Token = null; }
        return o;
    }

    public string ResolveDashboardDir()
    {
        if (!string.IsNullOrWhiteSpace(DashboardDir)) return Path.GetFullPath(DashboardDir);
        return Path.Combine(AppContext.BaseDirectory, "dashboard");
    }
}
