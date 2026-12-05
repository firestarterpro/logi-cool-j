using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LogiCoolJ.Contracts.Library;
using LogiCoolJ.Runtime.Privacy;
using LogiCoolJ.Runtime.Storage;
using YamlDotNet.RepresentationModel;

namespace LogiCoolJ.Runtime.Profile;

public sealed record ImportReport(
    int CensusActions, int CensusRecipes, int V2Buttons, IReadOnlyList<string> MigrationCandidates,
    IReadOnlyList<ImportUnresolved> Unresolved, IReadOnlyList<string> ProposedBindingActionIds, string Note);

public sealed record ImportUnresolved(string Id, string Reason);

/// <summary>
/// One-way migration helper. Public code, private output: it writes into the data root profile only.
/// Imported census records and v2 keys become LIBRARY entries marked as migration candidates (migrationNotes starts with
/// "migration-candidate"). It never creates bindings or tile assignments: mappable v2 steps are written to
/// bindings.proposed.json (not loaded by the runtime) for the owner to curate. v2 "run" steps stay available as an explicitly
/// labelled legacy fallback (Direct Action, "(legacy)"), never pinned and never auto-run.
/// </summary>
public static class ProfileImporter
{
    public const string Marker = "migration-candidate";

    public static ImportReport Import(DataRoot root, string? censusActionsPath, string? censusRecipesPath, string? v2KeysPath)
    {
        root.EnsureCreated();
        var dir = root.Profile;
        var privacy = new PrivacyRouter();
        var candidates = new List<string>();
        var unresolved = new List<ImportUnresolved>();
        var proposed = new List<ActionBinding>();
        var proposedPath = Path.Combine(dir, "bindings.proposed.json");

        var existingActions = ReadArray(Path.Combine(dir, "library.actions.json"), "actions");
        var existingRecipes = ReadArray(Path.Combine(dir, "library.recipes.json"), "recipes");
        var actionIds = existingActions.Select(Id).Where(i => i is not null).ToHashSet()!;
        var recipeIds = existingRecipes.Select(Id).Where(i => i is not null).ToHashSet()!;
        int ca = 0, cr = 0, vb = 0;

        if (censusActionsPath is not null)
            foreach (var n in ReadArray(censusActionsPath, "actions"))
            {
                var id = Id(n); if (id is null || !actionIds.Add(id)) { if (id is not null) unresolved.Add(new(id, "An action with this id already exists; kept the existing one.")); continue; }
                Mark(n, "census");
                existingActions.Add(n.DeepClone()); candidates.Add(id); ca++;
            }
        if (censusRecipesPath is not null)
            foreach (var n in ReadArray(censusRecipesPath, "recipes"))
            {
                var id = Id(n); if (id is null || !recipeIds.Add(id)) { if (id is not null) unresolved.Add(new(id, "A recipe with this id already exists; kept the existing one.")); continue; }
                Mark(n, "census");
                NormalizeAuthorityProjects(n);
                existingRecipes.Add(n.DeepClone()); candidates.Add(id); cr++;
            }

        if (v2KeysPath is not null) ImportKeys(v2KeysPath, existingActions, actionIds, candidates, unresolved, proposed, privacy, ref vb);

        // Re-running the importer merges with earlier proposals (keyed by actionId) instead of wiping them.
        proposed = MergeProposed(proposedPath, proposed);
        var reportPath = Path.Combine(dir, "import-report.json");
        try { if (File.Exists(reportPath)) File.Copy(reportPath, Path.Combine(dir, "import-report.previous.json"), overwrite: true); } catch (IOException) { }
        WriteArray(Path.Combine(dir, "library.actions.json"), "actions", existingActions);
        WriteArray(Path.Combine(dir, "library.recipes.json"), "recipes", existingRecipes);
        LogiJson.WriteAllTextAtomic(proposedPath, JsonSerializer.Serialize(new { _note = "Proposed only. The runtime does not load this file. Copy the entries you accept into bindings.json.", bindings = proposed }, LogiJson.Indented));
        var report = new ImportReport(ca, cr, vb, candidates, unresolved, proposed.Select(b => b.ActionId).ToList(),
            "Imported entries are library-only migration candidates. No bindings or tile assignments were created.");
        LogiJson.WriteAllTextAtomic(Path.Combine(dir, "import-report.json"), JsonSerializer.Serialize(report, LogiJson.Indented));
        return report;
    }

