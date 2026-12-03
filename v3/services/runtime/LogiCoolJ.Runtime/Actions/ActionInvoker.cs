using LogiCoolJ.Contracts.Library;
using LogiCoolJ.Contracts.Runtime;
using LogiCoolJ.Runtime.Context;
using LogiCoolJ.Runtime.Diagnostics;
using LogiCoolJ.Runtime.Privacy;
using LogiCoolJ.Runtime.Profile;
using LogiCoolJ.Runtime.Providers;
using LogiCoolJ.Runtime.Staging;
using LogiCoolJ.Runtime.Storage;

namespace LogiCoolJ.Runtime.Actions;

/// <summary>
/// Single entry point shared by hardware, Dashboard and recipes. Resolves the action and its binding, applies the risk gate,
/// then dispatches by binding kind. Only Routine bindings from the allowlist run immediately without staging.
/// </summary>
public sealed class ActionInvoker : IActionInvoker
{
    private readonly Func<ProfileData> _profile;
    private readonly BuiltinRegistry _builtins;
    private readonly IRoutineRunner _routines;
    private readonly ProviderRegistry _providers;
    private readonly ISystemLauncher _launcher;
    private readonly IClipboardAccess _clipboard;
    private readonly PrivacyRouter _privacy;
    private readonly DiagnosticsService _diag;
    private readonly JsonlLog _history;
    private readonly TimeProvider _time;
    private RecipeEngine? _recipes;

    public ActionInvoker(Func<ProfileData> profile, BuiltinRegistry builtins, IRoutineRunner routines, ProviderRegistry providers,
        ISystemLauncher launcher, IClipboardAccess clipboard, PrivacyRouter privacy, DiagnosticsService diag, JsonlLog history, TimeProvider time)
    {
        _profile = profile; _builtins = builtins; _routines = routines; _providers = providers; _launcher = launcher;
        _clipboard = clipboard; _privacy = privacy; _diag = diag; _history = history; _time = time;
    }

    internal void AttachRecipes(RecipeEngine engine) => _recipes = engine;

    public async Task<InvocationResult> InvokeAsync(InvocationRequest request, CancellationToken cancellationToken)
    {
        var result = await InvokeCoreAsync(request, cancellationToken).ConfigureAwait(false);
        try
        {
            _history.Append(new { kind = "invocation", at = _time.GetUtcNow(), actionId = request.ActionId, source = request.Source.ToString(), outcome = result.Outcome.ToString(), message = _privacy.RedactForStorage(result.Message), result.TransactionId });
        }
        catch (IOException) { }
        return result;
    }

