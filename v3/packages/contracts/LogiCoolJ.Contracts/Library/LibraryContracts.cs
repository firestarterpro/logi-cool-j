using System.Text.Json;
using System.Text.Json.Serialization;

namespace LogiCoolJ.Contracts.Library;

// Action Library model (ACTION_LIBRARY_ARCHITECTURE.md, locked 2026-12-01). Field names and enum wire values match
// the census schema `action-library.schema.json` so census records load without translation.
// Catalogue metadata (LibraryAction / LibraryRecipe) is separate from execution (ActionBinding), per lock D9.

public static class ActionCategories
{
    public const string OpenNavigate = "Open / Navigate";
    public const string CopyPastePrompt = "Copy / Paste Prompt";
    public const string DirectAction = "Direct Action";
    public const string MacroRecipe = "Macro / Recipe";
    public const string AiQueryTransform = "AI Query / Transform";
    public const string SelectQuery = "Select / Query";
    public const string EditCreate = "Edit / Create";
    public const string ReviewApproval = "Review / Approval";
    public const string StatusLiveState = "Status / Live State";
    public const string ContextMode = "Context / Mode";

    public static readonly IReadOnlyList<string> All = new[]
    {
        OpenNavigate, CopyPastePrompt, DirectAction, MacroRecipe, AiQueryTransform,
        SelectQuery, EditCreate, ReviewApproval, StatusLiveState, ContextMode,
    };
}

/// <summary>Wire values: read, local-write, git-write, server-write, deploy, sensitive, destructive-prohibited.</summary>
public static class Risks
{
    public const string Read = "read";
    public const string LocalWrite = "local-write";
    public const string GitWrite = "git-write";
    public const string ServerWrite = "server-write";
    public const string Deploy = "deploy";
    public const string Sensitive = "sensitive";
    public const string DestructiveProhibited = "destructive-prohibited";
}

/// <summary>Wire values: none, review, approve, typed confirmation.</summary>
public static class Confirmations
{
    public const string None = "none";
    public const string Review = "review";
    public const string Approve = "approve";
    public const string TypedConfirmation = "typed confirmation";
}

/// <summary>Wire values: working, candidate, needs-proof, obsolete, retired.</summary>
public static class Readiness
{
    public const string Working = "working";
    public const string Candidate = "candidate";
    public const string NeedsProof = "needs-proof";
    public const string Obsolete = "obsolete";
    public const string Retired = "retired";
}

/// <summary>Type: project-file | registry-record | runtime-observation | owner-decision. Path is repo-relative.</summary>
public sealed record Evidence(
    [property: JsonPropertyName("projectId")] string ProjectId,
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("locator")] string Locator,
    [property: JsonPropertyName("type")] string Type);

public sealed record ImplementationState(
    [property: JsonPropertyName("state")] string State,
    [property: JsonPropertyName("detail")] string Detail,
    [property: JsonPropertyName("legacyWrapperProjectId")] string? LegacyWrapperProjectId);

public sealed record DisplayHints(
    [property: JsonPropertyName("icon")] string? Icon,
    [property: JsonPropertyName("colorToken")] string? ColorToken,
    [property: JsonPropertyName("label")] string? Label,
    [property: JsonPropertyName("badge")] string? Badge,
    [property: JsonPropertyName("liveStateMapping")] string? LiveStateMapping);

