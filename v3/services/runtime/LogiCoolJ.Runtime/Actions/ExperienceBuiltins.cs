using LogiCoolJ.Contracts.Runtime;
using LogiCoolJ.Runtime.Completion;
using LogiCoolJ.Runtime.Context;
using LogiCoolJ.Runtime.Forge;
using LogiCoolJ.Runtime.Hardware;
using LogiCoolJ.Runtime.Profile;
using LogiCoolJ.Runtime.Workspace;

namespace LogiCoolJ.Runtime.Actions;

/// <summary>Builtins for Completion Catcher, Ready Workspace and Text Forge. Registered once; each is a plain handler.</summary>
public sealed class ExperienceBuiltins
{
    private readonly CompletionEngine _catcher;
    private readonly WorkspaceManager _workspaces;
    private readonly ForgeEngine _forge;
    private readonly ForgeViewState _forgeState;
    private readonly IClipboardAccess _clipboard;
    private readonly Func<ProfileData> _profile;
    private readonly Func<HardwareProjection> _projection;
    private readonly ContextService _context;

    public ExperienceBuiltins(CompletionEngine catcher, WorkspaceManager workspaces, ForgeEngine forge, ForgeViewState forgeState, IClipboardAccess clipboard,
        Func<ProfileData> profile, Func<HardwareProjection> projection, ContextService context)
    { _catcher = catcher; _workspaces = workspaces; _forge = forge; _forgeState = forgeState; _clipboard = clipboard; _profile = profile; _projection = projection; _context = context; }

    public void Register(BuiltinRegistry r)
    {
        r.Register("catcher.open", (q, p, ct) => ShowAsync(q, ViewIds.Catcher, ct));
        r.Register("workspace.show", (q, p, ct) => ShowAsync(q, ViewIds.Workspace, ct));
        r.Register("forge.show", (q, p, ct) => ShowAsync(q, ViewIds.Forge, ct));
        r.Register("catcher.ack", AckAsync);
        r.Register("catcher.return", ReturnAsync);
        r.Register("workspace.open", OpenWorkspaceAsync);
        r.Register("forge.transform", TransformAsync);
        r.Register("forge.copy", CopyAsync);
        r.Register("forge.restore-original", RestoreAsync);
        r.Register("forge.page", async (q, p, ct) => { _forgeState.Offset += ForgeView.PerPage; await _projection().RefreshAsync(); return R(q, InvocationOutcome.Done, "Next templates."); });
    }

    private static InvocationResult R(InvocationRequest q, InvocationOutcome o, string m, string? tx = null, string? rr = null) => new(q.ActionId, o, m, tx, rr);

    private async Task<InvocationResult> ShowAsync(InvocationRequest q, string view, CancellationToken ct)
    {
        await _projection().ShowViewAsync(view, true, ct).ConfigureAwait(false);
        return R(q, InvocationOutcome.Done, $"Showing {view}.");
    }

    private async Task<InvocationResult> AckAsync(InvocationRequest q, IReadOnlyDictionary<string, string> p, CancellationToken ct)
    {
        if (p.TryGetValue("eventId", out var id)) await _catcher.AcknowledgeAsync(id, ct).ConfigureAwait(false);
        else await _catcher.AcknowledgeAllAsync().ConfigureAwait(false);
        return R(q, InvocationOutcome.Done, "Acknowledged.");
    }

    private async Task<InvocationResult> ReturnAsync(InvocationRequest q, IReadOnlyDictionary<string, string> p, CancellationToken ct)
    {
        // Focus changes only on a deliberate owner action.
        if (q.Source is InvocationSource.Recipe or InvocationSource.Routine) return R(q, InvocationOutcome.Blocked, "Return to work needs a deliberate owner action.");
        var id = p.GetValueOrDefault("eventId") ?? _catcher.Active.FirstOrDefault()?.EventId;
        if (id is null) return R(q, InvocationOutcome.Failed, "Nothing to return to.");
        return await _catcher.ReturnToWorkAsync(id, ct).ConfigureAwait(false)
            ? R(q, InvocationOutcome.Done, "Returned to the work window.")
            : R(q, InvocationOutcome.Failed, "The window is not verified any more. Open the project yourself.");
    }

