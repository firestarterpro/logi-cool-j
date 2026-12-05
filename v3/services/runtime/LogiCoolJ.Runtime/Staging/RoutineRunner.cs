using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using LogiCoolJ.Contracts.Library;
using LogiCoolJ.Contracts.Runtime;
using LogiCoolJ.Runtime.Privacy;
using LogiCoolJ.Runtime.Profile;
using LogiCoolJ.Runtime.Storage;

namespace LogiCoolJ.Runtime.Staging;

public sealed class RoutineException : Exception
{
    public string Code { get; }
    public RoutineException(string code, string message) : base(message) => Code = code;
}

/// <summary>
/// Runs an owner-allowlisted fixed routine immediately (lock D13): verifies the script SHA-256 and typed parameters first.
/// Parameters are passed as discrete arguments to -File, never concatenated into a command line.
/// </summary>
public sealed class RoutineRunner : IRoutineRunner
{
    private readonly DataRoot _root;
    private readonly Func<ProfileData> _profile;
    private readonly IProcessRunner _runner;
    private readonly PrivacyRouter _privacy;
    private readonly JsonlLog _history;
    private readonly TimeProvider _time;
    private readonly Func<string, string?> _findShell;

    public RoutineRunner(DataRoot root, Func<ProfileData> profile, IProcessRunner runner, PrivacyRouter privacy, JsonlLog history, TimeProvider time, Func<string, string?>? findShell = null)
    {
        _root = root; _profile = profile; _runner = runner; _privacy = privacy; _history = history; _time = time;
        _findShell = findShell ?? ShellExecutables.Find;
    }