public sealed record LibraryAction
{
    [JsonPropertyName("id")] public required string Id { get; init; }
    [JsonPropertyName("name")] public required string Name { get; init; }
    [JsonPropertyName("description")] public string Description { get; init; } = "";
    [JsonPropertyName("category")] public required string Category { get; init; }
    [JsonPropertyName("secondaryCategories")] public IReadOnlyList<string> SecondaryCategories { get; init; } = Array.Empty<string>();
    [JsonPropertyName("providerId")] public required string ProviderId { get; init; }
    [JsonPropertyName("ownerProjectId")] public string? OwnerProjectId { get; init; }
    [JsonPropertyName("intendedFutureOwnerProjectId")] public string? IntendedFutureOwnerProjectId { get; init; }
    [JsonPropertyName("implementation")] public ImplementationState? Implementation { get; init; }
    [JsonPropertyName("inputs")] public IReadOnlyList<string> Inputs { get; init; } = Array.Empty<string>();
    [JsonPropertyName("output")] public string? Output { get; init; }
    [JsonPropertyName("risk")] public required string Risk { get; init; }
    [JsonPropertyName("riskDetails")] public string? RiskDetails { get; init; }
    [JsonPropertyName("confirmation")] public required string Confirmation { get; init; }
    [JsonPropertyName("surfaces")] public IReadOnlyList<string> Surfaces { get; init; } = Array.Empty<string>();
    [JsonPropertyName("contexts")] public IReadOnlyList<string> Contexts { get; init; } = Array.Empty<string>();
    [JsonPropertyName("composable")] public bool Composable { get; init; }
    [JsonPropertyName("readiness")] public required string Readiness { get; init; }
    [JsonPropertyName("evidence")] public IReadOnlyList<Evidence> Evidence { get; init; } = Array.Empty<Evidence>();
    [JsonPropertyName("migrationNotes")] public string? MigrationNotes { get; init; }
    [JsonPropertyName("display")] public DisplayHints? Display { get; init; }
}

public sealed record RecipeStep(
    [property: JsonPropertyName("step")] int Step,
    [property: JsonPropertyName("instruction")] string Instruction,
    [property: JsonPropertyName("capabilityRefs")] IReadOnlyList<string> CapabilityRefs,
    [property: JsonPropertyName("mode")] string Mode,
    /// <summary>Step numbers this step waits for. Steps with no unmet dependencies run in parallel.</summary>
    [property: JsonPropertyName("dependsOn")] IReadOnlyList<int>? DependsOn);

public sealed record LibraryRecipe
{
    [JsonPropertyName("id")] public required string Id { get; init; }
    [JsonPropertyName("name")] public required string Name { get; init; }
    [JsonPropertyName("description")] public string Description { get; init; } = "";
    [JsonPropertyName("category")] public string Category { get; init; } = ActionCategories.MacroRecipe;
    [JsonPropertyName("secondaryCategories")] public IReadOnlyList<string> SecondaryCategories { get; init; } = Array.Empty<string>();
    [JsonPropertyName("providerId")] public required string ProviderId { get; init; }
    [JsonPropertyName("ownerProjectId")] public string? OwnerProjectId { get; init; }
    [JsonPropertyName("risk")] public required string Risk { get; init; }
    [JsonPropertyName("confirmation")] public required string Confirmation { get; init; }
    [JsonPropertyName("readiness")] public required string Readiness { get; init; }
    [JsonPropertyName("evidence")] public IReadOnlyList<Evidence> Evidence { get; init; } = Array.Empty<Evidence>();
    [JsonPropertyName("implementation")] public ImplementationState? Implementation { get; init; }
    [JsonPropertyName("requiredInputs")] public IReadOnlyList<string> RequiredInputs { get; init; } = Array.Empty<string>();
    [JsonConverter(typeof(StringOrIdObjectListConverter))]
    [JsonPropertyName("authorityProjects")] public IReadOnlyList<string> AuthorityProjects { get; init; } = Array.Empty<string>();
    [JsonPropertyName("participatingProviderIds")] public IReadOnlyList<string> ParticipatingProviderIds { get; init; } = Array.Empty<string>();
    [JsonPropertyName("deterministicSteps")] public IReadOnlyList<RecipeStep> DeterministicSteps { get; init; } = Array.Empty<RecipeStep>();
    [JsonPropertyName("aiSteps")] public IReadOnlyList<string> AiSteps { get; init; } = Array.Empty<string>();
    [JsonPropertyName("prompt")] public string? Prompt { get; init; }
    [JsonPropertyName("output")] public string? Output { get; init; }
    [JsonPropertyName("resultMode")] public string? ResultMode { get; init; }
    [JsonPropertyName("approvalBoundaries")] public string? ApprovalBoundaries { get; init; }
    [JsonPropertyName("failureBehavior")] public string? FailureBehavior { get; init; }
}

