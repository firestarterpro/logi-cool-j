using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using LogiCoolJ.Contracts.Runtime;

namespace LogiCoolJ.Runtime.Context;

internal static class Native
{
    public const uint CF_UNICODETEXT = 13;
    public const uint GMEM_MOVEABLE = 0x0002;

    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowTextW(IntPtr hWnd, StringBuilder text, int max);
    [DllImport("user32.dll")] public static extern int GetWindowTextLengthW(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int cmd);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr hWnd, uint cmd);
    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)] public static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool CloseClipboard();
    [DllImport("user32.dll", SetLastError = true)] public static extern bool EmptyClipboard();
    [DllImport("user32.dll", SetLastError = true)] public static extern IntPtr GetClipboardData(uint format);
    [DllImport("user32.dll", SetLastError = true)] public static extern IntPtr SetClipboardData(uint format, IntPtr mem);
    [DllImport("user32.dll")] public static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll")] public static extern IntPtr GetClipboardOwner();
    [DllImport("user32.dll")] public static extern uint EnumClipboardFormats(uint format);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClipboardFormatNameW(uint format, StringBuilder name, int max);

    [DllImport("kernel32.dll", SetLastError = true)] public static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern IntPtr GlobalLock(IntPtr mem);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool GlobalUnlock(IntPtr mem);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern IntPtr GlobalFree(IntPtr mem);

    [DllImport("user32.dll")] public static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
    [StructLayout(LayoutKind.Sequential)] public struct FLASHWINFO { public uint cbSize; public IntPtr hwnd; public uint dwFlags; public uint uCount; public uint dwTimeout; }
    [DllImport("user32.dll")] public static extern bool FlashWindowEx(ref FLASHWINFO info);
}

/// <summary>Real window API. Observations only, except <see cref="Activate"/> which is a deliberate Return action.</summary>
public sealed class Win32WindowApi : IWindowApi
{
    public int OwnProcessId { get; } = Environment.ProcessId;

    public WindowRef? GetForeground() => Describe(Native.GetForegroundWindow());

    public WindowRef? Get(long hwnd) => hwnd == 0 || !Native.IsWindow((IntPtr)hwnd) ? null : Describe((IntPtr)hwnd);

    public bool IsAlive(long hwnd, int processId)
    {
        if (hwnd == 0 || !Native.IsWindow((IntPtr)hwnd)) return false;
        Native.GetWindowThreadProcessId((IntPtr)hwnd, out var pid);
        if ((int)pid != processId) return false;
        try { using var p = Process.GetProcessById(processId); return !p.HasExited; }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    public bool IsAlive(long hwnd, int processId, long? processStartTicks)
    {
        if (!IsAlive(hwnd, processId)) return false;
        if (processStartTicks is not { } want) return true;
        return StartTicks(processId) is { } have && Math.Abs(have - want) < TimeSpan.TicksPerSecond * 2;
    }

    public static long? StartTicks(int processId)
    {
        try { using var p = Process.GetProcessById(processId); return p.StartTime.ToUniversalTime().Ticks; }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { return null; }
    }

    public bool Activate(long hwnd)
    {
        var h = (IntPtr)hwnd;
        if (!Native.IsWindow(h)) return false;
        if (Native.IsIconic(h)) Native.ShowWindow(h, 9 /* SW_RESTORE */);
        // No synthetic keystrokes (an Alt tap would land in whatever window is foreground). Attach to the foreground thread's input
        // queue for the duration of the call so SetForegroundWindow is allowed after a deliberate owner action.
        var fg = Native.GetForegroundWindow();
        var fgThread = fg == IntPtr.Zero ? 0 : Native.GetWindowThreadProcessId(fg, out _);
        var cur = Native.GetCurrentThreadId();
        var attached = fgThread != 0 && fgThread != cur && Native.AttachThreadInput(cur, fgThread, true);
        bool ok;
        try { Native.BringWindowToTop(h); ok = Native.SetForegroundWindow(h); }
        finally { if (attached) Native.AttachThreadInput(cur, fgThread, false); }
        if (!ok)
        {
            // Last resort: flash the taskbar entry instead of forcing focus.
            var fi = new Native.FLASHWINFO { cbSize = (uint)Marshal.SizeOf<Native.FLASHWINFO>(), hwnd = h, dwFlags = 3 /* FLASHW_ALL */, uCount = 3 };
            Native.FlashWindowEx(ref fi);
        }
        return ok;
    }

    public IReadOnlyList<WindowRef> ListTopLevel()
    {
        var list = new List<WindowRef>();
        Native.EnumWindows((h, _) =>
        {
            if (!Native.IsWindowVisible(h) || Native.GetWindow(h, 4 /* GW_OWNER */) != IntPtr.Zero) return true;
            var w = Describe(h);
            if (w is not null && w.Title.Length > 0 && w.ProcessId != Environment.ProcessId) list.Add(w);
            return true;
        }, IntPtr.Zero);
        return list;
    }

    private static WindowRef? Describe(IntPtr h)
    {
        if (h == IntPtr.Zero) return null;
        Native.GetWindowThreadProcessId(h, out var pid);
        var len = Native.GetWindowTextLengthW(h);
        var sb = new StringBuilder(Math.Max(len + 1, 2));
        Native.GetWindowTextW(h, sb, sb.Capacity);
        string name = "";
        try { using var p = Process.GetProcessById((int)pid); name = p.ProcessName; } catch { }
        return new WindowRef((long)h, (int)pid, name, sb.ToString(), DateTimeOffset.UtcNow) { ProcessStartTicks = StartTicks((int)pid) };
    }
}

/// <summary>The clipboard is held by another application. Different from an empty clipboard.</summary>
public sealed class ClipboardBusyException : IOException
{
    public ClipboardBusyException() : base("The clipboard is busy (another app is using it). Try again in a moment.") { }
}

public sealed class Win32Clipboard : IClipboardAccess
{
    /// <summary>Exponential backoff, about one second in total.</summary>
    private static bool Open()
    {
        var delay = 10;
        for (var i = 0; i < 8; i++)
        {
            if (Native.OpenClipboard(IntPtr.Zero)) return true;
            Thread.Sleep(delay);
            delay = Math.Min(delay * 2, 250);
        }
        return false;
    }

