namespace LogiCoolJ.Contracts.Runtime;

// Staging Transaction, Approval and Execution Boundary, Result Capture (lock D11-D13).
// A staged command is inert. Nothing in this file dispatches text to a terminal.

public static class Shells
{
    /// <summary>Windows PowerShell 5.1 (powershell.exe). Owner default.</summary>
    public const string WindowsPowerShell = "powershell-5.1";
    /// <summary>PowerShell 7 (pwsh.exe). Only when the command, action or project explicitly requires it.</summary>
    public const string PowerShell7 = "pwsh-7";
    public const string Cmd = "cmd";
}

public enum StagingState { Draft, Staged, Approved, Running, Succeeded, Failed, Cancelled, Expired, Invalidated }

public enum StagingOrigin { Clipboard, Selection, Routine, Recipe, Manual }

public sealed record StagedCommand(
    string Text,
    string Shell,
    string? ShellReason,          // why this shell (explicit #Requires, action, project, default)
    string? WorkingDirectory,
    string? ProjectId,
    ReturnTarget ReturnTarget);

public sealed record Blocker(string Code, string Message); // e.g. unknown-directory, unknown-shell, conflicting-project

public sealed record StagingTransaction(
    string TransactionId,
    int Revision,
    StagingOrigin Origin,
    StagedCommand Command,
    string Fingerprint,                     // SHA-256 over Text, Shell, WorkingDirectory, ProjectId, ReturnTarget, Revision
    StagingState State,
    IReadOnlyList<Blocker> Blockers,        // Run is impossible while any blocker remains
    IReadOnlyList<string> ClassificationNotes, // advisory only; never grants execution
    string? ContextSnapshotId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset ExpiresAt);

public sealed record ApprovalGrant(
    string TransactionId,
    string Fingerprint,
    string GrantedVia,          // "dashboard-run" | "hardware-choose" | "routine-allowlist"
    DateTimeOffset GrantedAt,
    DateTimeOffset ExpiresAt);

public sealed record ExecutionRequest(string TransactionId, ApprovalGrant Grant, TimeSpan Timeout, int MaxOutputBytes);

public sealed record ResultCapture(
    string TransactionId,
    int? ExitCode,
    bool TimedOut,
    bool Cancelled,
    string StdoutPreview,
    string StderrPreview,
    bool Truncated,
    long TotalOutputBytes,
    TimeSpan Duration,
    DateTimeOffset FinishedAt,
    string? FullOutputPath);    // under %LOCALAPPDATA%\LogiCoolJ\history, redacted when sensitive

public interface IStagingService
{
    Task<StagingTransaction> StageAsync(StagingOrigin origin, StagedCommand command, string? contextSnapshotId, CancellationToken cancellationToken);
    /// <summary>Any edit bumps Revision and Fingerprint and voids existing grants.</summary>
    Task<StagingTransaction> EditAsync(string transactionId, StagedCommand command, CancellationToken cancellationToken);
    Task<ApprovalGrant> ApproveAsync(string transactionId, string fingerprint, string grantedVia, CancellationToken cancellationToken);
    Task<ResultCapture> RunAsync(ExecutionRequest request, CancellationToken cancellationToken);
    Task CancelAsync(string transactionId, CancellationToken cancellationToken);
    Task<StagingTransaction?> GetAsync(string transactionId, CancellationToken cancellationToken);
    Task<IReadOnlyList<StagingTransaction>> ListActiveAsync(CancellationToken cancellationToken);
    /// <summary>Prepares a terminal in the working directory and puts the command on the clipboard. Never types or dispatches it.</summary>
    Task OpenInTerminalAsync(string transactionId, CancellationToken cancellationToken);
}

public interface IRoutineRunner
{
    /// <summary>Runs an allowlisted routine immediately after verifying its script hash and typed parameters.</summary>
    Task<ResultCapture> RunRoutineAsync(string routineId, IReadOnlyDictionary<string, string> parameters, CancellationToken cancellationToken);
}