public sealed record ProviderRecord(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("kind")] string Kind,          // system | project | tool | web | recipe | logi
    [property: JsonPropertyName("ownerProjectId")] string? OwnerProjectId,
    [property: JsonPropertyName("adapter")] string Adapter,     // adapter type name registered in the runtime
    [property: JsonPropertyName("settings")] IReadOnlyDictionary<string, string>? Settings); // never secrets; use SecretRef

public sealed record CollectionRecord(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("actionIds")] IReadOnlyList<string> ActionIds);

/// <summary>Execution binding for an action. Kinds are listed in BindingKinds; Parameters are typed by kind.</summary>
public sealed record ActionBinding(
    [property: JsonPropertyName("actionId")] string ActionId,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("parameters")] IReadOnlyDictionary<string, string> Parameters);

public static class BindingKinds
{
    /// <summary>Start a program or document. Parameters: path, args?, workingDirectory?, reuseWindowMatch?</summary>
    public const string Launch = "launch";
    /// <summary>Open a URL in the default browser. Parameters: url</summary>
    public const string Url = "url";
    /// <summary>Put a fixed prompt or template on the clipboard. Parameters: templateId | text</summary>
    public const string CopyPrompt = "copy-prompt";
    /// <summary>Owner-allowlisted fixed read-only routine; the only kind that may run without staging. Parameters: routineId</summary>
    public const string Routine = "routine";
    /// <summary>Runtime built-in such as mastershell.capture, workspace.open, forge.transform, catcher.return. Parameters: builtin, ...</summary>
    public const string Builtin = "builtin";
    /// <summary>Run a library recipe. Parameters: recipeId</summary>
    public const string Recipe = "recipe";
    /// <summary>Delegate to a provider adapter capability. Parameters: providerId, capability, ...</summary>
    public const string Provider = "provider";
}

/// <summary>Fixed read-only routine (lock D13). ScriptPath is absolute and owner-reviewed; parameters are typed and validated.</summary>
public sealed record AllowlistedRoutine(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("shell")] string Shell,
    [property: JsonPropertyName("scriptPath")] string ScriptPath,
    [property: JsonPropertyName("scriptSha256")] string ScriptSha256,
    [property: JsonPropertyName("parameters")] IReadOnlyList<RoutineParameter> Parameters,
    [property: JsonPropertyName("workingDirectory")] string? WorkingDirectory,
    [property: JsonPropertyName("timeoutSeconds")] int TimeoutSeconds);

public sealed record RoutineParameter(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("type")] string Type,          // string | int | bool | projectId | enum
    [property: JsonPropertyName("allowedValues")] IReadOnlyList<string>? AllowedValues,
    [property: JsonPropertyName("pattern")] string? Pattern);


/// <summary>
/// Reads a list whose items are either plain id strings or objects carrying an id (census recipes emit objects such as
/// {"projectId":"x","role":"..."}). The id is taken from id, projectId, project or name, in that order. Writes plain strings.
/// </summary>
public sealed class StringOrIdObjectListConverter : JsonConverter<IReadOnlyList<string>>
{
    public override IReadOnlyList<string> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var list = new List<string>();
        if (reader.TokenType == JsonTokenType.Null) return list;
        using var doc = JsonDocument.ParseValue(ref reader);
        var root = doc.RootElement;
        if (root.ValueKind == JsonValueKind.String) { if (root.GetString() is { Length: > 0 } one) list.Add(one); return list; }
        if (root.ValueKind != JsonValueKind.Array) return list;
        foreach (var el in root.EnumerateArray())
        {
            if (el.ValueKind == JsonValueKind.String) { if (el.GetString() is { Length: > 0 } s) list.Add(s); }
            else if (el.ValueKind == JsonValueKind.Object)
                foreach (var key in new[] { "id", "projectId", "project", "name" })
                    if (el.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } id) { list.Add(id); break; }
        }
        return list;
    }

    public override void Write(Utf8JsonWriter writer, IReadOnlyList<string> value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (var v in value) writer.WriteStringValue(v);
        writer.WriteEndArray();
    }
}
