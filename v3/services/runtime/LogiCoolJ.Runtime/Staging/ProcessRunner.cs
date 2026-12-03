using System.Diagnostics;
using System.Text;

namespace LogiCoolJ.Runtime.Staging;

public sealed record ProcessSpec(
    string FileName,
    IReadOnlyList<string> Arguments,
    string? WorkingDirectory,
    string? StdinText,
    TimeSpan Timeout)
{
    /// <summary>When set, used verbatim as the command line arguments (cmd.exe needs exact quoting); Arguments is ignored.</summary>
    public string? RawArguments { get; init; }
}

public sealed record ProcessOutcome(
    int? ExitCode,
    bool TimedOut,
    bool Cancelled,
    string Stdout,
    string Stderr,
    long TotalBytes,
    bool CaptureTruncated,
    TimeSpan Duration,
    string? StartError);

public interface IProcessRunner
{
    Task<ProcessOutcome> RunAsync(ProcessSpec spec, CancellationToken cancellationToken);
}

/// <summary>
/// Child-process execution with a timeout and a kill-tree cancel path. In-memory capture is capped per stream
/// (<see cref="CaptureCapChars"/>); <see cref="ProcessOutcome.TotalBytes"/> always counts everything produced.
/// </summary>
public sealed class ProcessRunner : IProcessRunner
{
    public const int CaptureCapChars = 2_000_000;

    public async Task<ProcessOutcome> RunAsync(ProcessSpec spec, CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        var psi = new ProcessStartInfo(spec.FileName)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        if (spec.RawArguments is not null) psi.Arguments = spec.RawArguments;
        else foreach (var a in spec.Arguments) psi.ArgumentList.Add(a);
        if (!string.IsNullOrEmpty(spec.WorkingDirectory)) psi.WorkingDirectory = spec.WorkingDirectory;

        using var proc = new Process { StartInfo = psi };
        try { proc.Start(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or DirectoryNotFoundException)
        {
            return new ProcessOutcome(null, false, false, "", "", 0, false, sw.Elapsed, ex.Message);
        }

        long total = 0;
        var truncated = false;
        var gate = new object();
        var so = new StringBuilder();
        var se = new StringBuilder();

        async Task Pump(StreamReader reader, StringBuilder sb)
        {
            var buf = new char[4096];
            int n;
            try
            {
                while ((n = await reader.ReadAsync(buf.AsMemory()).ConfigureAwait(false)) > 0)
                {
                    lock (gate)
                    {
                        total += Encoding.UTF8.GetByteCount(buf, 0, n);
                        var room = CaptureCapChars - sb.Length;
                        if (room > 0) sb.Append(buf, 0, Math.Min(n, room));
                        if (n > room) truncated = true;
                    }
                }
            }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
        }

        var outTask = Pump(proc.StandardOutput, so);
        var errTask = Pump(proc.StandardError, se);

        try
        {
            if (spec.StdinText is not null)
            {
                await proc.StandardInput.WriteAsync(spec.StdinText.AsMemory(), CancellationToken.None).ConfigureAwait(false);
            }
            proc.StandardInput.Close();
        }
        catch (IOException) { /* process ended early */ }

        var timedOut = false;
        var cancelled = false;
        using var timeoutCts = new CancellationTokenSource(spec.Timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
        try { await proc.WaitForExitAsync(linked.Token).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            timedOut = timeoutCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested;
            cancelled = cancellationToken.IsCancellationRequested;
            try { proc.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            try { await proc.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); } catch (TimeoutException) { }
        }
        try { await Task.WhenAll(outTask, errTask).WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); } catch (TimeoutException) { }

        sw.Stop();
        int? exit = null;
        try { if (proc.HasExited) exit = proc.ExitCode; } catch (InvalidOperationException) { }
        string o, e;
        lock (gate) { o = so.ToString(); e = se.ToString(); }
        return new ProcessOutcome(timedOut || cancelled ? null : exit, timedOut, cancelled, o, e, total, truncated, sw.Elapsed, null);
    }
}

public static class ShellExecutables
{
    /// <summary>Resolve the executable for a shell id, or null when it is not installed.</summary>
    public static string? Find(string shell)
    {
        switch (shell)
        {
            case LogiCoolJ.Contracts.Runtime.Shells.WindowsPowerShell:
                var sys = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "WindowsPowerShell", "v1.0", "powershell.exe");
                return File.Exists(sys) ? sys : OnPath("powershell.exe");
            case LogiCoolJ.Contracts.Runtime.Shells.PowerShell7:
                var pf = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PowerShell", "7", "pwsh.exe");
                if (File.Exists(pf)) return pf;
                var onPath = OnPath("pwsh.exe");
                // The WindowsApps alias is a reparse point that only launches the packaged build; accept it when it exists.
                return onPath;
            case LogiCoolJ.Contracts.Runtime.Shells.Cmd:
                var cmd = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "cmd.exe");
                return File.Exists(cmd) ? cmd : null;
            default: return null;
        }
    }

    private static string? OnPath(string exe)
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try { var p = Path.Combine(dir.Trim('"'), exe); if (File.Exists(p)) return p; } catch (ArgumentException) { }
        }
        return null;
    }
}