    public string? GetText()
    {
        if (!Open()) throw new ClipboardBusyException();
        try
        {
            if (!Native.IsClipboardFormatAvailable(Native.CF_UNICODETEXT)) return null;
            var h = Native.GetClipboardData(Native.CF_UNICODETEXT);
            if (h == IntPtr.Zero) return null;
            var p = Native.GlobalLock(h);
            if (p == IntPtr.Zero) return null;
            try { return Marshal.PtrToStringUni(p); } finally { Native.GlobalUnlock(h); }
        }
        finally { Native.CloseClipboard(); }
    }

    public IReadOnlyList<string> GetFormats()
    {
        var names = new List<string>();
        if (!Open()) return names;
        try
        {
            uint f = 0;
            while ((f = Native.EnumClipboardFormats(f)) != 0)
            {
                names.Add(f switch { 1 => "text", 13 => "unicode-text", 2 => "bitmap", 15 => "files", 7 => "oem-text", _ => NameOf(f) });
                if (names.Count > 40) break;
            }
        }
        finally { Native.CloseClipboard(); }
        return names;
    }

    private static string NameOf(uint f)
    {
        var sb = new StringBuilder(80);
        return Native.GetClipboardFormatNameW(f, sb, sb.Capacity) > 0 ? sb.ToString() : $"format-{f}";
    }

    public long? OwnerHwnd() { var h = Native.GetClipboardOwner(); return h == IntPtr.Zero ? null : (long)h; }

    public void SetText(string text)
    {
        if (!Open()) throw new ClipboardBusyException();
        try
        {
            Native.EmptyClipboard();
            var bytes = (UIntPtr)((text.Length + 1) * 2);
            var mem = Native.GlobalAlloc(Native.GMEM_MOVEABLE, bytes);
            if (mem == IntPtr.Zero) throw new IOException("Clipboard allocation failed.");
            var p = Native.GlobalLock(mem);
            Marshal.Copy((text + "\0").ToCharArray(), 0, p, text.Length + 1);
            Native.GlobalUnlock(mem);
            if (Native.SetClipboardData(Native.CF_UNICODETEXT, mem) == IntPtr.Zero)
            {
                Native.GlobalFree(mem);
                throw new IOException("Clipboard write failed.");
            }
        }
        finally { Native.CloseClipboard(); }
    }
}

public sealed class SystemLauncher : ISystemLauncher
{
    public void Launch(string path, string? args, string? workingDirectory)
    {
        var psi = new ProcessStartInfo(path) { UseShellExecute = true };
        if (!string.IsNullOrEmpty(args)) psi.Arguments = args;
        if (!string.IsNullOrEmpty(workingDirectory)) psi.WorkingDirectory = workingDirectory;
        Process.Start(psi)?.Dispose();
    }

    public void OpenUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps))
            throw new ArgumentException("Only http and https URLs can be opened.");
        Process.Start(new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true })?.Dispose();
    }

    public void OpenTerminal(string workingDirectory)
    {
        if (!Directory.Exists(workingDirectory)) throw new DirectoryNotFoundException("Working directory does not exist.");
        // Never pass the command: the owner pastes it. Windows Terminal first, a PowerShell window as fallback.
        try
        {
            var wt = new ProcessStartInfo("wt.exe") { UseShellExecute = true };
            wt.ArgumentList.Add("-d");
            wt.ArgumentList.Add(workingDirectory);
            Process.Start(wt)?.Dispose();
            return;
        }
        catch (System.ComponentModel.Win32Exception) { }
        var ps = new ProcessStartInfo("powershell.exe") { UseShellExecute = true, WorkingDirectory = workingDirectory };
        ps.ArgumentList.Add("-NoExit");
        Process.Start(ps)?.Dispose();
    }
}