    public async Task<ResultCapture> RunRoutineAsync(string routineId, IReadOnlyDictionary<string, string> parameters, CancellationToken cancellationToken)
    {
        var profile = _profile();
        var routine = profile.FindRoutine(routineId) ?? throw new RoutineException("unknown-routine", $"Routine '{routineId}' is not on the allowlist.");
        // Read the script bytes once, hash exactly those bytes, and run a private copy of them (never the original path).
        var scriptBytes = ReadVerifiedBytes(routine);
        var args = BuildArguments(routine, parameters, profile);

        var shell = ShellResolver.Normalize(routine.Shell) ?? throw new RoutineException("unknown-shell", $"Routine shell '{routine.Shell}' is not recognized.");
        if (shell == Shells.Cmd) throw new RoutineException("unknown-shell", "Routines run in PowerShell.");
        var exe = _findShell(shell) ?? throw new RoutineException("shell-unavailable", $"{shell} is not installed.");
        var dir = routine.WorkingDirectory ?? Path.GetDirectoryName(routine.ScriptPath);
        var privateDir = Path.Combine(_root.Cache, "routine-run");
        Directory.CreateDirectory(privateDir);
        var copy = Path.Combine(privateDir, $"{routine.Id}-{Guid.NewGuid().ToString("N")[..8]}.ps1");
        File.WriteAllBytes(copy, scriptBytes);
        FileStream? hold = null;
        try
        {
        // Hold a read handle that denies writers and deletion, then re-verify the bytes we are about to execute.
        hold = new FileStream(copy, FileMode.Open, FileAccess.Read, FileShare.Read);
        using (var ms = new MemoryStream()) { hold.CopyTo(ms); hold.Position = 0; if (!HashMatches(ms.ToArray(), routine)) throw new RoutineException("hash-mismatch", "The private copy of the routine script changed before launch."); }
        var argv = new List<string> { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", copy };
        argv.AddRange(args);

        var timeout = TimeSpan.FromSeconds(Math.Clamp(routine.TimeoutSeconds <= 0 ? profile.Settings.DefaultTimeoutSeconds : routine.TimeoutSeconds, 1, 3600));
        var o = await _runner.RunAsync(new ProcessSpec(exe, argv, dir, null, timeout), cancellationToken).ConfigureAwait(false);
        return Capture(routine, profile, o);
        }
        finally
        {
            hold?.Dispose();
            try { File.Delete(copy); } catch (Exception) { }
        }
    }

    private ResultCapture Capture(AllowlistedRoutine routine, ProfileData profile, ProcessOutcome o)
    {

        var id = $"routine-{routine.Id}-{Guid.NewGuid().ToString("N")[..8]}";
        var d = _privacy.Classify(o.Stdout + "\n" + o.Stderr, false, PrivacyRouter.LocalDestination);
        var sensitive = d.Sensitivity is Sensitivity.Secret or Sensitivity.Confidential or Sensitivity.Uncertain;
        string Prep(string s) => sensitive ? _privacy.RedactForStorage(s) : s;
        var so = Prep(o.Stdout); var se = Prep(o.Stderr + (o.StartError is not null ? "[start failed] " + o.StartError : ""));
        var max = profile.Settings.MaxOutputBytes;
        var sp = StagingService.TruncateUtf8(so, max, out var t1);
        var ep = StagingService.TruncateUtf8(se, max, out var t2);
        Directory.CreateDirectory(_root.History);
        var path = Path.Combine(_root.History, id + ".output.txt");
        File.WriteAllText(path, $"# routine={routine.Id} exit={o.ExitCode?.ToString() ?? "none"} totalBytes={o.TotalBytes}\n# stdout\n{so}\n# stderr\n{se}\n", new UTF8Encoding(false));
        var now = _time.GetUtcNow();
        _history.Append(new { kind = "routine", at = now, routineId = routine.Id, exitCode = o.ExitCode, o.TimedOut, o.Cancelled, durationMs = (long)o.Duration.TotalMilliseconds, fullOutputPath = path, redacted = sensitive });
        return new ResultCapture(id, o.ExitCode, o.TimedOut, o.Cancelled, sp, ep, t1 || t2 || o.CaptureTruncated, o.TotalBytes, o.Duration, now, path);
    }

    private static bool HashMatches(byte[] bytes, AllowlistedRoutine routine) =>
        string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), routine.ScriptSha256, StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads the script once (denying writers while reading) and returns the bytes only if their SHA-256 matches the allowlist.</summary>
    public static byte[] ReadVerifiedBytes(AllowlistedRoutine routine)
    {
        if (!Path.IsPathRooted(routine.ScriptPath)) throw new RoutineException("script-path", "Routine script path must be absolute.");
        if (!File.Exists(routine.ScriptPath)) throw new RoutineException("script-missing", "Routine script does not exist.");
        byte[] bytes;
        try
        {
            using var fs = new FileStream(routine.ScriptPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var ms = new MemoryStream();
            fs.CopyTo(ms);
            bytes = ms.ToArray();
        }
        catch (IOException ex) { throw new RoutineException("script-missing", "Routine script could not be read: " + ex.Message); }
        if (!HashMatches(bytes, routine))
            throw new RoutineException("hash-mismatch", "Routine script changed since the owner allowlisted it (SHA-256 mismatch). Review it and update the allowlist.");
        return bytes;
    }

    public static void VerifyScriptHash(AllowlistedRoutine routine) => ReadVerifiedBytes(routine);

    public static IReadOnlyList<string> BuildArguments(AllowlistedRoutine routine, IReadOnlyDictionary<string, string> supplied, ProfileData profile)
    {
        var declared = routine.Parameters ?? Array.Empty<RoutineParameter>();
        foreach (var k in supplied.Keys)
            if (declared.All(p => p.Name != k)) throw new RoutineException("unknown-parameter", $"Parameter '{k}' is not declared for this routine.");
        var args = new List<string>();
        foreach (var p in declared)
        {
            if (!supplied.TryGetValue(p.Name, out var v))
                throw new RoutineException("missing-parameter", $"Parameter '{p.Name}' is required.");
            if (v.Any(char.IsControl)) throw new RoutineException("bad-parameter", $"Parameter '{p.Name}' contains control characters.");
            if (!Regex.IsMatch(p.Name, @"^[A-Za-z][A-Za-z0-9]*$")) throw new RoutineException("bad-parameter", $"Declared parameter name '{p.Name}' is not valid.");
            switch (p.Type)
            {
                case "int":
                    if (!int.TryParse(v, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out _)) throw new RoutineException("bad-parameter", $"'{p.Name}' must be an integer.");
                    break;
                case "bool":
                    if (!bool.TryParse(v, out var b)) throw new RoutineException("bad-parameter", $"'{p.Name}' must be true or false.");
                    if (b) args.Add("-" + p.Name);
                    continue;
                case "projectId":
                    if (profile.FindProject(v) is null) throw new RoutineException("bad-parameter", $"'{p.Name}' is not a registered project.");
                    break;
                case "enum":
                    if (p.AllowedValues is null || !p.AllowedValues.Contains(v)) throw new RoutineException("bad-parameter", $"'{p.Name}' must be one of the allowed values.");
                    break;
                case "string":
                    if (v.StartsWith('-')) throw new RoutineException("bad-parameter", $"'{p.Name}' must not start with '-'.");
                    break;
                default:
                    throw new RoutineException("bad-parameter", $"Parameter type '{p.Type}' is not supported.");
            }
            if (p.Pattern is not null && !Regex.IsMatch(v, "^(?:" + p.Pattern + ")$", RegexOptions.None, TimeSpan.FromMilliseconds(200)))
                throw new RoutineException("bad-parameter", $"'{p.Name}' does not match the allowed pattern.");
            if (p.AllowedValues is { Count: > 0 } && p.Type != "enum" && !p.AllowedValues.Contains(v))
                throw new RoutineException("bad-parameter", $"'{p.Name}' must be one of the allowed values.");
            args.Add("-" + p.Name);
            args.Add(v);
        }
        return args;
    }
}
