namespace LogiCoolJ.Contracts.Runtime;

/// <summary>
/// Consumer side of the High Templar integration contract. High Templar owns dictation state, transcripts, transformations,
/// insertion, history and diagnostics; Logi Cool J owns device inputs, feedback, mappings, presentation and reconnection.
/// Transcript text, audio and keys never cross this boundary into Logi Cool J logs, diagnostics, history or persisted state.
/// </summary>
public static class HighTemplarContract
{
    /// <summary>The contract version this consumer expects.</summary>
    public const string Version = "1.0";
    /// <summary>Longest transcript summary a tile may carry (summaries are sensitive and short).</summary>
    public const int MaxSummaryLength = 40;
    public const int MaxRecentTranscripts = 3;
}

/// <summary>Command names, exactly as the contract spells them.</summary>
public static class HighTemplarCommands
{
    public const string RecordToggle = "record.toggle";
    public const string RecordHoldStart = "record.hold.start";
    public const string RecordHoldStop = "record.hold.stop";
    public const string ModeList = "mode.list";
    public const string ModeSelect = "mode.select";
    public const string TranscriptRecentList = "transcript.recent.list";
    public const string TranscriptSelect = "transcript.select";
    public const string TranscriptTransform = "transcript.transform";
    public const string TranscriptCopy = "transcript.copy";
    public const string TranscriptInsert = "transcript.insert";
    public const string AppOpen = "app.open";
    public const string LogsOpen = "logs.open";

    public static readonly string[] All =
    {
        RecordToggle, RecordHoldStart, RecordHoldStop, ModeList, ModeSelect, TranscriptRecentList,
        TranscriptSelect, TranscriptTransform, TranscriptCopy, TranscriptInsert, AppOpen, LogsOpen,
    };
}

/// <summary>Event names High Templar publishes to the consumer.</summary>
public static class HighTemplarEvents
{
    public const string ServiceAvailability = "service.availability";
    public const string ContractVersion = "contract.version";
    public const string DictationState = "dictation.state";
    public const string ModeCurrent = "mode.current";
    public const string TranscriptActive = "transcript.active";
    public const string TranscriptRecent = "transcript.recent";
    public const string TranscriptSelection = "transcript.selection";
    public const string InsertionResult = "insertion.result";
    public const string Failure = "failure";
    public const string VersionMismatch = "connection.version-mismatch";
}

public enum HighTemplarConnection { Unavailable, Connecting, Connected, VersionMismatch, Stale }

public enum HighTemplarDictationState { Unknown, Idle, Recording, Processing, Ready, Failed }

public enum HighTemplarFailureReason
{
    Unavailable, VersionMismatch, Stale, Timeout, Busy, NotRecording, NoModes, NoTranscript, NoSelection, Rejected, InsertFailed, Unsupported, Unknown,
}

/// <summary>Structured failure. Code and Detail are short machine/UI strings and never carry transcript text.</summary>
public sealed record HighTemplarFailure(HighTemplarFailureReason Reason, string? Code = null, string? Detail = null);

public sealed record HighTemplarCommandResult(bool Success, HighTemplarFailure? Failure = null)
{
    public static HighTemplarCommandResult Ok { get; } = new(true);
    public static HighTemplarCommandResult Fail(HighTemplarFailureReason reason, string? code = null, string? detail = null) => new(false, new HighTemplarFailure(reason, code, detail));
}

public sealed record HighTemplarMode(string Id, string Name);

/// <summary>Short, sensitive summary of a transcript. Held in memory only: never persisted, never logged.</summary>
public sealed record HighTemplarTranscriptSummary(string Id, string Summary, DateTimeOffset? CapturedAt);

public sealed record HighTemplarInsertionResult(bool Success, string? TranscriptId, DateTimeOffset At, HighTemplarFailure? Failure);

