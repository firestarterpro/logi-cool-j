using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using LogiCoolJ.Contracts.Hardware;
using LogiCoolJ.Contracts.Library;
using LogiCoolJ.Contracts.Runtime;
using LogiCoolJ.Runtime.Diagnostics;
using LogiCoolJ.Runtime.Storage;

namespace LogiCoolJ.Runtime.Profile;

/// <summary>
/// Loads the JSON profile from the data root. Loading is schema tolerant: unknown fields are ignored, a root may be an array or
/// an object wrapping the array, and one bad record never rejects the file. Problems become <see cref="ProfileIssue"/>s and
/// diagnostics. Loading never throws.
/// </summary>
public sealed class ProfileStore
{
    private readonly DataRoot _root;
    private readonly DiagnosticsService _diag;
    private readonly object _gate = new();
    private ProfileData _current;

    public event EventHandler? Reloaded;

    public ProfileStore(DataRoot root, DiagnosticsService diag)
    {
        _root = root;
        _diag = diag;
        _current = Empty();
    }

    public ProfileData Current { get { lock (_gate) return _current; } }

    public static HardwareProfile DefaultHardware() => new(
        "home",
        new[] { new SurfaceView("home", "Home", Enumerable.Range(0, 9).Select(i => new SlotAssignment(i, SlotRole.Empty, null, null, null, LiveState.Idle, null)).ToList(), false) },
        new DialpadMapping("nav.selection", "nav.scope", new string?[] { "nav.choose", "nav.back", "nav.dashboard", "nav.ack" }),
        80, true);

    private static ProfileData Empty() => new(
        Array.Empty<LibraryAction>(), Array.Empty<LibraryRecipe>(), Array.Empty<ActionBinding>(), Array.Empty<AllowlistedRoutine>(),
        Array.Empty<ProjectRecord>(), Array.Empty<ProviderRecord>(), DefaultHardware(), new PrivacySettings(), new RuntimeSettings(),
        Array.Empty<ProfileIssue>(), DateTimeOffset.MinValue);

    public ProfileData Load()
    {
        var issues = new List<ProfileIssue>();
        var dir = _root.Profile;

        var actions = ReadList<LibraryAction>(dir, "library.actions.json", new[] { "actions", "items" }, issues, a => a.Id, ValidateAction);
        var recipes = ReadList<LibraryRecipe>(dir, "library.recipes.json", new[] { "recipes", "items" }, issues, r => r.Id, ValidateRecipe);
        var bindings = ReadList<ActionBinding>(dir, "bindings.json", new[] { "bindings", "items" }, issues, b => b.ActionId, ValidateBinding);
        var routines = ReadList<AllowlistedRoutine>(dir, "routines.json", new[] { "routines", "items" }, issues, r => r.Id, ValidateRoutine);
        var projects = ReadList<ProjectRecord>(dir, "projects.json", new[] { "projects", "items" }, issues, p => p.Id, ValidateProject);
        var providers = ReadList<ProviderRecord>(dir, "providers.json", new[] { "providers", "items" }, issues, p => p.Id, p => string.IsNullOrWhiteSpace(p.Adapter) ? "adapter is required" : null);
        var workspaces = ReadList<WorkspaceIntent>(dir, "workspaces.json", new[] { "workspaces", "items" }, issues, w => w.WorkspaceId, w => string.IsNullOrWhiteSpace(w.ProjectId) ? "projectId is required" : null);
        var hardware = ReadObject<HardwareProfile>(dir, "hardware.json", issues) ?? DefaultHardware();
        var privacy = ReadObject<PrivacySettings>(dir, "privacy.json", issues) ?? new PrivacySettings();
        var settings = ReadObject<RuntimeSettings>(dir, "settings.json", issues, optional: true) ?? new RuntimeSettings();
        var input = ReadObject<LogiCoolJ.Contracts.Input.InputProfile>(dir, "input.json", issues, optional: true);

        try { hardware = NormalizeHardware(hardware, issues); }
        catch (Exception ex) when (ex is NullReferenceException or ArgumentException or InvalidOperationException)
        {
            issues.Add(new ProfileIssue("hardware.json", "error", "Hardware profile is malformed; defaults are used: " + ex.Message, null));
            hardware = DefaultHardware();
        }
        privacy.ConfidentialPatterns ??= new List<string>();
        privacy.ConfidentialProjectIds ??= new List<string>();
        privacy.ConfidentialPatterns.RemoveAll(string.IsNullOrWhiteSpace);
        privacy.ConfidentialProjectIds.RemoveAll(string.IsNullOrWhiteSpace);
        foreach (var pat in privacy.ConfidentialPatterns.ToList())
        {
            try { _ = new Regex(pat, RegexOptions.None, TimeSpan.FromMilliseconds(100)); }
            catch (ArgumentException ex)
            {
                privacy.ConfidentialPatterns.Remove(pat);
                issues.Add(new ProfileIssue("privacy.json", "warning", "Invalid confidential pattern ignored: " + ex.Message, null));
            }
        }
        settings.StagingExpiryMinutes = Math.Clamp(settings.StagingExpiryMinutes, 1, 24 * 60);
        settings.DefaultTimeoutSeconds = Math.Clamp(settings.DefaultTimeoutSeconds, 1, 3600);
        settings.MaxOutputBytes = Math.Clamp(settings.MaxOutputBytes, 1024, 4 * 1024 * 1024);

        var actionIds = actions.Select(a => a.Id).ToHashSet();
        var builtinIds = Actions.BuiltinIds.All.ToHashSet();
        foreach (var b in bindings)
            if (!actionIds.Contains(b.ActionId) && !builtinIds.Contains(b.ActionId))
                issues.Add(new ProfileIssue("bindings.json", "warning", $"Binding references unknown action '{b.ActionId}'.", b.ActionId));
        foreach (var w in workspaces)
            if (projects.All(p => p.Id != w.ProjectId)) issues.Add(new ProfileIssue("workspaces.json", "warning", $"Workspace '{w.WorkspaceId}' references unknown project '{w.ProjectId}'.", w.WorkspaceId));
        foreach (var a in actions)
        {
            var b = bindings.FirstOrDefault(x => x.ActionId == a.Id);
            if (b?.Kind == BindingKinds.Routine && b.Parameters.TryGetValue("routineId", out var rid) && routines.All(r => r.Id != rid))
                issues.Add(new ProfileIssue("bindings.json", "warning", $"Binding for '{a.Id}' references unknown routine '{rid}'.", a.Id));
        }

        var data = new ProfileData(actions, recipes, bindings, routines, projects, providers, hardware, privacy, settings, issues, DateTimeOffset.UtcNow) { Workspaces = workspaces, Input = input };
        lock (_gate) _current = data;

        foreach (var i in issues.Where(i => i.Severity != "info"))
            _diag.Record(i.Severity == "error" ? DiagnosticLevel.Error : DiagnosticLevel.Warning, "profile", "profile.issue",
                $"{i.File}: {i.Message}", "reload-profile");
        try { Reloaded?.Invoke(this, EventArgs.Empty); } catch { }
        return data;
    }

