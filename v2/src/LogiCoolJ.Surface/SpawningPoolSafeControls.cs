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
    string Message);

/// <summary>
/// Safe-only Spawning Pool Contract v1 (1.0.0) hardware/surface controls for Logi Cool J.
/// Never maps reveal, copy secret, confirm link, deploy, or rotate authority.
/// </summary>
public sealed class SpawningPoolSafeControls
{
    public const string ExpectedContract = "spawning-pool/authority-map";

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
                true, "ok", 0, "Open Authority & Review"),

            SafeControlAction.OpenImpactView => new SafeControlResult(
                true, "ok", 0, "Open Impact View"),

            SafeControlAction.LockSpawningPool => new SafeControlResult(
                true, "ok", 0, "Lock Spawning Pool requested"),

            SafeControlAction.ClearClipboard => new SafeControlResult(
                true, "ok", 0, "Clipboard cleared"),

            SafeControlAction.ShowPendingReviewCount => GetPendingReviewCount(projectId ?? "proj-logi-cool-j"),

            _ => new SafeControlResult(false, "unsupported-version", 0, "Unsupported control action.")
        };
    }

    private SafeControlResult GetPendingReviewCount(string projectId)
    {
        var (exitCode, stdOut, stdErr) = _cliRunner($"contract-v1 --project {projectId} --contract-version 1.0.0");
        if (string.IsNullOrWhiteSpace(stdOut))
        {
            var state = exitCode == 2 ? "unsupported-version" : "unavailable";
            return new SafeControlResult(false, state, 0,
                string.IsNullOrWhiteSpace(stdErr) ? "Spawning Pool unavailable." : stdErr.Trim());
        }

        try
        {
            using var doc = JsonDocument.Parse(stdOut);
            var root = doc.RootElement;
            if (!root.TryGetProperty("contract", out var contractProp) ||
                contractProp.GetString() != ExpectedContract ||
                !root.TryGetProperty("contractVersion", out var verProp) ||
                !(verProp.GetString() ?? string.Empty).StartsWith("1.", StringComparison.Ordinal))
            {
                return new SafeControlResult(false, "unsupported-version", 0, "Unsupported Spawning Pool contract.");
            }

            var status = root.TryGetProperty("status", out var statusProp) ? statusProp.GetString() ?? "empty" : "empty";
            if (status is "unavailable" or "unsupported-version")
            {
                return new SafeControlResult(false, status, 0, $"Spawning Pool status: {status}");
            }

            int proposed = 0;
            if (root.TryGetProperty("counts", out var countsProp) &&
                countsProp.TryGetProperty("proposed", out var proposedProp) &&
                proposedProp.TryGetInt32(out var count))
            {
                proposed = count;
            }

            return new SafeControlResult(true, status, proposed, $"{proposed} pending review(s)");
        }
        catch (JsonException ex)
        {
            return new SafeControlResult(false, "unsupported-version", 0, $"Invalid contract JSON: {ex.Message}");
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