/// <summary>Everything the consumer knows about High Templar state. Immutable; replaced as a whole on every change.</summary>
public sealed record HighTemplarSnapshot(
    bool ServiceAvailable,
    string? ContractVersion,
    HighTemplarDictationState Dictation,
    string? CurrentModeId,
    IReadOnlyList<HighTemplarMode> Modes,
    string? ActiveTranscriptId,
    IReadOnlyList<HighTemplarTranscriptSummary> Recent,
    string? SelectedTranscriptId,
    HighTemplarInsertionResult? LastInsertion,
    HighTemplarFailure? LastFailure)
{
    public static HighTemplarSnapshot Empty { get; } = new(false, null, HighTemplarDictationState.Unknown, null,
        Array.Empty<HighTemplarMode>(), null, Array.Empty<HighTemplarTranscriptSummary>(), null, null, null);
}

/// <summary>Connection view for tiles, the Dashboard and diagnostics. Carries no transcript content.</summary>
public sealed record HighTemplarStatus(
    HighTemplarConnection Connection,
    string ConsumerVersion,
    string? PeerVersion,
    DateTimeOffset? LastObservedAt,
    int? AgeSeconds,
    HighTemplarFailure? Failure);

public sealed record HighTemplarVersionResult(bool Compatible, string ConsumerVersion, string? PeerVersion);

public static class HighTemplarVersioning
{
    /// <summary>Compatible when both parse as major.minor and the major versions match.</summary>
    public static HighTemplarVersionResult Negotiate(string? peerVersion, string consumerVersion = HighTemplarContract.Version)
    {
        var ok = TryMajor(peerVersion, out var p) && TryMajor(consumerVersion, out var c) && p == c;
        return new HighTemplarVersionResult(ok, consumerVersion, peerVersion);
    }

    private static bool TryMajor(string? v, out int major)
    {
        major = 0;
        if (string.IsNullOrWhiteSpace(v)) return false;
        var head = v.Split('.')[0];
        return int.TryParse(head, out major);
    }
}

/// <summary>Result of the transport handshake.</summary>
public sealed record HighTemplarHandshake(bool Available, string? PeerVersion, string? Detail = null);

/// <summary>
/// Seam for the real transport (named pipe or another local mechanism; decided by High Templar's transport spike).
/// A transport only moves commands and pushes snapshots; connection state, versions and backoff live in the service.
/// </summary>
public interface IHighTemplarTransport : IAsyncDisposable
{
    Task<HighTemplarHandshake> ConnectAsync(CancellationToken cancellationToken);
    Task<HighTemplarCommandResult> SendAsync(string command, IReadOnlyDictionary<string, string>? arguments, CancellationToken cancellationToken);
    /// <summary>Raised for every state update from High Templar (also acts as the liveness heartbeat).</summary>
    event EventHandler<HighTemplarSnapshot>? SnapshotReceived;
    /// <summary>Raised when the link drops.</summary>
    event EventHandler? Disconnected;
}

/// <summary>What Logi Cool J builtins and the Dashboard use. Command methods map 1:1 to the contract commands.</summary>
public interface IHighTemplarClient
{
    HighTemplarSnapshot Snapshot { get; }
    HighTemplarStatus Status { get; }
    event EventHandler? Changed;

    Task<HighTemplarCommandResult> RecordToggleAsync(CancellationToken cancellationToken);
    Task<HighTemplarCommandResult> RecordHoldStartAsync(CancellationToken cancellationToken);
    Task<HighTemplarCommandResult> RecordHoldStopAsync(CancellationToken cancellationToken);
    Task<HighTemplarCommandResult> ListModesAsync(CancellationToken cancellationToken);
    Task<HighTemplarCommandResult> SelectModeAsync(string modeId, CancellationToken cancellationToken);
    Task<HighTemplarCommandResult> ListRecentTranscriptsAsync(CancellationToken cancellationToken);
    Task<HighTemplarCommandResult> SelectTranscriptAsync(string transcriptId, CancellationToken cancellationToken);
    Task<HighTemplarCommandResult> TransformTranscriptAsync(string transcriptId, string? transformId, CancellationToken cancellationToken);
    Task<HighTemplarCommandResult> CopyTranscriptAsync(string transcriptId, CancellationToken cancellationToken);
    Task<HighTemplarCommandResult> InsertTranscriptAsync(string transcriptId, CancellationToken cancellationToken);
    Task<HighTemplarCommandResult> OpenAppAsync(string? transcriptId, CancellationToken cancellationToken);
    Task<HighTemplarCommandResult> OpenLogsAsync(CancellationToken cancellationToken);
}