    public void SaveHardware(HardwareProfile hardware)
    {
        var path = Path.Combine(_root.Profile, "hardware.json");
        LogiJson.WriteAllTextAtomic(path, JsonSerializer.Serialize(hardware, LogiJson.Indented));
        Load();
    }

    // ---------- readers ----------

    private static HardwareProfile NormalizeHardware(HardwareProfile h, List<ProfileIssue> issues)
    {
        var views = (h.Views ?? Array.Empty<SurfaceView>()).Where(v => v is not null && !string.IsNullOrWhiteSpace(v.ViewId)).ToList();
        if (views.Count == 0) views = DefaultHardware().Views.ToList();
        var normalized = new List<SurfaceView>();
        foreach (var v in views)
        {
            var slots = new SlotAssignment?[9];
            foreach (var s in v.Slots ?? Array.Empty<SlotAssignment>())
            {
                if (s is null) continue;
                if (s.TileIndex is < 0 or > 8) { issues.Add(new ProfileIssue("hardware.json", "warning", $"View '{v.ViewId}' has a slot with invalid tile index {s.TileIndex}.", v.ViewId)); continue; }
                slots[s.TileIndex] = s;
            }
            for (var i = 0; i < 9; i++) slots[i] ??= new SlotAssignment(i, SlotRole.Empty, null, null, null, LiveState.Idle, null);
            normalized.Add(v with { Slots = slots.Select(s => s!).ToList() });
        }
        var home = normalized.Any(v => v.ViewId == h.HomeViewId) ? h.HomeViewId : normalized[0].ViewId;
        var dial = h.Dialpad ?? DefaultHardware().Dialpad;
        if (dial.ButtonActions is null) dial = dial with { ButtonActions = DefaultHardware().Dialpad.ButtonActions };
        // motionPreference is read but unused in v1 (reserved for tile motion). Unknown values fall back to the default.
        var motion = h.MotionPreference is "full" or "reduced" or "static" ? h.MotionPreference : "static";
        if (motion != h.MotionPreference) issues.Add(new ProfileIssue("hardware.json", "warning", $"motionPreference '{h.MotionPreference}' is not full, reduced or static; using static.", null));
        return h with { HomeViewId = home, Views = normalized, Dialpad = dial, Brightness = Math.Clamp(h.Brightness, 0, 100), MotionPreference = motion };
    }

    private static string? ValidateAction(LibraryAction a)
    {
        if (string.IsNullOrWhiteSpace(a.Name)) return "name is required";
        return null;
    }

