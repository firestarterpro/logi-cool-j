using System.Runtime.InteropServices;
using System.Text;
using LogiCoolJ.Runtime.Completion;
using LogiCoolJ.Runtime.Storage;

namespace LogiCoolJ.Runtime.Diagnostics;

/// <summary>Which data root is in use, and whether this process sees a virtualized %LOCALAPPDATA% (packaged / MSIX apps).</summary>
public sealed record DataRootInfo(string Root, bool Virtualized, string? PackageFullName, IReadOnlyList<string> CompletionInboxes, IReadOnlyList<string> MirrorInboxes, string? Warning);

public static class DataRootDiagnostics
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFullName(ref int length, StringBuilder? name);

    private const int AppModelErrorNoPackage = 15700;

    /// <summary>Package identity of this process, or null when it runs unpackaged.</summary>
    public static string? CurrentPackageFullName()
    {
        try
        {
            var len = 0;
            var rc = GetCurrentPackageFullName(ref len, null);
            if (rc == AppModelErrorNoPackage) return null;
            var sb = new StringBuilder(Math.Max(len, 1));
            return GetCurrentPackageFullName(ref len, sb) == 0 ? sb.ToString() : null;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return null; }
    }

    public static DataRootInfo Describe(DataRoot root, IReadOnlyList<string>? inboxRoots = null, string? packageFullName = null, bool usePackageIdentity = true)
    {
        var package = usePackageIdentity ? (packageFullName ?? CurrentPackageFullName()) : packageFullName;
        var mirrors = CompletionEngine.DiscoverMirrorInboxes();
        var virtualized = package is not null;
        // Path comparison: this root sits under the real %LOCALAPPDATA% by name, yet a package mirror holds the data instead.
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var realRootName = Path.Combine(local, "LogiCoolJ");
        var underLocal = string.Equals(Path.GetFullPath(root.Root).TrimEnd('\\'), realRootName.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        string? warning = null;
        if (virtualized)
            warning = $"This host runs inside a packaged app ({package}), so files under %LOCALAPPDATA% are redirected into that package's LocalCache. Start the host from a normal shell, or set LOGICOOLJ_HOME to a folder outside AppData.";
        else if (underLocal && mirrors.Count > 0 && !Directory.Exists(root.Inbox))
            warning = "Completion events from packaged apps are landing in a virtualized AppData mirror; they are read from there.";
        return new DataRootInfo(root.Root, virtualized, package, inboxRoots ?? new[] { Path.Combine(root.Inbox, "completion") }.Concat(mirrors).ToList(), mirrors, warning);
    }
}
