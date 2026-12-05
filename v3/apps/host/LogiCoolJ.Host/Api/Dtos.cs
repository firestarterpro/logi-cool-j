using LogiCoolJ.Contracts.Hardware;
using LogiCoolJ.Contracts.Library;
using LogiCoolJ.Contracts.Runtime;
using LogiCoolJ.Runtime.Profile;

namespace LogiCoolJ.Host.Api;

// Wire types for the loopback Dashboard API. camelCase JSON, enums as camelCase strings. The TypeScript mirror is
// v3/packages/ui/src/api-types.ts. Keep the two in step.

public sealed record InvokeBody(string ActionId, Dictionary<string, string>? Arguments)
{
    /// <summary>From POST /api/actions/review: proves the owner saw the review step for this action.</summary>
    public string? ConfirmationNonce { get; init; }
    /// <summary>For typed confirmation: the owner types the action id.</summary>
    public string? TypedPhrase { get; init; }
}
public sealed record InputEnabledBody(bool Enabled);
public sealed record AppSettingsBody(bool? CloseToTray);
public sealed record LogitechClosedBody(bool Closed);
public sealed record ReviewBody(string ActionId);
public sealed record ReviewDto(string ActionId, bool Required, bool Typed, string? Nonce, string? Phrase, string Risk, string Confirmation);
public sealed record CaptureBody(string? ProjectId, string? WorkingDirectory, string? Shell);
public sealed record StageBody(string Text, string? WorkingDirectory, string? ProjectId, string? Shell, long? ReturnHwnd);
public sealed record EditBody(string Text, string? WorkingDirectory, string? ProjectId, string? Shell, long? ReturnHwnd, bool? KeepReturnTarget);
public sealed record FingerprintBody(string Fingerprint);
public sealed record SlotBody(string ViewId, int TileIndex, string? ActionId, string? Role, string? Label, string? Icon);
public sealed record HardwareInputBody(string Device, string ControlKind, int Index, string Gesture, int? Delta);
public sealed record DeviceBody(string Kind);

public sealed record DeviceDto(string DeviceId, string Kind, string Name, string State, int? BatteryPercent, bool? Charging, string? Detail, DateTimeOffset ObservedAt);
public sealed record ProviderDto(string ProviderId, string Name, string Kind, string Availability, DateTimeOffset? LastObservedAt, string? Detail, string? Source);
public sealed record PrivacyStateDto(bool OutboundEnabled, string DefaultRoute, int ConfidentialPatterns, string Statement);
public sealed record CountsDto(int Actions, int Recipes, int Bindings, int Routines, int Projects, int Providers);
public sealed record ProfileStateDto(int Errors, int Warnings, DateTimeOffset LoadedAt, IReadOnlyList<ProfileIssue> Issues);

public sealed record StateDto(
    string Version, string HardwareMode, IReadOnlyList<string> LogitechProcesses, bool CanTakeOver, string DataRoot, bool Offline, string NetworkPolicy,
    IReadOnlyList<DeviceDto> Devices, IReadOnlyList<ProviderDto> Providers, PrivacyStateDto Privacy,
    CountsDto Counts, ProfileStateDto Profile, int StagingActive, int StagingNeedsReview, string HardwareView, IReadOnlyList<string> ViewStack)
{
    public LogiCoolJ.Runtime.Diagnostics.DataRootInfo? DataRootInfo { get; init; }
    public bool HardwareReleased { get; init; }
}

public sealed record LibraryDto(
    IReadOnlyList<LibraryAction> Actions, IReadOnlyList<LibraryRecipe> Recipes, IReadOnlyList<ActionBinding> Bindings,
    IReadOnlyList<AllowlistedRoutineDto> Routines, HardwareProfile Hardware, IReadOnlyList<string> NavActions);

/// <summary>Routine without the owner script path (the Dashboard shows name, shell, parameters and the hash prefix only).</summary>
public sealed record AllowlistedRoutineDto(string Id, string Name, string Shell, string ScriptName, string ScriptSha256Prefix, IReadOnlyList<RoutineParameter> Parameters, int TimeoutSeconds);

public sealed record ProjectDto(string Id, string Name, string? RootPath, string? DefaultShell);
public sealed record WindowDto(long Hwnd, int ProcessId, string ProcessName, string Title);

public sealed record PrivacyViewDto(string Sensitivity, string Route, IReadOnlyList<string> FindingKinds, string Reason);

public sealed record StagingViewDto(
    StagingTransaction Transaction, bool HasGrant, DateTimeOffset? GrantExpiresAt, ResultCapture? Result, string? ResultText,
    PrivacyViewDto Privacy, bool? ReturnTargetVerified, string Summary);

public sealed record HardwareTileDto(int Index, string? ActionId, string? Label, string? Icon, string Role, string State, string? Badge, string Png);
public sealed record HardwareDto(
    string HardwareMode, IReadOnlyList<DeviceDto> Devices, string ViewId, string Title, IReadOnlyList<string> Stack, int? SelectedTile,
    string Scope, int TileWidth, int TileHeight, IReadOnlyList<HardwareTileDto> Tiles, bool SimulatorControls);

public sealed record DiagnosticsDto(IReadOnlyList<DiagnosticEvent> Events, IReadOnlyList<object> Recovery, IReadOnlyList<ProfileIssue> ProfileIssues);
public sealed record ErrorDto(string Code, string Message);

public sealed record RetryBody(IReadOnlyList<string>? ItemIds);
public sealed record ForgeBody(string TemplateId, string? Text, bool? Confidential);
public sealed record CompletionDto(IReadOnlyList<LogiCoolJ.Runtime.Completion.CompletionItem> Items, IReadOnlyList<CompletionSourceHealth> Sources);
public sealed record WorkspaceDto(string WorkspaceId, string ProjectId, string? ProjectName, IReadOnlyList<WorkspaceItem> Items, WorkspaceReport? Report);
public sealed record ForgeDto(IReadOnlyList<TransformTemplate> Templates, TransformResult? Current, IReadOnlyList<TransformResult> History);

/// <summary>High Templar status for the Dashboard. Deliberately has no field that can hold transcript text, summaries or ids.</summary>
public sealed record HighTemplarStatusDto(
    string Connection, string ConsumerVersion, string? PeerVersion, DateTimeOffset? LastObservedAt, int? AgeSeconds,
    string? FailureReason, string? FailureCode, string Dictation, string? CurrentMode, int ModeCount, int RecentCount, bool HasSelection,
    bool? LastInsertionSucceeded, DateTimeOffset? LastInsertionAt)
{
    public static HighTemplarStatusDto From(HighTemplarStatus st, HighTemplarSnapshot s) => new(
        st.Connection.ToString(), st.ConsumerVersion, st.PeerVersion, st.LastObservedAt, st.AgeSeconds,
        st.Failure?.Reason.ToString(), st.Failure?.Code, s.Dictation.ToString(), s.Modes.FirstOrDefault(m => m.Id == s.CurrentModeId)?.Name, s.Modes.Count, s.Recent.Count,
        s.SelectedTranscriptId is not null, s.LastInsertion?.Success, s.LastInsertion?.At);
}
