using System.Diagnostics;
using System.Text.Json;

namespace LogiCoolJ.Surface;

public enum SafeControlAction
{
    OpenAuthorityAndReview,
    OpenImpactView,
    ShowPendingReviewCount,
    LockSpawningPool,
    ClearClipboard
}

public sealed record SafeControlResult(
    bool Allowed,
    string State,
    int PendingReviewCount,
    string Message,
    string? DeepLinkUri = null);

/// <summary>
/// Safe-only Spawning Pool hardware/surface controls for Logi Cool J.
/// Never maps reveal, copy secret, confirm link, deploy, or rotate authority.
/// </summary>
public sealed class SpawningPoolSafeControls
{
    private static readonly string[] ForbiddenActions =
    [
        "reveal", "copysecret", "confirmlink", "deploy", "rotate"
    ];

    private readonly Func<string, (int ExitCode, string StdOut, string StdErr)> _cliRunner;

    public SpawningPoolSafeControls(Func<string, (int ExitCode, string StdOut, string StdErr)>? cliRunner = null)
    {
        _cliRunner = cliRunner ?? RunDefaultCli;
    }

    public static bool IsActionAllowedByDefault(string actionName) =>
        !string.IsNullOrWhiteSpace(actionName) &&
        !ForbiddenActions.Any(f => actionName.Replace("_", "").Replace("-", "")
            .Contains(f, StringComparison.OrdinalIgnoreCase));

    public SafeControlResult Execute(SafeControlAction action, string? projectId = null)
    {
        return action switch
        {
            SafeControlAction.OpenAuthorityAndReview => new SafeControlResult(
                true, "supported", 0, "Open Authority & Review",
                string.IsNullOrWhiteSpace(projectId)
                    ? "spawningpool://authority"
                    : $"spawningpool://authority?project={Uri.EscapeDataString(projectId)}"),

            SafeControlAction.OpenImpactView => new SafeControlResult(
                true, "supported", 0, "Open Impact View",
                string.IsNullOrWhiteSpace(projectId)
                    ? "spawningpool://impact"
                    : $"spawningpool://impact?project={Uri.EscapeDataString(projectId)}"),

            SafeControlAction.LockSpawningPool => new SafeControlResult(
                true, "supported", 0, "Lock Spawning Pool requested", "spawningpool://lock"),

            SafeControlAction.ClearClipboard => new SafeControlResult(
                true, "supported", 0, "Clipboard cleared"),

            SafeControlAction.ShowPendingReviewCount => GetPendingReviewCount(projectId),

            _ => new SafeControlResult(false, "unsupported", 0, "Unsupported control action.")
        };
    }

    private SafeControlResult GetPendingReviewCount(string? projectId)
    {
        var args = string.IsNullOrWhiteSpace(projectId)
            ? "operational-view --format json"
            : $"operational-view --project {projectId} --format json";

        var (exitCode, stdOut, stdErr) = _cliRunner(args);
        if (exitCode == 4)
            return new SafeControlResult(false, "unsupported", 0, "Spawning Pool vault schema is older than v5.");
        if (exitCode != 0 || string.IsNullOrWhiteSpace(stdOut))
            return new SafeControlResult(false, "unavailable", 0, string.IsNullOrWhiteSpace(stdErr) ? "Spawning Pool unavailable." : stdErr.Trim());

        try
        {
            using var doc = JsonDocument.Parse(stdOut);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return new SafeControlResult(false, "unsupported", 0, "Unexpected operational-view payload.");

            int total = 0;
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (item.TryGetProperty("ProposedLinksAwaitingReview", out var prop) && prop.TryGetInt32(out var count))
                    total += count;
            }
            return new SafeControlResult(true, "supported", total, $"{total} pending review(s)");
        }
        catch (JsonException ex)
        {
            return new SafeControlResult(false, "unsupported", 0, $"Invalid contract JSON: {ex.Message}");
        }
    }

    private static (int ExitCode, string StdOut, string StdErr) RunDefaultCli(string args)
    {
        var cliPath = Environment.GetEnvironmentVariable("SPAWNING_POOL_CLI") ?? "SpawningPool.Cli.exe";
        var psi = new ProcessStartInfo
        {
            FileName = cliPath,
            Arguments = args,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var proc = Process.Start(psi);
        if (proc is null) return (3, string.Empty, "Failed to start SpawningPool.Cli.exe");
        var stdout = proc.StandardOutput.ReadToEnd();
        var stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit(5000);
        return (proc.ExitCode, stdout, stderr);
    }
}