    private static void ImportKeys(string path, JsonArray actions, HashSet<string?> ids, List<string> candidates, List<ImportUnresolved> unresolved, List<ActionBinding> proposed, PrivacyRouter privacy, ref int buttons)
    {
        var stream = new YamlStream();
        using (var r = new StreamReader(path)) stream.Load(r);
        if (stream.Documents.Count == 0 || stream.Documents[0].RootNode is not YamlMappingNode root) { unresolved.Add(new("keys.yaml", "Not a YAML mapping.")); return; }

        var paths = new Dictionary<string, string>(StringComparer.Ordinal);
        if (Child(root, "paths") is YamlMappingNode pm)
            foreach (var (k, v) in pm.Children) if (k is YamlScalarNode ks && v is YamlScalarNode vs && vs.Value is not null) paths[ks.Value ?? ""] = vs.Value;
        string Expand(string s)
        {
            for (var i = 0; i < 5; i++) { var n = Regex.Replace(s, @"\$\{([^}]+)\}", m => paths.TryGetValue(m.Groups[1].Value, out var v) ? v : m.Value); if (n == s) break; s = n; }
            return s;
        }

        foreach (var (k, v) in root.Children)
        {
            var key = (k as YamlScalarNode)?.Value ?? "";
            var m = Regex.Match(key, @"^page_(\d+)$");
            if (!m.Success || v is not YamlMappingNode page || Child(page, "buttons") is not YamlSequenceNode list) continue;
            var pageNo = int.Parse(m.Groups[1].Value);
            var pageName = Scalar(page, "name") ?? $"Page {pageNo}";
            foreach (var bn in list.Children.OfType<YamlMappingNode>())
            {
                var idText = Scalar(bn, "id"); var label = Scalar(bn, "label") ?? "";
                if (!int.TryParse(idText, out var bid)) continue;
                var steps = new List<(string Kind, string Value)>();
                if (Child(bn, "steps") is YamlSequenceNode sq)
                    foreach (var sn in sq.Children.OfType<YamlMappingNode>())
                        if (sn.Children.Count == 1 && sn.Children.First() is { Key: YamlScalarNode sk, Value: YamlScalarNode sv }) steps.Add((sk.Value ?? "", sv.Value ?? ""));
                if (steps.Count == 0 && label.Length == 0) continue;
                buttons++;
                var id = $"v2.p{pageNo}.k{bid}";
                var alreadyImported = !ids.Add(id);
                if (alreadyImported) unresolved.Add(new(id, "Already imported earlier; the library entry was kept and its binding proposal was re-derived."));
                var hasRun = steps.Any(s => s.Kind == "run");
                var first = steps.FirstOrDefault();
                var category = hasRun ? ActionCategories.DirectAction
                    : first.Kind is "url" or "open" ? ActionCategories.OpenNavigate
                    : first.Kind == "text" ? ActionCategories.CopyPastePrompt
                    : steps.Count > 1 ? ActionCategories.MacroRecipe : ActionCategories.DirectAction;
                var risk = hasRun ? Risks.LocalWrite : first.Kind is "url" or "text" ? Risks.Read : Risks.LocalWrite;
                var confirmation = hasRun ? Confirmations.Approve : first.Kind is "url" or "text" ? Confirmations.None : Confirmations.Review;
                var name = (label.Length > 0 ? label : $"{pageName} key {bid}") + (hasRun ? " (legacy)" : "");
                var notes = $"{Marker}: source=v2-keys page {pageNo} ({pageName}) key {bid}; steps: " + string.Join(" | ", steps.Select(s => s.Kind + (s.Kind is "text" ? "(text)" : "=" + Trim(s.Value, 60))))
                    + (hasRun ? ". Legacy fallback: runs a program or script from the old layout; never pinned or auto-run." : "");
                var node = new LibraryAction
                {
                    Id = id, Name = name, Description = "Imported from the v2 keypad layout.", Category = category, ProviderId = "logi",
                    Risk = risk, Confirmation = confirmation, Readiness = Readiness.NeedsProof, MigrationNotes = notes,
                    Surfaces = new[] { "keypad" }, Display = new DisplayHints(Trim(bn.Children.TryGetValue("icon", out var ic) && ic is YamlScalarNode ics ? ics.Value ?? "" : "", 20) is { Length: > 0 } i2 ? i2 : null, null, label.Length > 0 ? label : null, null, null),
                };
                if (!alreadyImported) { actions.Add(JsonSerializer.SerializeToNode(node, LogiJson.Options)); candidates.Add(id); }

                // Propose (never apply) a binding for single-step buttons.
                if (steps.Count != 1) { if (!alreadyImported) unresolved.Add(new(id, steps.Count == 0 ? "No steps." : "Multi-step button: needs a recipe; no binding proposed.")); continue; }
                var (kind, value) = steps[0];
                var expanded = Expand(value);
                switch (kind)
                {
                    case "url": proposed.Add(new ActionBinding(id, BindingKinds.Url, new Dictionary<string, string> { ["url"] = expanded })); break;
                    case "open": proposed.Add(new ActionBinding(id, BindingKinds.Launch, new Dictionary<string, string> { ["path"] = expanded })); break;
                    case "run": proposed.Add(new ActionBinding(id, BindingKinds.Launch, SplitRun(expanded))); break;
                    case "text":
                        if (privacy.Classify(value, false, PrivacyRouter.LocalDestination).Findings.Count > 0) unresolved.Add(new(id, "Text looks secret-like; no binding proposed."));
                        else proposed.Add(new ActionBinding(id, BindingKinds.CopyPrompt, new Dictionary<string, string> { ["text"] = value }));
                        break;
                    default: unresolved.Add(new(id, $"v2 step '{kind}' has no v3 equivalent (Logi Cool J never injects keystrokes or page jumps).")); break;
                }
            }
        }
    }

