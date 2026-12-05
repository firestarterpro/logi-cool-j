namespace LogiCoolJ.Runtime.Storage;

/// <summary>Runtime data root (lock D7): %LOCALAPPDATA%\LogiCoolJ\ or LOGICOOLJ_HOME (tests, dev).</summary>
public sealed class DataRoot
{
    public const string EnvVar = "LOGICOOLJ_HOME";
    public static readonly IReadOnlyList<string> FolderNames =
        new[] { "profile", "runtime", "history", "logs", "cache", "diagnostics", "inbox", "state", "staging" };

    public string Root { get; }

    public DataRoot(string? root = null) => Root = Path.GetFullPath(root ?? ResolveDefault());

    public static string ResolveDefault()
    {
        var env = Environment.GetEnvironmentVariable(EnvVar);
        if (!string.IsNullOrWhiteSpace(env)) return env;
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LogiCoolJ");
    }

    public string Profile => Path.Combine(Root, "profile");
    public string Runtime => Path.Combine(Root, "runtime");
    public string History => Path.Combine(Root, "history");
    public string Logs => Path.Combine(Root, "logs");
    public string Cache => Path.Combine(Root, "cache");
    public string Diagnostics => Path.Combine(Root, "diagnostics");
    public string Inbox => Path.Combine(Root, "inbox");
    public string State => Path.Combine(Root, "state");
    public string Staging => Path.Combine(Root, "staging");

    public void EnsureCreated()
    {
        Directory.CreateDirectory(Root);
        foreach (var name in FolderNames) Directory.CreateDirectory(Path.Combine(Root, name));
    }
}
