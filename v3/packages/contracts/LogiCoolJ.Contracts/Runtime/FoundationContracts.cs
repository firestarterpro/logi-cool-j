namespace LogiCoolJ.Contracts.Runtime;

// Privacy Router, Workspace Manager, Completion/Event Engine, Transformation Engine, Providers, Diagnostics,
// and the invocation entry point shared by hardware, Dashboard and recipes.

// ---------- Privacy ----------

public enum PrivacyRoute { Local, LocalRedacted, OutboundReviewed, Blocked }

public enum Sensitivity { Public, Normal, Confidential, Secret, Uncertain }

public sealed record PrivacyFinding(string Kind, int Start, int Length); // positions only; never the matched value

public sealed record PrivacyDecision(
    Sensitivity Sensitivity,
    PrivacyRoute Route,
    IReadOnlyList<PrivacyFinding> Findings,
    string Reason,
    bool OwnerMarkedConfidential);

public interface IPrivacyRouter
{
    PrivacyDecision Classify(string text, bool ownerMarkedConfidential, string intendedDestination);
    string Redact(string text, PrivacyDecision decision);
    /// <summary>Classify as local and redact when secret or confidential. Used before anything is persisted.</summary>
    string RedactForStorage(string text);
}

// ---------- Workspace ----------

public enum WorkspaceItemKind { ProjectFolder, File, Terminal, Conversation, Tool, Url }

public enum WorkspaceItemOutcome { Pending, Reused, Opened, Missing, Failed, Skipped }

public sealed record WorkspaceItem(string ItemId, WorkspaceItemKind Kind, string Label, string Target, bool Required, int Order);

public sealed record WorkspaceIntent(string WorkspaceId, string ProjectId, IReadOnlyList<WorkspaceItem> Items);

public sealed record WorkspaceItemResult(string ItemId, WorkspaceItemOutcome Outcome, WindowRef? Window, string? Detail, TimeSpan Elapsed);

public sealed record WorkspaceReport(string WorkspaceId, string ProjectId, IReadOnlyList<WorkspaceItemResult> Items, bool Complete, DateTimeOffset FinishedAt);

public interface IWorkspaceManager
{
    IReadOnlyList<WorkspaceIntent> Workspaces { get; }
    /// <summary>Resolves once, prepares independent items in parallel, reuses verified windows, reports partial success.</summary>
    Task<WorkspaceReport> PrepareAsync(string workspaceId, IProgress<WorkspaceItemResult>? progress, CancellationToken cancellationToken);
}

// ---------- Completion / events ----------

public enum CompletionKind { Completed, Failed, NeedsInput, Stale, Unavailable }

public sealed record CompletionEvent(
    string EventId,
    string SourceTool,          // e.g. "claude-code"
    CompletionKind Kind,
    string DedupeKey,           // source + session + turn/notification identity
    string? SessionId,
    string? ProjectId,
    string? WorkingDirectory,
    string? Summary,            // short, privacy-routed; never a transcript
    WindowRef? Window,
    DateTimeOffset OccurredAt,
    DateTimeOffset ReceivedAt);

public sealed record CompletionSourceHealth(string SourceTool, bool Available, DateTimeOffset? LastObservedAt, string? Detail);

public interface ICompletionEngine
{
    IReadOnlyList<CompletionEvent> Active { get; }
    IReadOnlyList<CompletionSourceHealth> Sources { get; }
    event EventHandler<CompletionEvent>? EventAccepted; // after dedupe and correlation
    Task AcknowledgeAsync(string eventId, CancellationToken cancellationToken);
    /// <summary>Deliberate owner action: activate the correlated window or offer the closest verified target.</summary>
    Task<bool> ReturnToWorkAsync(string eventId, CancellationToken cancellationToken);
}

// ---------- Transformation ----------

public enum TransformEngineKind { Deterministic, LocalAi, CloudAi }

public sealed record TransformTemplate(string TemplateId, string Name, string Description, TransformEngineKind Engine, string? ActionId);

public sealed record TransformRequest(string RequestId, string TemplateId, string InputText, string InputSourceSnapshotId, bool OwnerMarkedConfidential);

public sealed record TransformResult(
    string RequestId,
    string TemplateId,
    string OriginalText,        // preserved for comparison and recovery
    string OutputText,
    TransformEngineKind Engine,
    PrivacyRoute Route,
    string RouteLabel,          // human-readable route shown with every result
    IReadOnlyList<string> Notes,
    DateTimeOffset CreatedAt);

public interface ITransformEngine
{
    IReadOnlyList<TransformTemplate> Templates { get; }
    Task<TransformResult> TransformAsync(TransformRequest request, CancellationToken cancellationToken);
}

// ---------- Providers ----------

public enum ProviderAvailability { Available, Degraded, Unavailable, Unknown }

public sealed record ProviderHealth(string ProviderId, ProviderAvailability Availability, DateTimeOffset? LastObservedAt, string? Detail, string? Source);

public sealed record ProviderInvocation(string ProviderId, string Capability, IReadOnlyDictionary<string, string> Parameters);

public sealed record ProviderResult(bool Success, string? Output, string? Error, PrivacyRoute Route);

public interface IProviderAdapter
{
    string ProviderId { get; }
    IReadOnlyList<string> Capabilities { get; }
    Task<ProviderHealth> CheckHealthAsync(CancellationToken cancellationToken);
    /// <summary>Read-only or proposal capabilities only. Consequential work routes to the owning authority's approval flow.</summary>
    Task<ProviderResult> InvokeAsync(ProviderInvocation invocation, CancellationToken cancellationToken);
}

/// <summary>Credential-authority-backed secret access. Values never leave the call site: no logs, staging, prompts or renders.</summary>
public interface ISecretBroker
{
    Task<bool> IsAvailableAsync(CancellationToken cancellationToken);
    Task<T> UseSecretAsync<T>(string secretRef, Func<ReadOnlyMemory<char>, Task<T>> use, CancellationToken cancellationToken);
}

// ---------- Invocation ----------

public enum InvocationSource { Keypad, Dialpad, Dashboard, Recipe, Routine, Test, Keyboard, Mouse }

public sealed record InvocationRequest(string ActionId, InvocationSource Source, IReadOnlyDictionary<string, string>? Arguments, string? ContextSnapshotId);

public enum InvocationOutcome { Done, Staged, NeedsReview, Blocked, Failed, Unavailable }

public sealed record InvocationResult(string ActionId, InvocationOutcome Outcome, string Message, string? TransactionId, string? ResultRef);

public interface IActionInvoker
{
    Task<InvocationResult> InvokeAsync(InvocationRequest request, CancellationToken cancellationToken);
}

// ---------- Diagnostics ----------

public enum DiagnosticLevel { Info, Warning, Error }

public sealed record DiagnosticEvent(
    string EventId,
    DateTimeOffset At,
    DiagnosticLevel Level,
    string Component,
    string Code,
    string Message,             // privacy-routed; never secrets or raw clipboard
    string? RecoveryActionId);

public interface IDiagnostics
{
    void Record(DiagnosticEvent diagnosticEvent);
    IReadOnlyList<DiagnosticEvent> Recent(int max);
}