    private static readonly Regex QuotedRun = new("^\"([^\"]+)\"\\s*(.*)$", RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex ExtRun = new(@"^(.+?\.(?:exe|bat|cmd|com|ps1|lnk))(?=\s|$)\s*(.*)$", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    /// <summary>
    /// Splits a v2 "run" command line into executable and arguments: a quoted path is honoured, an unquoted path may contain
    /// spaces (it ends at the first .exe/.bat/.cmd/.com/.ps1/.lnk), and otherwise the first word is the program.
    /// </summary>
    public static Dictionary<string, string> SplitRun(string s)
    {
        s = (s ?? "").Trim();
        string exe, args;
        var q = QuotedRun.Match(s);
        if (q.Success) { exe = q.Groups[1].Value; args = q.Groups[2].Value; }
        else if (ExtRun.Match(s) is { Success: true } e) { exe = e.Groups[1].Value; args = e.Groups[2].Value; }
        else { var parts = s.Split(new[] { ' ', '\t' }, 2, StringSplitOptions.RemoveEmptyEntries); exe = parts.Length > 0 ? parts[0] : ""; args = parts.Length > 1 ? parts[1].Trim() : ""; }
        var d = new Dictionary<string, string> { ["path"] = exe };
        if (args.Length > 0) d["args"] = args;
        return d;
    }

    private static void NormalizeAuthorityProjects(JsonNode n)
    {
        if (n is not JsonObject o || o["authorityProjects"] is not JsonArray arr) return;
        var ids = new JsonArray();
        foreach (var e in arr)
        {
            if (e is JsonValue v && v.TryGetValue<string>(out var s)) ids.Add(s);
            else if (e is JsonObject eo)
                foreach (var key in new[] { "id", "projectId", "project", "name" })
                    if (eo[key] is JsonValue kv && kv.TryGetValue<string>(out var id) && id.Length > 0) { ids.Add(id); break; }
        }
        o["authorityProjects"] = ids;
    }

    private static List<ActionBinding> MergeProposed(string path, List<ActionBinding> fresh)
    {
        var merged = new Dictionary<string, ActionBinding>(StringComparer.Ordinal);
        try
        {
            if (File.Exists(path) && JsonNode.Parse(File.ReadAllText(path)) is JsonObject root && root["bindings"] is JsonArray old)
                foreach (var e in old)
                    if (e.Deserialize<ActionBinding>(LogiJson.Options) is { } b && !string.IsNullOrWhiteSpace(b.ActionId)) merged[b.ActionId] = b;
        }
        catch (Exception ex) when (ex is JsonException or IOException) { }
        foreach (var b in fresh) merged[b.ActionId] = b;
        return merged.Values.ToList();
    }

    private static void Mark(JsonNode n, string source)
    {
        if (n is not JsonObject o) return;
        var existing = o["migrationNotes"]?.GetValue<string>();
        o["migrationNotes"] = $"{Marker}: source={source}" + (string.IsNullOrWhiteSpace(existing) ? "" : "; " + existing);
    }

    private static string? Id(JsonNode? n) => (n as JsonObject)?["id"]?.GetValue<string>();
    private static YamlNode? Child(YamlMappingNode m, string key) => m.Children.TryGetValue(key, out var v) ? v : null;
    private static string? Scalar(YamlMappingNode m, string key) => Child(m, key) is YamlScalarNode s ? s.Value : null;
    private static string Trim(string s, int n) => s.Length <= n ? s : s[..n];

    private static JsonArray ReadArray(string path, string container)
    {
        if (!File.Exists(path)) return new JsonArray();
        var node = JsonNode.Parse(File.ReadAllText(path), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var arr = node as JsonArray ?? (node as JsonObject)?[container] as JsonArray ?? (node as JsonObject)?["items"] as JsonArray ?? new JsonArray();
        var copy = new JsonArray();
        foreach (var e in arr) copy.Add(e?.DeepClone());
        return copy;
    }

    private static void WriteArray(string path, string container, JsonArray items) =>
        LogiJson.WriteAllTextAtomic(path, new JsonObject { [container] = items }.ToJsonString(LogiJson.Indented));
}
