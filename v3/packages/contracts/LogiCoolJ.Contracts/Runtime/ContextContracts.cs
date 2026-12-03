namespace LogiCoolJ.Contracts.Runtime;

// Context Snapshot, Clipboard Snapshot, Project Resolver, Window and Source Resolver, Return Target.
// Clipboard and window text are untrusted input. Snapshots are taken on demand only (never polled).

public sealed record WindowRef(
    long Hwnd,
    int ProcessId,
    string ProcessName,
    string Title,
    DateTimeOffset ObservedAt)
{
    /// <summary>UTC ticks when the owning process started. Guards against a recycled process id binding the wrong window.</summary>
    public long? ProcessStartTicks { get; init; }
}

/// <summary>Text is held in memory; persisted copies go through the privacy router (redacted when sensitive).</summary>
public sealed record ClipboardSnapshot(
    string SnapshotId,
    string? Text,
    string Sha256,
    int Length,
    IReadOnlyList<string> Formats,
    DateTimeOffset CapturedAt,
    WindowRef? OwnerWindow)
{
    /// <summary>True when the clipboard could not be opened (another app holds it), which is different from an empty clipboard.</summary>
    public bool Busy { get; init; }
}

public enum Confidence { Unknown, Guessed, Verified, Explicit }

public sealed record ProjectRef(string ProjectId, string Name, string? RootPath, string? DefaultShell);

public sealed record ProjectResolution(
    ProjectRef? Project,
    Confidence Confidence,
    string Reason,
    IReadOnlyList<ProjectRef> Candidates);

/// <summary>Where a result can go back to. Verified means the same window and process still exist.</summary>
public sealed record ReturnTarget(
    WindowRef? Window,
    string? SourceKind,       // e.g. "claude-code", "codex", "browser-chat", "terminal", "unknown"
    string? ConversationRef,  // only when verifiable
    Confidence Confidence);

public sealed record ContextSnapshot(
    string SnapshotId,
    DateTimeOffset CapturedAt,
    WindowRef? Foreground,
    ClipboardSnapshot? Clipboard,
    string? SelectedText,
    ProjectResolution Project,
    ReturnTarget ReturnTarget,
    string? Mode);

public interface IContextService
{
    Task<ContextSnapshot> CaptureAsync(ContextCaptureOptions options, CancellationToken cancellationToken);
    Task<bool> VerifyReturnTargetAsync(ReturnTarget target, CancellationToken cancellationToken);
    /// <summary>Focus the target window. Only called from a deliberate owner action.</summary>
    Task<bool> ActivateAsync(ReturnTarget target, CancellationToken cancellationToken);
}

public sealed record ContextCaptureOptions(bool IncludeClipboard, bool IncludeSelection, string? ExplicitProjectId);

public interface IProjectResolver
{
    IReadOnlyList<ProjectRef> Projects { get; }
    ProjectResolution Resolve(WindowRef? foreground, string? path, string? explicitProjectId);
}
