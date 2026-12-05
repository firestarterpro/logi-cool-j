using LogiCoolJ.Contracts.Runtime;

namespace LogiCoolJ.Runtime.Context;

/// <summary>Clipboard access, on demand only. Implementations must never log contents.</summary>
public interface IClipboardAccess
{
    string? GetText();
    IReadOnlyList<string> GetFormats();
    long? OwnerHwnd();
    void SetText(string text);
}

public interface IWindowApi
{
    WindowRef? GetForeground();
    WindowRef? Get(long hwnd);
    bool IsAlive(long hwnd, int processId);
    /// <summary>Alive and still the same process instance (start time matches). Defaults to the pid-only check.</summary>
    bool IsAlive(long hwnd, int processId, long? processStartTicks) => IsAlive(hwnd, processId);
    /// <summary>Only called from a deliberate owner action.</summary>
    bool Activate(long hwnd);
    IReadOnlyList<WindowRef> ListTopLevel();
    int OwnProcessId { get; }
}

/// <summary>Opens things for the owner. Never types into, or sends text to, any window.</summary>
public interface ISystemLauncher
{
    void Launch(string path, string? args, string? workingDirectory);
    void OpenUrl(string url);
    /// <summary>Windows Terminal (wt.exe -d dir) or a PowerShell window in the directory. Never dispatches a command.</summary>
    void OpenTerminal(string workingDirectory);
}
