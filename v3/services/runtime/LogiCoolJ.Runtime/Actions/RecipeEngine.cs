using LogiCoolJ.Contracts.Library;
using LogiCoolJ.Contracts.Runtime;
using LogiCoolJ.Runtime.Profile;

namespace LogiCoolJ.Runtime.Actions;

public sealed record RecipeStepResult(int Step, InvocationOutcome Outcome, string Message, DateTimeOffset StartedAt, DateTimeOffset FinishedAt);

/// <summary>
/// Runs a recipe's deterministic steps. A step runs as soon as every step it depends on has finished successfully; steps with
/// no unmet dependencies run in parallel. A failed step skips only its dependents. AI steps are not executed in v1.
/// </summary>
public sealed class RecipeEngine
{
    private const int MaxDepth = 4;
    private readonly Func<ProfileData> _profile;
    private readonly IActionInvoker _invoker;
    private readonly TimeProvider _time;
    private readonly AsyncLocal<int> _depth = new();

    public RecipeEngine(Func<ProfileData> profile, IActionInvoker invoker, TimeProvider time) { _profile = profile; _invoker = invoker; _time = time; }

    public IReadOnlyList<RecipeStepResult> LastSteps { get; private set; } = Array.Empty<RecipeStepResult>();

    public async Task<InvocationResult> RunAsync(InvocationRequest request, string recipeId, CancellationToken ct)
    {
        var recipe = _profile().FindRecipe(recipeId);
        if (recipe is null) return new(request.ActionId, InvocationOutcome.Unavailable, $"Recipe '{recipeId}' not found.", null, null);
        if (_depth.Value >= MaxDepth) return new(request.ActionId, InvocationOutcome.Blocked, "Recipe nesting is too deep.", null, null);

        var steps = recipe.DeterministicSteps.OrderBy(s => s.Step).ToList();
        if (steps.Count == 0) return new(request.ActionId, InvocationOutcome.Done, "Recipe has no deterministic steps (AI steps do not run in v1).", null, null);
        var numbers = steps.Select(s => s.Step).ToHashSet();
        foreach (var s in steps)
            foreach (var d in s.DependsOn ?? Array.Empty<int>())
                if (!numbers.Contains(d)) return new(request.ActionId, InvocationOutcome.Blocked, $"Step {s.Step} depends on unknown step {d}.", null, null);
        if (HasCycle(steps)) return new(request.ActionId, InvocationOutcome.Blocked, "Recipe dependencies contain a cycle.", null, null);

        _depth.Value++;
        try
        {
            var tasks = new Dictionary<int, Task<RecipeStepResult>>();
            foreach (var s in steps) // dependencies always have lower task creation order after a topological pass
                tasks[s.Step] = null!;
            var order = Topological(steps);
            foreach (var s in order)
            {
                var deps = (s.DependsOn ?? Array.Empty<int>()).Select(d => tasks[d]).ToList();
                tasks[s.Step] = RunStep(request, s, deps, ct);
            }
            var results = (await Task.WhenAll(tasks.Values).ConfigureAwait(false)).OrderBy(r => r.Step).ToList();
            LastSteps = results;
            var failed = results.Count(r => r.Outcome is InvocationOutcome.Failed or InvocationOutcome.Unavailable or InvocationOutcome.Blocked);
            var review = results.Any(r => r.Outcome is InvocationOutcome.Staged or InvocationOutcome.NeedsReview);
            var outcome = failed > 0 ? InvocationOutcome.Failed : review ? InvocationOutcome.NeedsReview : InvocationOutcome.Done;
            var msg = $"{results.Count(r => r.Outcome == InvocationOutcome.Done)}/{results.Count} steps done"
                + (review ? ", some steps need review" : "") + (failed > 0 ? $", {failed} failed or skipped" : "") + ".";
            return new InvocationResult(request.ActionId, outcome, msg, null, null);
        }
        finally { _depth.Value--; }
    }

    private async Task<RecipeStepResult> RunStep(InvocationRequest parent, RecipeStep step, List<Task<RecipeStepResult>> deps, CancellationToken ct)
    {
        var prior = await Task.WhenAll(deps).ConfigureAwait(false);
        var started = _time.GetUtcNow();
        var bad = prior.FirstOrDefault(p => p.Outcome is not (InvocationOutcome.Done));
        if (bad is not null)
            return new RecipeStepResult(step.Step, InvocationOutcome.Blocked, $"Skipped: step {bad.Step} did not complete.", started, _time.GetUtcNow());
        if (step.CapabilityRefs is null || step.CapabilityRefs.Count == 0)
            return new RecipeStepResult(step.Step, InvocationOutcome.Done, "No automated action; instruction only.", started, _time.GetUtcNow());

        foreach (var refId in step.CapabilityRefs)
        {
            ct.ThrowIfCancellationRequested();
            var r = await _invoker.InvokeAsync(new InvocationRequest(refId, InvocationSource.Recipe, parent.Arguments, parent.ContextSnapshotId), ct).ConfigureAwait(false);
            if (r.Outcome != InvocationOutcome.Done)
                return new RecipeStepResult(step.Step, r.Outcome, $"{refId}: {r.Message}", started, _time.GetUtcNow());
        }
        return new RecipeStepResult(step.Step, InvocationOutcome.Done, "Done.", started, _time.GetUtcNow());
    }

    private static bool HasCycle(List<RecipeStep> steps)
    {
        var visiting = new HashSet<int>(); var done = new HashSet<int>();
        var map = steps.ToDictionary(s => s.Step);
        bool Visit(int n)
        {
            if (done.Contains(n)) return false;
            if (!visiting.Add(n)) return true;
            foreach (var d in map[n].DependsOn ?? Array.Empty<int>()) if (Visit(d)) return true;
            visiting.Remove(n); done.Add(n); return false;
        }
        return steps.Any(s => Visit(s.Step));
    }

    private static List<RecipeStep> Topological(List<RecipeStep> steps)
    {
        var map = steps.ToDictionary(s => s.Step);
        var result = new List<RecipeStep>(); var seen = new HashSet<int>();
        void Visit(int n)
        {
            if (!seen.Add(n)) return;
            foreach (var d in map[n].DependsOn ?? Array.Empty<int>()) Visit(d);
            result.Add(map[n]);
        }
        foreach (var s in steps) Visit(s.Step);
        return result;
    }
}