    private static string? ValidateRecipe(LibraryRecipe r)
    {
        var steps = r.DeterministicSteps.Select(s => s.Step).ToList();
        if (steps.Distinct().Count() != steps.Count) return "duplicate step numbers";
        foreach (var s in r.DeterministicSteps)
            foreach (var d in s.DependsOn ?? Array.Empty<int>())
                if (!steps.Contains(d)) return $"step {s.Step} depends on unknown step {d}";
        return null;
    }

    private static string? ValidateBinding(ActionBinding b)
    {
        if (b.Parameters is null) return "parameters are required";
        return null;
    }

    private static string? ValidateRoutine(AllowlistedRoutine r)
    {
        if (string.IsNullOrWhiteSpace(r.ScriptPath)) return "scriptPath is required";
        if (string.IsNullOrWhiteSpace(r.ScriptSha256) || r.ScriptSha256.Length != 64) return "scriptSha256 must be a 64-character hex digest";
        return null;
    }

    private static string? ValidateProject(ProjectRecord p) => string.IsNullOrWhiteSpace(p.Name) ? "name is required" : null;

    private static readonly NullabilityInfoContext Nullability = new();

    /// <summary>JSON null into a property declared non-nullable would crash later code; reject that record with a clear issue.</summary>
    private static string? NullListProblem(object item)
    {
        foreach (var prop in item.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (prop.PropertyType.IsValueType || prop.GetIndexParameters().Length > 0 || prop.GetMethod is null) continue;
            if (prop.GetValue(item) is not null) continue;
            NullabilityInfo info;
            lock (Nullability) info = Nullability.Create(prop);
            if (info.ReadState == NullabilityState.NotNull) return $"'{prop.Name}' must not be null";
        }
        return null;
    }

    private static List<T> ReadList<T>(string dir, string file, string[] containers, List<ProfileIssue> issues, Func<T, string?> id, Func<T, string?> validate)
    {
        var result = new List<T>();
        var path = Path.Combine(dir, file);
        if (!File.Exists(path)) { issues.Add(new ProfileIssue(file, "info", "File not present; using empty defaults.", null)); return result; }
        JsonElement root;
        try { root = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }).RootElement.Clone(); }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            issues.Add(new ProfileIssue(file, "error", "Cannot read file: " + ex.Message, null));
            return result;
        }
        JsonElement array = root;
        if (root.ValueKind == JsonValueKind.Object)
        {
            var found = false;
            foreach (var c in containers)
                if (root.TryGetProperty(c, out var inner) && inner.ValueKind == JsonValueKind.Array) { array = inner; found = true; break; }
            if (!found) { issues.Add(new ProfileIssue(file, "error", $"Expected an array or an object with one of: {string.Join(", ", containers)}.", null)); return result; }
        }
        if (array.ValueKind != JsonValueKind.Array) { issues.Add(new ProfileIssue(file, "error", "Root must be an array.", null)); return result; }

        var seen = new HashSet<string>();
        var index = -1;
        foreach (var el in array.EnumerateArray())
        {
            index++;
            T? item;
            try { item = el.Deserialize<T>(LogiJson.Options); }
            catch (JsonException ex) { issues.Add(new ProfileIssue(file, "warning", "Record skipped: " + ex.Message, $"[{index}]")); continue; }
            if (item is null) { issues.Add(new ProfileIssue(file, "warning", "Record skipped: null.", $"[{index}]")); continue; }
            var key = id(item);
            if (string.IsNullOrWhiteSpace(key)) { issues.Add(new ProfileIssue(file, "warning", "Record skipped: id is empty.", $"[{index}]")); continue; }
            if (!seen.Add(key)) { issues.Add(new ProfileIssue(file, "warning", $"Duplicate id '{key}' ignored.", $"[{index}]")); continue; }
            string? problem;
            try { problem = NullListProblem(item) ?? validate(item); }
            catch (Exception ex) when (ex is NullReferenceException or ArgumentException or InvalidOperationException) { problem = "malformed record (" + ex.GetType().Name + ")"; }
            if (problem is not null) { issues.Add(new ProfileIssue(file, "warning", $"Record '{key}' skipped: {problem}.", $"[{index}]")); continue; }
            result.Add(item);
        }
        return result;
    }

    private static T? ReadObject<T>(string dir, string file, List<ProfileIssue> issues, bool optional = false) where T : class
    {
        var path = Path.Combine(dir, file);
        if (!File.Exists(path)) { issues.Add(new ProfileIssue(file, "info", "File not present; using defaults.", null)); return null; }
        try { return JsonSerializer.Deserialize<T>(File.ReadAllText(path), LogiJson.Options); }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            issues.Add(new ProfileIssue(file, "error", "Cannot read file; using defaults: " + ex.Message, null));
            return null;
        }
    }
}
