using LogiCoolJ.Contracts.Library;
using LogiCoolJ.Contracts.Runtime;

namespace LogiCoolJ.Runtime.Actions;

/// <summary>Ranks library actions for Suggestion slots from the current context. Pinned slots are never touched by this.</summary>
public static class SuggestionEngine
{
    public static IReadOnlyList<string> Rank(ContextSnapshot? ctx, IEnumerable<LibraryAction> actions, int max)
    {
        if (ctx is null) return Array.Empty<string>();
        var keys = new List<string>();
        if (ctx.Mode is not null) keys.Add(ctx.Mode);
        if (ctx.Project.Project is not null) keys.Add(ctx.Project.Project.ProjectId);
        if (ctx.Foreground is not null) keys.Add(ctx.Foreground.ProcessName);
        return actions
            .Where(a => a.Readiness is Readiness.Working or Readiness.Candidate && a.Risk != Risks.DestructiveProhibited)
            .Select(a => (a, score: a.Contexts.Count(c => keys.Any(k => string.Equals(c, k, StringComparison.OrdinalIgnoreCase)))))
            .Where(x => x.score > 0)
            .OrderByDescending(x => x.score).ThenBy(x => x.a.Id, StringComparer.Ordinal)
            .Take(max).Select(x => x.a.Id).ToList();
    }
}