    private async Task<InvocationResult> InvokeCoreAsync(InvocationRequest request, CancellationToken ct)
    {
        var profile = _profile();
        var args = request.Arguments ?? new Dictionary<string, string>();
        var action = profile.FindAction(request.ActionId);
        var recipe = action is null ? profile.FindRecipe(request.ActionId) : null;
        var binding = profile.FindBinding(request.ActionId);

        // Built-ins work without library entries so a bare profile still has MasterShell.
        if (action is null && recipe is null && binding is null && _builtins.TryGet(request.ActionId, out var direct))
            return await SafeAsync(request, () => direct(request, args, ct)).ConfigureAwait(false);
        if (action is null && recipe is null)
            return Fail(request, InvocationOutcome.Unavailable, $"Action '{request.ActionId}' is not in the library.");

        var readiness = action?.Readiness ?? recipe!.Readiness;
        var risk = action?.Risk ?? recipe!.Risk;
        var confirmation = action?.Confirmation ?? recipe!.Confirmation;
        if (readiness is Readiness.Obsolete or Readiness.Retired)
            return Fail(request, InvocationOutcome.Unavailable, $"Action is {readiness}.");
        if (risk == Risks.DestructiveProhibited)
            return Fail(request, InvocationOutcome.Blocked, "This action is marked destructive-prohibited and can never run from Logi Cool J.");

        if (binding is null && recipe is not null) binding = new ActionBinding(recipe.Id, BindingKinds.Recipe, new Dictionary<string, string> { ["recipeId"] = recipe.Id });
        if (binding is null && _builtins.TryGet(request.ActionId, out var implicitBuiltin))
            return await SafeAsync(request, () => implicitBuiltin(request, args, ct)).ConfigureAwait(false);
        if (binding is null) return Fail(request, InvocationOutcome.Unavailable, "No binding is configured for this action.");

        // Consequential bindings need the Dashboard's deliberate confirmation (an AI guess, a chord or a replayed button grants nothing).
        // Recipes are gated like every other consequential kind (built-ins carry their own grant and arming gates).
        var needsConfirm = binding.Kind is BindingKinds.Launch or BindingKinds.Url or BindingKinds.Provider or BindingKinds.Recipe
            && (risk != Risks.Read || confirmation is Confirmations.Approve or Confirmations.TypedConfirmation);
        if (needsConfirm && !(request.Source == InvocationSource.Dashboard && args.TryGetValue("confirmed", out var c) && c == "true"))
            return Fail(request, InvocationOutcome.NeedsReview, $"Review required: {risk} action with {confirmation} confirmation. Confirm it in the Dashboard.");

        try
        {
            switch (binding.Kind)
            {
                case BindingKinds.Builtin:
                    if (!binding.Parameters.TryGetValue("builtin", out var bid) || !_builtins.TryGet(bid, out var h))
                        return Fail(request, InvocationOutcome.Unavailable, "Built-in is not available.");
                    return await h(request, Merge(binding.Parameters, args), ct).ConfigureAwait(false);

                case BindingKinds.CopyPrompt:
                {
                    var text = binding.Parameters.TryGetValue("text", out var t) ? t
                        : binding.Parameters.TryGetValue("templateId", out var tid) ? recipe?.Prompt ?? profile.FindRecipe(tid)?.Prompt : null;
                    if (string.IsNullOrEmpty(text)) return Fail(request, InvocationOutcome.Failed, "No prompt text is configured.");
                    _clipboard.SetText(text);
                    return new InvocationResult(request.ActionId, InvocationOutcome.Done, "Prompt copied to the clipboard.", null, null);
                }

                case BindingKinds.Url:
                    if (!binding.Parameters.TryGetValue("url", out var url)) return Fail(request, InvocationOutcome.Failed, "No URL configured.");
                    _launcher.OpenUrl(url);
                    return new InvocationResult(request.ActionId, InvocationOutcome.Done, "Opened in the default browser.", null, null);

                case BindingKinds.Launch:
                    if (!binding.Parameters.TryGetValue("path", out var path)) return Fail(request, InvocationOutcome.Failed, "No path configured.");
                    _launcher.Launch(path, binding.Parameters.GetValueOrDefault("args"), binding.Parameters.GetValueOrDefault("workingDirectory"));
                    return new InvocationResult(request.ActionId, InvocationOutcome.Done, "Launched.", null, null);

                case BindingKinds.Routine:
                {
                    if (risk != Risks.Read) return Fail(request, InvocationOutcome.Blocked, "Only risk 'read' routines can run immediately.");
                    if (!binding.Parameters.TryGetValue("routineId", out var rid)) return Fail(request, InvocationOutcome.Failed, "No routine configured.");
                    // Binding-fixed parameters are authoritative: a caller can only supply what the binding does not fix.
                    var rp = args.Where(kv => kv.Key != "confirmed" && !binding.Parameters.ContainsKey(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
                    foreach (var kv in binding.Parameters) if (kv.Key != "routineId") rp[kv.Key] = kv.Value;
                    var r = await _routines.RunRoutineAsync(rid, rp, ct).ConfigureAwait(false);
                    var ok = r.ExitCode == 0 && !r.TimedOut && !r.Cancelled;
                    return new InvocationResult(request.ActionId, ok ? InvocationOutcome.Done : InvocationOutcome.Failed,
                        ok ? "Routine finished." : r.TimedOut ? "Routine timed out." : $"Routine exited with {r.ExitCode?.ToString() ?? "no exit code"}.", null, r.FullOutputPath);
                }

                case BindingKinds.Recipe:
                    if (_recipes is null) return Fail(request, InvocationOutcome.Unavailable, "Recipe engine is not available.");
                    if (!binding.Parameters.TryGetValue("recipeId", out var recId)) recId = recipe?.Id ?? request.ActionId;
                    return await _recipes.RunAsync(request, recId, ct).ConfigureAwait(false);

                case BindingKinds.Provider:
                {
                    if (!binding.Parameters.TryGetValue("providerId", out var pid) || !binding.Parameters.TryGetValue("capability", out var cap))
                        return Fail(request, InvocationOutcome.Failed, "Provider binding needs providerId and capability.");
                    var pp = Merge(binding.Parameters, args);
                    var pr = await _providers.InvokeAsync(new ProviderInvocation(pid, cap, pp), ct).ConfigureAwait(false);
                    return pr.Success
                        ? new InvocationResult(request.ActionId, InvocationOutcome.Done, pr.Output ?? "Done.", null, null)
                        : Fail(request, InvocationOutcome.Failed, pr.Error ?? "Provider call failed.");
                }

                default:
                    return Fail(request, InvocationOutcome.Unavailable, $"Binding kind '{binding.Kind}' is not supported.");
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is RoutineException or StagingException or IOException or ArgumentException or System.ComponentModel.Win32Exception or SecretUnavailableException)
        {
            _diag.Record(DiagnosticLevel.Warning, "actions", "action.failed", $"{request.ActionId}: {ex.Message}");
            return Fail(request, ex is RoutineException { Code: "hash-mismatch" } ? InvocationOutcome.Blocked : InvocationOutcome.Failed, ex.Message);
        }
    }

    private static Dictionary<string, string> Merge(IReadOnlyDictionary<string, string> a, IReadOnlyDictionary<string, string> b)
    {
        // The binding's own parameters win over caller arguments (callers fill only what the binding leaves open).
        var d = new Dictionary<string, string>(b.Where(kv => kv.Key != "confirmed"));
        foreach (var kv in a) d[kv.Key] = kv.Value;
        return d;
    }

    private async Task<InvocationResult> SafeAsync(InvocationRequest request, Func<Task<InvocationResult>> call)
    {
        try { return await call().ConfigureAwait(false); }
        catch (IOException ex) { _diag.Record(DiagnosticLevel.Warning, "actions", "action.failed", $"{request.ActionId}: {ex.Message}"); return Fail(request, InvocationOutcome.Failed, ex.Message); }
    }

    private static InvocationResult Fail(InvocationRequest r, InvocationOutcome o, string message) => new(r.ActionId, o, message, null, null);
}
