using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using LogiCoolJ.Contracts.Runtime;

namespace LogiCoolJ.Runtime.Context;

/// <summary>
/// On-demand context capture. Nothing here polls. Clipboard text and window titles are untrusted input: they can suggest a
/// project but a copied path never resolves one. Raw clipboard text is never logged.
/// </summary>
public sealed class ContextService : IContextService
{
    private readonly IClipboardAccess _clipboard;
    private readonly IWindowApi _windows;
    private readonly IProjectResolver _projects;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<string, ContextSnapshot> _snapshots = new();
    private readonly ConcurrentQueue<string> _order = new();

    public ContextService(IClipboardAccess clipboard, IWindowApi windows, IProjectResolver projects, TimeProvider? time = null)
    {
        _clipboard = clipboard; _windows = windows; _projects = projects; _time = time ?? TimeProvider.System;
    }

    public ContextSnapshot? TryGet(string snapshotId) => _snapshots.TryGetValue(snapshotId, out var s) ? s : null;

    public Task<ContextSnapshot> CaptureAsync(ContextCaptureOptions options, CancellationToken cancellationToken)
    {
        var now = _time.GetUtcNow();
        var fg = _windows.GetForeground();
        // The Dashboard (our own process) is never a source; with no other window the return target stays unknown.
        var source = fg is not null && fg.ProcessId != _windows.OwnProcessId ? fg : null;

        ClipboardSnapshot? clip = null;
        if (options.IncludeClipboard)
        {
            string? text = null; var busy = false;
            try { text = _clipboard.GetText(); } catch (ClipboardBusyException) { busy = true; }
            var owner = _clipboard.OwnerHwnd() is { } h ? _windows.Get(h) : null;
            clip = new ClipboardSnapshot(
                Guid.NewGuid().ToString("N")[..12], text,
                text is null ? "" : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant(),
                text?.Length ?? 0, busy ? Array.Empty<string>() : _clipboard.GetFormats(), now, owner) { Busy = busy };
        }

        var project = _projects.Resolve(source, null, options.ExplicitProjectId);
        var target = source is null
            ? new ReturnTarget(null, "unknown", null, Confidence.Unknown)
            : new ReturnTarget(source, InferSourceKind(source.ProcessName), null, Confidence.Verified);

        var snap = new ContextSnapshot(Guid.NewGuid().ToString("N")[..12], now, source, clip, null, project, target, null);
        _snapshots[snap.SnapshotId] = snap;
        _order.Enqueue(snap.SnapshotId);
        while (_order.Count > 32 && _order.TryDequeue(out var old)) _snapshots.TryRemove(old, out _);
        return Task.FromResult(snap);
    }

    public Task<bool> VerifyReturnTargetAsync(ReturnTarget target, CancellationToken cancellationToken)
    {
        if (target.Window is null || target.Confidence < Confidence.Verified) return Task.FromResult(false);
        return Task.FromResult(_windows.IsAlive(target.Window.Hwnd, target.Window.ProcessId, target.Window.ProcessStartTicks));
    }

    public async Task<bool> ActivateAsync(ReturnTarget target, CancellationToken cancellationToken)
    {
        if (!await VerifyReturnTargetAsync(target, cancellationToken).ConfigureAwait(false)) return false;
        return _windows.Activate(target.Window!.Hwnd);
    }

    public ReturnTarget ExplicitTarget(long hwnd)
    {
        var w = _windows.Get(hwnd);
        return w is null || w.ProcessId == _windows.OwnProcessId
            ? new ReturnTarget(null, "unknown", null, Confidence.Unknown)
            : new ReturnTarget(w, InferSourceKind(w.ProcessName), null, Confidence.Explicit);
    }

    public IReadOnlyList<WindowRef> ListWindows() => _windows.ListTopLevel();

    public static string InferSourceKind(string process) => process.ToLowerInvariant() switch
    {
        "windowsterminal" or "powershell" or "pwsh" or "cmd" or "conhost" or "openconsole" or "wt" => "terminal",
        "claude" => "claude-code",
        "codex" => "codex",
        "code" or "cursor" or "devenv" => "editor",
        "chrome" or "msedge" or "firefox" or "brave" or "opera" => "browser-chat",
        _ => "unknown",
    };
}