    private async Task<InvocationResult> OpenWorkspaceAsync(InvocationRequest q, IReadOnlyDictionary<string, string> p, CancellationToken ct)
    {
        var id = p.GetValueOrDefault("workspaceId") ?? _workspaces.Workspaces.FirstOrDefault()?.WorkspaceId;
        if (id is null) return R(q, InvocationOutcome.Failed, "No workspace is defined in the profile.");
        try
        {
            var rep = await _workspaces.PrepareAsync(id, null, ct).ConfigureAwait(false);
            var ok = rep.Items.Count(i => i.Outcome is WorkspaceItemOutcome.Opened or WorkspaceItemOutcome.Reused);
            await _projection().RefreshAsync().ConfigureAwait(false);
            return R(q, rep.Complete ? InvocationOutcome.Done : InvocationOutcome.NeedsReview, $"{ok}/{rep.Items.Count} items ready" + (rep.Complete ? "." : "; some need attention in the Dashboard."));
        }
        catch (KeyNotFoundException ex) { return R(q, InvocationOutcome.Failed, ex.Message); }
    }

    private async Task<InvocationResult> TransformAsync(InvocationRequest q, IReadOnlyDictionary<string, string> p, CancellationToken ct)
    {
        var templateId = p.GetValueOrDefault("templateId");
        if (templateId is null) return R(q, InvocationOutcome.Failed, "Choose a template.");
        string? text;
        try
        {
            text = p.GetValueOrDefault("text") ?? _clipboard.GetText();
            // The clipboard may already hold the previous result of this transform: use the original, never re-transform our own output.
            if (p.GetValueOrDefault("text") is null && _forge.Current is { } prev && text == prev.OutputText && prev.OutputText != prev.OriginalText) text = prev.OriginalText;
        }
        catch (ClipboardBusyException) { return R(q, InvocationOutcome.Failed, "The clipboard is busy (another app is using it). Try again in a moment."); }
        if (string.IsNullOrWhiteSpace(text)) return R(q, InvocationOutcome.Failed, "The clipboard has no text to transform.");
        try
        {
            var res = await _forge.TransformAsync(new TransformRequest(Guid.NewGuid().ToString("N")[..12], templateId, text, "", p.GetValueOrDefault("confidential") == "true"), ct).ConfigureAwait(false);
            await _projection().RefreshAsync().ConfigureAwait(false);
            return R(q, res.Route == PrivacyRoute.Blocked ? InvocationOutcome.Blocked : InvocationOutcome.Done, res.RouteLabel);
        }
        catch (KeyNotFoundException ex) { return R(q, InvocationOutcome.Failed, ex.Message); }
    }

    private Task<InvocationResult> CopyAsync(InvocationRequest q, IReadOnlyDictionary<string, string> p, CancellationToken ct)
    {
        var cur = _forge.Current;
        if (cur is null) return Task.FromResult(R(q, InvocationOutcome.Failed, "Nothing transformed yet."));
        if (cur.Route == PrivacyRoute.Blocked) return Task.FromResult(R(q, InvocationOutcome.Blocked, "Blocked route: nothing to copy."));
        _clipboard.SetText(cur.OutputText);
        return Task.FromResult(R(q, InvocationOutcome.Done, "Result copied. The original is kept."));
    }

    private Task<InvocationResult> RestoreAsync(InvocationRequest q, IReadOnlyDictionary<string, string> p, CancellationToken ct)
    {
        var cur = _forge.Current;
        if (cur is null) return Task.FromResult(R(q, InvocationOutcome.Failed, "No original to restore."));
        _clipboard.SetText(cur.OriginalText);
        return Task.FromResult(R(q, InvocationOutcome.Done, "Original restored to the clipboard."));
    }
}
