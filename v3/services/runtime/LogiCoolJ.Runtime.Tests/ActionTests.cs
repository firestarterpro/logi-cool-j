using LogiCoolJ.Contracts.Library;
using LogiCoolJ.Contracts.Runtime;
using LogiCoolJ.Runtime.Actions;
using LogiCoolJ.Runtime.Profile;
using LogiCoolJ.Runtime.Staging;
using Xunit;

namespace LogiCoolJ.Runtime.Tests;

public class RecipeTests
{
    private sealed class TimingInvoker : IActionInvoker
    {
        public readonly Dictionary<string, (DateTimeOffset Start, DateTimeOffset End)> Spans = new();
        public HashSet<string> Fail { get; } = new();
        public Task<InvocationResult> InvokeAsync(InvocationRequest request, CancellationToken ct) => Task.Run(async () =>
        {
            var start = DateTimeOffset.UtcNow;
            await Task.Delay(400, ct);
            lock (Spans) Spans[request.ActionId] = (start, DateTimeOffset.UtcNow);
            return new InvocationResult(request.ActionId, Fail.Contains(request.ActionId) ? InvocationOutcome.Failed : InvocationOutcome.Done, "m", null, null);
        });
    }

    private static ProfileData WithRecipe(LibraryRecipe r) => new(Array.Empty<LibraryAction>(), new[] { r }, Array.Empty<ActionBinding>(), Array.Empty<AllowlistedRoutine>(),
        Array.Empty<ProjectRecord>(), Array.Empty<ProviderRecord>(), ProfileStore.DefaultHardware(), new PrivacySettings(), new RuntimeSettings(), Array.Empty<ProfileIssue>(), DateTimeOffset.UtcNow);

    private static LibraryRecipe Recipe(params RecipeStep[] steps) => new()
    {
        Id = "r", Name = "r", ProviderId = "logi", Risk = Risks.Read, Confirmation = Confirmations.None, Readiness = Readiness.Working, DeterministicSteps = steps,
    };

    private static RecipeStep Step(int n, string action, params int[] deps) => new(n, "i", new[] { action }, "deterministic", deps);

