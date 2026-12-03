using System.Text.Json;
using LogiCoolJ.Contracts.Hardware;
using LogiCoolJ.Contracts.Library;
using LogiCoolJ.Contracts.Runtime;
using LogiCoolJ.Runtime.Hardware;
using LogiCoolJ.Runtime.Profile;
using LogiCoolJ.Runtime.Storage;
using Xunit;

namespace LogiCoolJ.Runtime.Tests;

public class ForgeTests
{
    private static Task<TransformResult> Run(Rig rig, string template, string text, bool confidential = false) =>
        rig.Rt.Forge.TransformAsync(new TransformRequest(Guid.NewGuid().ToString("N"), template, text, "", confidential), default);

    [Fact]
    public async Task Every_template_preserves_the_original_and_labels_its_route()
    {
        await using var rig = await Rig.CreateAsync();
        var input = "teh login page dont work. we need to fix it before friday. should we also add tests?";
        foreach (var t in rig.Rt.Forge.Templates)
        {
            var r = await Run(rig, t.TemplateId, input);
            Assert.Equal(input, r.OriginalText);
            Assert.False(string.IsNullOrWhiteSpace(r.RouteLabel));
        }
        Assert.Equal(12, rig.Rt.Forge.Templates.Count);
    }

    [Fact]
    public async Task Corrected_text_fixes_spacing_punctuation_case_and_typos_without_ai()
    {
        await using var rig = await Rig.CreateAsync();
        var r = await Run(rig, "corrected-text", "  teh   meeting is tomorow ,  i think we dont need   it  ");
        Assert.Equal("The meeting is tomorrow, I think we don't need it.", r.OutputText);
        Assert.Equal(PrivacyRoute.Local, r.Route);
        Assert.Equal(TransformEngineKind.Deterministic, r.Engine);
    }

    [Fact]
    public async Task Checklist_grocery_shorthand_emoji_summary_and_notes_behave()
    {
        await using var rig = await Rig.CreateAsync();
        Assert.Equal("- [ ] Call the bank\n- [ ] Email Sam\n- [ ] Book travel", (await Run(rig, "checklist", "call the bank, email Sam and then book travel")).OutputText.Replace("\r", ""));
        var g = (await Run(rig, "grocery-list", "buy milk, apples, bread and chicken, dish soap")).OutputText;
        Assert.Contains("## Produce", g); Assert.Contains("- [ ] apples", g); Assert.Contains("## Dairy & eggs", g); Assert.Contains("## Household", g);
        Assert.Equal("Call w/ notes b/c easier.", (await Run(rig, "shorthand", "Call with notes because easier.")).OutputText);
        var e = (await Run(rig, "emoji-enhanced", "Fix the bug before the meeting")).OutputText;
        Assert.Contains("Fix 🔧", e); Assert.Contains("bug 🐛", e); Assert.Contains("meeting 📅", e);
        var long_ = "The server crashed on Monday. The server logs show memory pressure. Memory usage grew after the cache change. Lunch was good. The team reverted the cache change. The server recovered after the revert.";
        var s = (await Run(rig, "summary", long_)).OutputText;
        Assert.True(s.Length < long_.Length); Assert.DoesNotContain("Lunch", s);
        var n = (await Run(rig, "structured-notes", "Release planning. We should freeze on Friday. Who owns QA? Marketing is ready.")).OutputText;
        Assert.Contains("# Release planning", n); Assert.Contains("## Actions", n); Assert.Contains("## Questions", n);
        Assert.Contains("## Goal", (await Run(rig, "coding-task", "Add retry to the sync job. It should stop after three attempts.")).OutputText);
        Assert.Contains("## Task", (await Run(rig, "ai-prompt", "summarize this repo")).OutputText);
    }

    [Fact]
    public async Task Sanitized_redacts_secrets_and_identifiers_and_uses_the_redacted_route()
    {
        await using var rig = await Rig.CreateAsync();
        var r = await Run(rig, "sanitized", "mail kim@example.invalid or 555-123-4567 from 10.1.2.3, pass" + "word=Sup3rS3cretValue in C:\\Users\\kim\\notes");
        Assert.Equal(PrivacyRoute.LocalRedacted, r.Route);
        foreach (var leak in new[] { "kim@example", "555-123", "10.1.2.3", "Sup3rS3cretValue", "\\kim\\" }) Assert.DoesNotContain(leak, r.OutputText);
        Assert.Contains("[EMAIL]", r.OutputText); Assert.Contains("[REDACTED:", r.OutputText);
        Assert.Contains("kim@example", r.OriginalText); // the original stays intact locally
    }

    [Fact]
    public async Task Ai_engines_are_disabled_adapters_that_never_run_or_send()
    {
        await using var rig = await Rig.CreateAsync();
        var local = await Run(rig, "ai-local-rewrite", "hello");
        Assert.Equal("hello", local.OutputText); Assert.Contains("disabled", local.RouteLabel, StringComparison.OrdinalIgnoreCase);
        var cloud = await Run(rig, "ai-cloud-rewrite", "hello");
        Assert.Equal(PrivacyRoute.Blocked, cloud.Route); Assert.StartsWith("Blocked", cloud.RouteLabel);
        Assert.Contains(cloud.Notes, n => n.Contains("explicit action"));
    }

