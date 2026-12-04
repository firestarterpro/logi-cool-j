using LogiCoolJ.Contracts.Hardware;
using LogiCoolJ.Contracts.Library;
using LogiCoolJ.Contracts.Runtime;

namespace LogiCoolJ.Runtime.Profile;

/// <summary>Registered project (projects.json). RootPath is owner data and lives only in the private profile.</summary>
public sealed record ProjectRecord(
    string Id,
    string Name,
    string? RootPath,
    string? DefaultShell,
    IReadOnlyList<string>? Aliases,
    IReadOnlyList<string>? TitleHints);

public sealed class RuntimeSettings
{
    public int StagingExpiryMinutes { get; set; } = 10;
    public int DefaultTimeoutSeconds { get; set; } = 60;
    public int MaxOutputBytes { get; set; } = 64 * 1024;
    public string? DefaultShell { get; set; }
    /// <summary>Minutes before an unacknowledged completion is shown as stale.</summary>
    public int CompletionStaleMinutes { get; set; } = 30;
    /// <summary>Hours without any event before the completion source is reported unavailable.</summary>
    public int CompletionSourceStaleHours { get; set; } = 24;
    public bool CompletionIncludeSubagents { get; set; }
    /// <summary>Editor used for workspace files (default: the Windows default app).</summary>
    public string? EditorPath { get; set; }
}

public sealed class PrivacySettings
{
    /// <summary>v1 ships with no outbound route enabled.</summary>
    public bool OutboundEnabled { get; set; }
    public List<string> ConfidentialProjectIds { get; set; } = new();
    /// <summary>Owner regexes that mark text confidential (validated on load).</summary>
    public List<string> ConfidentialPatterns { get; set; } = new();
}

public sealed record ProfileIssue(string File, string Severity, string Message, string? Location);

public sealed record ProfileData(
    IReadOnlyList<LibraryAction> Actions,
    IReadOnlyList<LibraryRecipe> Recipes,
    IReadOnlyList<ActionBinding> Bindings,
    IReadOnlyList<AllowlistedRoutine> Routines,
    IReadOnlyList<ProjectRecord> Projects,
    IReadOnlyList<ProviderRecord> Providers,
    HardwareProfile Hardware,
    PrivacySettings Privacy,
    RuntimeSettings Settings,
    IReadOnlyList<ProfileIssue> Issues,
    DateTimeOffset LoadedAt)
{
    public IReadOnlyList<WorkspaceIntent> Workspaces { get; init; } = Array.Empty<WorkspaceIntent>();
    /// <summary>Optional input.json (first-party keyboard/mouse layer). Null when absent or malformed.</summary>
    public LogiCoolJ.Contracts.Input.InputProfile? Input { get; init; }
    public LibraryAction? FindAction(string id) => Actions.FirstOrDefault(a => a.Id == id);
    public LibraryRecipe? FindRecipe(string id) => Recipes.FirstOrDefault(r => r.Id == id);
    public ActionBinding? FindBinding(string actionId) => Bindings.FirstOrDefault(b => b.ActionId == actionId);
    public AllowlistedRoutine? FindRoutine(string id) => Routines.FirstOrDefault(r => r.Id == id);
    public ProjectRecord? FindProject(string id) => Projects.FirstOrDefault(p => p.Id == id);
}