    [Fact]
    public async Task Independent_steps_run_in_parallel_and_dependents_wait()
    {
        var inv = new TimingInvoker();
        var profile = WithRecipe(Recipe(Step(1, "a"), Step(2, "b"), Step(3, "c", 1, 2)));
        var engine = new RecipeEngine(() => profile, inv, TimeProvider.System);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var r = await engine.RunAsync(new InvocationRequest("r", InvocationSource.Test, null, null), "r", default);
        Assert.Equal(InvocationOutcome.Done, r.Outcome);
        Assert.True(inv.Spans["a"].Start < inv.Spans["b"].End && inv.Spans["b"].Start < inv.Spans["a"].End, "a and b overlap");
        Assert.True(inv.Spans["c"].Start >= inv.Spans["a"].End && inv.Spans["c"].Start >= inv.Spans["b"].End, "c starts after both");
        Assert.True(sw.ElapsedMilliseconds < 1150, $"parallel run took {sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public async Task A_failed_step_skips_only_its_dependents()
    {
        var inv = new TimingInvoker { Fail = { "a" } };
        var profile = WithRecipe(Recipe(Step(1, "a"), Step(2, "b"), Step(3, "c", 1), Step(4, "d", 2)));
        var engine = new RecipeEngine(() => profile, inv, TimeProvider.System);
        var r = await engine.RunAsync(new InvocationRequest("r", InvocationSource.Test, null, null), "r", default);
        Assert.Equal(InvocationOutcome.Failed, r.Outcome);
        Assert.False(inv.Spans.ContainsKey("c"));
        Assert.True(inv.Spans.ContainsKey("b")); Assert.True(inv.Spans.ContainsKey("d"));
        Assert.Equal(InvocationOutcome.Blocked, engine.LastSteps.Single(s => s.Step == 3).Outcome);
    }

    [Fact]
    public async Task Cycles_and_unknown_dependencies_are_blocked()
    {
        var engine1 = new RecipeEngine(() => WithRecipe(Recipe(Step(1, "a", 2), Step(2, "b", 1))), new TimingInvoker(), TimeProvider.System);
        Assert.Equal(InvocationOutcome.Blocked, (await engine1.RunAsync(new InvocationRequest("r", InvocationSource.Test, null, null), "r", default)).Outcome);
        var engine2 = new RecipeEngine(() => WithRecipe(Recipe(Step(1, "a", 9))), new TimingInvoker(), TimeProvider.System);
        Assert.Equal(InvocationOutcome.Blocked, (await engine2.RunAsync(new InvocationRequest("r", InvocationSource.Test, null, null), "r", default)).Outcome);
    }

    [Fact]
    public async Task Example_recipe_runs_through_the_real_invoker_offline()
    {
        await using var rig = await Rig.CreateAsync();
        var r = await rig.Rt.Invoker.InvokeAsync(new InvocationRequest("example.morning-check", InvocationSource.Dashboard, new Dictionary<string, string> { ["Project"] = "example-alpha" }, null), default);
        // The routine step has a placeholder hash in the example profile, so it must fail closed, not run.
        Assert.Equal(InvocationOutcome.Failed, r.Outcome);
        Assert.Equal(0, rig.Runner.Count);
    }
}

public class InvokerTests
{
    private static Task<InvocationResult> Invoke(Rig rig, string id, InvocationSource src = InvocationSource.Dashboard, Dictionary<string, string>? args = null) =>
        rig.Rt.Invoker.InvokeAsync(new InvocationRequest(id, src, args, null), default);

    [Fact]
    public async Task Unknown_retired_and_prohibited_actions_never_run()
    {
        await using var rig = await Rig.CreateAsync();
        Assert.Equal(InvocationOutcome.Unavailable, (await Invoke(rig, "nope")).Outcome);
        Assert.Equal(InvocationOutcome.Unavailable, (await Invoke(rig, "example.old-thing")).Outcome);
        Assert.Equal(InvocationOutcome.Blocked, (await Invoke(rig, "example.never", args: new() { ["confirmed"] = "true" })).Outcome);
    }

    [Fact]
    public async Task Url_copy_prompt_and_provider_bindings_work_without_a_network()
    {
        await using var rig = await Rig.CreateAsync();
        Assert.Equal(InvocationOutcome.Done, (await Invoke(rig, "example.open-docs")).Outcome);
        Assert.Single(rig.Launcher.Urls);
        Assert.Equal(InvocationOutcome.Done, (await Invoke(rig, "example.copy-review-prompt")).Outcome);
        Assert.Contains("Review the staged change", rig.Clip.Text);
        var ping = await Invoke(rig, "example.provider-ping");
        Assert.Equal(InvocationOutcome.Done, ping.Outcome); Assert.Equal("pong", ping.Message);
    }

    [Fact]
    public async Task Consequential_launch_needs_deliberate_dashboard_confirmation()
    {
        await using var rig = await Rig.CreateAsync();
        Assert.Equal(InvocationOutcome.NeedsReview, (await Invoke(rig, "example.launch-notes", InvocationSource.Keypad)).Outcome);
        Assert.Equal(InvocationOutcome.NeedsReview, (await Invoke(rig, "example.launch-notes", InvocationSource.Keypad, new() { ["confirmed"] = "true" })).Outcome);
        Assert.Empty(rig.Launcher.Launched);
        Assert.Equal(InvocationOutcome.Done, (await Invoke(rig, "example.launch-notes", InvocationSource.Dashboard, new() { ["confirmed"] = "true" })).Outcome);
        Assert.Single(rig.Launcher.Launched);
    }

    [Fact]
    public async Task Only_read_risk_routine_bindings_run_immediately()
    {
        string script = "";
        await using var rig = await Rig.CreateAsync(profile =>
        {
            script = Path.Combine(Directory.GetParent(profile)!.FullName, "r.ps1");
            File.WriteAllText(script, "param([string]$Project,[string]$Detail)\nWrite-Output \"ok $Project\"\n");
            using var f = File.OpenRead(script);
            var h = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(f)).ToLowerInvariant();
            File.WriteAllText(Path.Combine(profile, "routines.json"), System.Text.Json.JsonSerializer.Serialize(new
            {
                routines = new[] { new { id = "routine-project-status", name = "s", shell = "powershell-5.1", scriptPath = script, scriptSha256 = h,
                    parameters = new object[] { new { name = "Project", type = "projectId", allowedValues = (string[]?)null, pattern = (string?)null }, new { name = "Detail", type = "enum", allowedValues = new[] { "short", "full" }, pattern = (string?)null } },
                    workingDirectory = (string?)null, timeoutSeconds = 20 } },
            }));
        });
        var ok = await Invoke(rig, "example.project-status", InvocationSource.Keypad, new() { ["Project"] = "example-alpha" });
        Assert.Equal(InvocationOutcome.Done, ok.Outcome);
        Assert.Equal(1, rig.Runner.Count);
    }

    [Fact]
    public async Task Pinned_and_suggestion_slots_are_handled_separately()
    {
        await using var rig = await Rig.CreateAsync();
        await rig.Rt.Projection.WhenIdleAsync();
        var home = rig.Rt.Projection.CurrentView;
        var pinnedBefore = home.Slots.Where(s => s.Role == SlotRole_Pinned).Select(s => s.ActionId).ToList();
        await rig.Rt.Projection.SetSuggestionsAsync(new[] { "example.open-docs", "example.old-thing", "example.provider-ping" }, default);
        var preview = rig.Rt.Projection.RenderPreview();
        var byTile = preview.Tiles.ToDictionary(t => t.Index);
        Assert.Equal("example.open-docs", byTile[3].Slot.ActionId);
        Assert.Equal("example.old-thing", byTile[4].Slot.ActionId);
        Assert.Equal(pinnedBefore, preview.Tiles.Where(t => t.Slot.Role == SlotRole_Pinned).Select(t => t.Slot.ActionId).ToList());
        Assert.Null(byTile[5].Slot.ActionId); // empty slots never take suggestions
    }

    private const LogiCoolJ.Contracts.Hardware.SlotRole SlotRole_Pinned = LogiCoolJ.Contracts.Hardware.SlotRole.Pinned;

    [Fact]
    public void Suggestion_engine_ranks_by_context_and_skips_unready_actions()
    {
        var a = (string id, string[] ctx, string ready, string risk) => new LibraryAction { Id = id, Name = id, Category = "x", ProviderId = "p", Risk = risk, Confirmation = "none", Readiness = ready, Contexts = ctx };
        var actions = new[] { a("one", new[] { "example-alpha" }, "working", "read"), a("two", new[] { "example-alpha", "code" }, "working", "read"), a("old", new[] { "example-alpha" }, "retired", "read"), a("bad", new[] { "example-alpha" }, "working", "destructive-prohibited"), a("none", new string[0], "working", "read") };
        var ctx = new ContextSnapshot("s", DateTimeOffset.UtcNow, new WindowRef(1, 1, "code", "t", DateTimeOffset.UtcNow), null, null,
            new ProjectResolution(new ProjectRef("example-alpha", "A", null, null), Confidence.Verified, "", Array.Empty<ProjectRef>()), new ReturnTarget(null, null, null, Confidence.Unknown), null);
        Assert.Equal(new[] { "two", "one" }, SuggestionEngine.Rank(ctx, actions, 5));
    }
}