    [Fact]
    public async Task Saved_history_is_redacted_and_never_contains_raw_secrets()
    {
        await using var rig = await Rig.CreateAsync();
        var secret = "Tr0ub4dor-Not-Real-99";
        await Run(rig, "corrected-text", "my pass" + "word=" + secret + " thanks");
        var text = await File.ReadAllTextAsync(Path.Combine(rig.Rt.Root.History, "forge.jsonl"));
        Assert.DoesNotContain(secret, text);
        Assert.Contains("REDACTED", text);
    }

    [Fact]
    public async Task Builtins_transform_copy_and_restore_original()
    {
        await using var rig = await Rig.CreateAsync();
        rig.Clip.Text = "teh   cat sat on teh mat today";
        Task<InvocationResult> Inv(string id, Dictionary<string, string>? a = null) => rig.Rt.Invoker.InvokeAsync(new InvocationRequest(id, InvocationSource.Dashboard, a, null), default);
        Assert.Equal(InvocationOutcome.Done, (await Inv("forge.transform", new() { ["templateId"] = "corrected-text" })).Outcome);
        Assert.Equal("teh   cat sat on teh mat today", rig.Clip.Text); // transform alone never overwrites the clipboard
        Assert.Equal(InvocationOutcome.Done, (await Inv("forge.copy")).Outcome);
        Assert.Equal("The cat sat on the mat today.", rig.Clip.Text);
        Assert.Equal(InvocationOutcome.Done, (await Inv("forge.restore-original")).Outcome);
        Assert.Equal("teh   cat sat on teh mat today", rig.Clip.Text);
        rig.Clip.Text = " ";
        Assert.Equal(InvocationOutcome.Failed, (await Inv("forge.transform", new() { ["templateId"] = "summary" })).Outcome);
        Assert.Equal(InvocationOutcome.Failed, (await Inv("forge.transform", new() { ["templateId"] = "nope", ["text"] = "x" })).Outcome);
    }

    [Fact]
    public async Task Forge_view_dial_cycles_templates_and_choose_copies()
    {
        await using var rig = await Rig.CreateAsync();
        rig.Clip.Text = "buy milk, eggs and apples";
        await rig.Rt.Projection.ShowViewAsync("forge", true, default);
        var kp = MinimalSimulator.KeypadId; var dp = MinimalSimulator.DialpadId;
        rig.Sim.Rotate(dp, new ControlId(ControlKind.Dial, 0), 1); await rig.Rt.Projection.WhenIdleAsync();
        var sel = rig.Rt.Projection.SelectedTile;
        Assert.NotNull(sel);
        Assert.Equal("buy milk, eggs and apples", rig.Clip.Text); // rotation never runs anything
        // select grocery-list (find its tile) then Choose = transform + copy
        var tile = rig.Rt.Projection.RenderPreview().Tiles.First(t => t.Slot.Label is not null && t.Slot.Label.StartsWith("Grocery")).Index;
        rig.Sim.Press(kp, new ControlId(ControlKind.LcdKey, tile)); rig.Sim.Release(kp, new ControlId(ControlKind.LcdKey, tile));
        await rig.Rt.Projection.WhenIdleAsync();
        rig.Clip.Text = "buy milk, eggs and apples";
        rig.Sim.Press(dp, new ControlId(ControlKind.Button, 0)); rig.Sim.Release(dp, new ControlId(ControlKind.Button, 0));
        await rig.Rt.Projection.WhenIdleAsync();
        Assert.Contains("## Dairy & eggs", rig.Clip.Text);
    }
}

public class ImporterTests
{
    private static string Write(string dir, string name, string text) { var p = Path.Combine(dir, name); File.WriteAllText(p, text); return p; }

