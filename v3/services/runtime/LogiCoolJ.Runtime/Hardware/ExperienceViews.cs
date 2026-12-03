using LogiCoolJ.Contracts.Hardware;
using LogiCoolJ.Contracts.Runtime;
using LogiCoolJ.Runtime.Completion;
using LogiCoolJ.Runtime.Forge;
using LogiCoolJ.Runtime.Workspace;

namespace LogiCoolJ.Runtime.Hardware;

public static class ViewIds
{
    public const string Catcher = "catcher";
    public const string Workspace = "workspace";
    public const string Forge = "forge";
}

internal static class ViewHelpers
{
    public static SlotAssignment Empty(int i) => new(i, SlotRole.Empty, null, null, null, LiveState.Idle, null);
    public static SlotAssignment Back(int i) => new(i, SlotRole.Pinned, "nav.back", "Back", "back", LiveState.Idle, null);
    public static string Short(string s, int n) => s.Length > n ? s[..n] : s;
}

public static class CatcherView
{
    public static LiveState StateFor(CompletionItem i) => i.Stale ? LiveState.Stale : i.Event.Kind switch
    {
        CompletionKind.Completed => LiveState.Completed,
        CompletionKind.Failed => LiveState.Failed,
        CompletionKind.NeedsInput => LiveState.NeedsInput,
        CompletionKind.Unavailable => LiveState.Offline,
        _ => LiveState.Stale,
    };

    public static DynamicView Build(CompletionEngine engine)
    {
        var slots = new SlotAssignment[9];
        var args = new Dictionary<int, IReadOnlyDictionary<string, string>>();
        var items = engine.Items().Take(5).ToList();
        for (var i = 0; i < 5; i++)
        {
            if (i < items.Count)
            {
                var it = items[i];
                var label = it.ProjectName ?? (it.Event.WorkingDirectory is null ? "Claude" : Path.GetFileName(it.Event.WorkingDirectory.TrimEnd('\\', '/')));
                slots[i] = new SlotAssignment(i, SlotRole.Workspace, "catcher.item", ViewHelpers.Short(label, 10), it.Event.Kind == CompletionKind.NeedsInput ? "warn" : "check", StateFor(it),
                    it.Stale ? "OLD" : it.Event.Kind == CompletionKind.NeedsInput ? "?" : it.Event.Kind == CompletionKind.Failed ? "ERR" : "OK");
                args[i] = new Dictionary<string, string> { ["eventId"] = it.Event.EventId };
            }
            else slots[i] = ViewHelpers.Empty(i);
        }
        slots[5] = new SlotAssignment(5, SlotRole.Pinned, "catcher.ack", "Ack", "check", LiveState.Idle, null);
        slots[6] = new SlotAssignment(6, SlotRole.Pinned, "catcher.return", "Return", "return", LiveState.Idle, null);
        slots[7] = ViewHelpers.Empty(7);
        slots[8] = ViewHelpers.Back(8);
        return new DynamicView(new SurfaceView(ViewIds.Catcher, "Catcher", slots, true), args);
    }
}

public static class WorkspaceView
{
    public static DynamicView Build(WorkspaceManager manager)
    {
        var slots = new SlotAssignment[9];
        var args = new Dictionary<int, IReadOnlyDictionary<string, string>>();
        var ws = manager.Workspaces.Take(5).ToList();
        for (var i = 0; i < 5; i++)
        {
            if (i < ws.Count)
            {
                var rep = manager.LastReport(ws[i].WorkspaceId);
                var state = rep is null ? LiveState.Idle : rep.Complete ? LiveState.Completed : LiveState.NeedsInput;
                slots[i] = new SlotAssignment(i, SlotRole.Workspace, "workspace.item", ViewHelpers.Short(ws[i].WorkspaceId.Replace("workspace-", "").Replace("ws-", ""), 10), "home", state, rep is null ? null : rep.Complete ? "OK" : "PART");
                args[i] = new Dictionary<string, string> { ["workspaceId"] = ws[i].WorkspaceId };
            }
            else slots[i] = ViewHelpers.Empty(i);
        }
        for (var i = 5; i < 8; i++) slots[i] = ViewHelpers.Empty(i);
        slots[8] = ViewHelpers.Back(8);
        return new DynamicView(new SurfaceView(ViewIds.Workspace, "Workspace", slots, true), args);
    }
}

public sealed class ForgeViewState { public int Offset; }

public static class ForgeView
{
    public const int PerPage = 7;

    public static DynamicView Build(ForgeEngine forge, ForgeViewState state)
    {
        var slots = new SlotAssignment[9];
        var args = new Dictionary<int, IReadOnlyDictionary<string, string>>();
        var templates = forge.Templates.Where(t => t.Engine == TransformEngineKind.Deterministic).ToList();
        var offset = templates.Count == 0 ? 0 : state.Offset % templates.Count;
        var cur = forge.Current?.TemplateId;
        for (var i = 0; i < PerPage; i++)
        {
            if (i < templates.Count)
            {
                var t = templates[(offset + i) % templates.Count];
                slots[i] = new SlotAssignment(i, SlotRole.Workspace, "forge.transform", ViewHelpers.Short(t.Name.Replace("Sanitized / redacted", "Sanitize"), 10), "FG", cur == t.TemplateId ? LiveState.Completed : LiveState.Idle, cur == t.TemplateId ? "OK" : null);
                args[i] = new Dictionary<string, string> { ["templateId"] = t.TemplateId };
            }
            else slots[i] = ViewHelpers.Empty(i);
        }
        slots[7] = new SlotAssignment(7, SlotRole.Pinned, "forge.page", "More", "+", LiveState.Idle, null);
        slots[8] = ViewHelpers.Back(8);
        return new DynamicView(new SurfaceView(ViewIds.Forge, "Text Forge", slots, true), args);
    }
}
