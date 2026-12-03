using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LogiCoolJ.HookRelay;

/// <summary>
/// Claude Code hook relay (lock D14). Reads one hook JSON object from stdin and writes one small event file into
/// %LOCALAPPDATA%\LogiCoolJ\inbox\completion\ (or LOGICOOLJ_HOME). Never blocks the tool: bounded stdin read, no network,
/// every failure swallowed, exit code always 0. No message, prompt, transcript or command text is copied; only correlation metadata.
/// </summary>
public static class Program
{
    private const int MaxStdin = 256 * 1024;

    public static int Main()
    {
        try { Run(); } catch (Exception ex) { if (Environment.GetEnvironmentVariable("LOGICOOLJ_RELAY_DEBUG") == "1") Console.Error.WriteLine(ex.ToString()); /* never block Claude Code */ }
        return 0;
    }

    private static void Run()
    {
        var input = ReadStdin(TimeSpan.FromSeconds(2));
        if (string.IsNullOrWhiteSpace(input)) return;
        using var doc = JsonDocument.Parse(input);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return;

        string? Str(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        var ev = Str("hook_event_name") ?? Str("event");
        if (ev is null) return;
        var transcript = Str("transcript_path");

        var ancestors = Ancestors();
        var record = new Dictionary<string, object?>
        {
            ["schema"] = 1,
            ["source"] = "claude-code",
            ["event"] = ev,
            ["sessionId"] = Str("session_id"),
            ["promptId"] = Str("prompt_id"),
            ["cwd"] = Str("cwd"),
            ["notificationType"] = Str("notification_type"),
            ["agentId"] = Str("agent_id"),
            // No message, prompt, transcript or command text is ever copied: metadata only.
            ["turnKey"] = TurnKey(transcript, Str("session_id"), Str("prompt_id")),
            ["ancestorPids"] = ancestors,
            ["ancestorStartTicks"] = ancestors.Select(StartTicks).ToArray(),
            ["receivedAt"] = DateTimeOffset.UtcNow.ToString("O"),
        };

        var home = Environment.GetEnvironmentVariable("LOGICOOLJ_HOME");
        if (string.IsNullOrWhiteSpace(home)) home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LogiCoolJ");
        var dir = Path.Combine(home, "inbox", "completion");
        Directory.CreateDirectory(dir);
        var name = $"{DateTimeOffset.UtcNow.UtcTicks:D19}-{Guid.NewGuid():N}";
        var tmp = Path.Combine(dir, name + ".tmp");
        File.WriteAllText(tmp, JsonSerializer.Serialize(record), new UTF8Encoding(false));
        File.Move(tmp, Path.Combine(dir, name + ".json")); // atomic publish: readers only ever see complete .json files
    }

    private static string ReadStdin(TimeSpan timeout)
    {
        var buf = new StringBuilder();
        var t = Task.Run(() =>
        {
            using var r = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
            var chunk = new char[4096]; int n;
            while ((n = r.Read(chunk, 0, chunk.Length)) > 0) { lock (buf) { if (buf.Length < MaxStdin) buf.Append(chunk, 0, n); } }
        });
        t.Wait(timeout);
        lock (buf) return buf.ToString();
    }

    /// <summary>Stable per turn: the same hook firing twice maps to the same key, a new turn changes it.</summary>
    private static string TurnKey(string? transcript, string? session, string? prompt)
    {
        var sb = new StringBuilder(session).Append('|').Append(prompt).Append('|');
        try
        {
            if (!string.IsNullOrEmpty(transcript) && File.Exists(transcript))
            {
                var fi = new FileInfo(transcript);
                sb.Append(fi.Length).Append('|').Append(fi.LastWriteTimeUtc.Ticks);
            }
            else sb.Append(DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 60);
        }
        catch { sb.Append("x"); }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())))[..16].ToLowerInvariant();
    }

    // ---- parent process chain (terminal / host window correlation) ----
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32 { public uint dwSize, cntUsage, th32ProcessID; public IntPtr th32DefaultHeapID; public uint th32ModuleID, cntThreads, th32ParentProcessID; public int pcPriClassBase; public uint dwFlags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile; }
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32FirstW(IntPtr snap, ref PROCESSENTRY32 e);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32NextW(IntPtr snap, ref PROCESSENTRY32 e);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);

    /// <summary>Process start time (UTC ticks) so the engine can tell a recycled process id from the real ancestor; 0 when unknown.</summary>
    private static long StartTicks(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return p.StartTime.ToUniversalTime().Ticks; }
        catch { return 0; }
    }

    private static int[] Ancestors()
    {
        var parents = new Dictionary<uint, uint>();
        var snap = CreateToolhelp32Snapshot(2 /* TH32CS_SNAPPROCESS */, 0);
        if (snap == IntPtr.Zero || snap == (IntPtr)(-1)) return Array.Empty<int>();
        try
        {
            var e = new PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32>() };
            if (Process32FirstW(snap, ref e)) do { parents[e.th32ProcessID] = e.th32ParentProcessID; } while (Process32NextW(snap, ref e));
        }
        finally { CloseHandle(snap); }
        var chain = new List<int>();
        var cur = (uint)Environment.ProcessId;
        for (var i = 0; i < 12 && parents.TryGetValue(cur, out var p) && p != 0 && !chain.Contains((int)p); i++) { chain.Add((int)p); cur = p; }
        return chain.ToArray();
    }
}