    [Fact]
    public void Import_adds_library_candidates_only_and_proposes_bindings_without_applying_them()
    {
        var dir = TestRoot.Sub("import-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var root = new DataRoot(Path.Combine(dir, "home")); root.EnsureCreated();
        File.WriteAllText(Path.Combine(root.Profile, "library.actions.json"), JsonSerializer.Serialize(new { actions = new[] { new { id = "keep.me", name = "Keep", category = "Direct Action", providerId = "logi", risk = "read", confirmation = "none", readiness = "working" } } }));
        File.WriteAllText(Path.Combine(root.Profile, "hardware.json"), "{\"homeViewId\":\"home\",\"views\":[],\"dialpad\":{\"dialAction\":null,\"rollerAction\":null,\"buttonActions\":[]},\"brightness\":50,\"edgeGlowEnabled\":true}");
        var hwBefore = File.ReadAllText(Path.Combine(root.Profile, "hardware.json"));

        var actions = Write(dir, "census-actions.json", JsonSerializer.Serialize(new[]
        {
            new { id = "census.one", name = "One", category = "Open / Navigate", providerId = "system", risk = "read", confirmation = "none", readiness = "working", migrationNotes = "from census" },
            new { id = "keep.me", name = "Dup", category = "Direct Action", providerId = "logi", risk = "read", confirmation = "none", readiness = "working", migrationNotes = (string?)null },
        }));
        var recipes = Write(dir, "census-recipes.json", JsonSerializer.Serialize(new { recipes = new[] { new { id = "census.recipe", name = "R", providerId = "logi", risk = "read", confirmation = "none", readiness = "candidate" } } }));
        var yaml = Write(dir, "keys.yaml", """
            profile_name: Synthetic
            paths:
              docs: C:\Example\docs
            page_1:
              name: Main
              buttons:
                - id: 0
                  label: Docs
                  steps:
                    - url: https://example.invalid/docs
                - id: 1
                  label: Run Thing
                  steps:
                    - run: pwsh -File "${docs}\thing.ps1"
                - id: 2
                  label: Hotkey
                  steps:
                    - key: ctrl+shift+m
                - id: 3
                  label: Secret text
                  steps:
                    - text: "password=Sup3rS3cretValue99"
                - id: 4
                  label: Multi
                  steps:
                    - url: https://example.invalid/a
                    - wait: 200
            """);

        var rep = ProfileImporter.Import(root, actions, recipes, yaml);

        Assert.Equal(1, rep.CensusActions); Assert.Equal(1, rep.CensusRecipes); Assert.Equal(5, rep.V2Buttons);
        Assert.False(File.Exists(Path.Combine(root.Profile, "bindings.json"))); // never creates bindings
        Assert.Equal(hwBefore, File.ReadAllText(Path.Combine(root.Profile, "hardware.json"))); // never touches tiles
        var proposed = File.ReadAllText(Path.Combine(root.Profile, "bindings.proposed.json"));
        Assert.Contains("v2.p1.k0", proposed); Assert.Contains("v2.p1.k1", proposed);
        Assert.DoesNotContain("Sup3rS3cretValue99", proposed);
        Assert.DoesNotContain("v2.p1.k2", proposed);
        Assert.Contains(rep.Unresolved, u => u.Id == "v2.p1.k2" && u.Reason.Contains("no v3 equivalent"));
        Assert.Contains(rep.Unresolved, u => u.Id == "v2.p1.k3");
        Assert.Contains(rep.Unresolved, u => u.Id == "v2.p1.k4");

        var store = new ProfileStore(root, new LogiCoolJ.Runtime.Diagnostics.DiagnosticsService(null));
        var data = store.Load();
        Assert.Empty(data.Issues.Where(i => i.Severity is "error" or "warning"));
        Assert.Contains(data.Actions, a => a.Id == "keep.me" && a.Name == "Keep"); // existing records win
        var census = data.Actions.Single(a => a.Id == "census.one");
        Assert.StartsWith("migration-candidate", census.MigrationNotes); Assert.Equal("working", census.Readiness);
        var legacy = data.Actions.Single(a => a.Id == "v2.p1.k1");
        Assert.EndsWith("(legacy)", legacy.Name); Assert.Equal("Direct Action", legacy.Category); Assert.Equal("approve", legacy.Confirmation);
        Assert.All(data.Actions.Where(a => a.Id.StartsWith("v2.")), a => { Assert.Equal("needs-proof", a.Readiness); Assert.StartsWith("migration-candidate", a.MigrationNotes); });
        Assert.Empty(data.Bindings);
        Assert.Contains(data.Recipes, r => r.Id == "census.recipe");
    }
}

public class SwitchableHardwareTests
{
    [Fact]
    public async Task Switching_releases_the_old_service_and_forwards_the_new_ones_events()
    {
        var a = new MinimalSimulator(); var b = new MinimalSimulator();
        var sw = new SwitchableHardware(a, "simulator");
        var statuses = new List<DeviceStatus>(); var gestures = new List<GestureEvent>();
        sw.DeviceStatusChanged += (_, s) => statuses.Add(s); sw.Gesture += (_, g) => gestures.Add(g);
        await sw.StartAsync(default);
        Assert.Equal("simulator", sw.Mode);
        await sw.SwitchAsync(b, "direct", default);
        Assert.Equal("direct", sw.Mode);
        Assert.All(a.Devices, d => Assert.Equal(ConnectionState.Released, d.State));
        b.Press(MinimalSimulator.KeypadId, new ControlId(ControlKind.LcdKey, 1)); b.Release(MinimalSimulator.KeypadId, new ControlId(ControlKind.LcdKey, 1));
        Assert.Single(gestures);
        a.Press(MinimalSimulator.KeypadId, new ControlId(ControlKind.LcdKey, 1)); a.Release(MinimalSimulator.KeypadId, new ControlId(ControlKind.LcdKey, 1));
        Assert.Single(gestures); // the old service no longer feeds the runtime
        Assert.Contains(statuses, s => s.State == ConnectionState.Claimed);
    }
}
