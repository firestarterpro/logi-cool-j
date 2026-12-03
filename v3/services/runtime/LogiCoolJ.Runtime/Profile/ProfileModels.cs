using LogiCoolJ.Contracts.Hardware;
using LogiCoolJ.Contracts.Library;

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
    public LibraryAction? FindAction(string id) => Actions.FirstOrDefault(a => a.Id == id);
    public LibraryRecipe? FindRecipe(string id) => Recipes.FirstOrDefault(r => r.Id == id);
    public ActionBinding? FindBinding(string actionId) => Bindings.FirstOrDefault(b => b.ActionId == actionId);
    public AllowlistedRoutine? FindRoutine(string id) => Routines.FirstOrDefault(r => r.Id == id);
    public ProjectRecord? FindProject(string id) => Projects.FirstOrDefault(p => p.Id == id);
}
