using System.Diagnostics;
using LogiCoolJ.Contracts.Runtime;
using LogiCoolJ.Runtime.Context;
using LogiCoolJ.Runtime.Diagnostics;
using LogiCoolJ.Runtime.Profile;
using LogiCoolJ.Runtime.Storage;

namespace LogiCoolJ.Runtime.Workspace;

/// <summary>
/// Ready Workspace: resolve the project once, snapshot the open windows once, prepare independent items in parallel, reuse a
/// verified existing window instead of opening a duplicate, and report partial success. Preparation never types, never changes
/// focus and never runs a command.
/// </summary>
public sealed class WorkspaceManager : IWorkspaceManager
{
    private static readonly string[] TerminalProcesses = { "windowsterminal", "powershell", "pwsh", "cmd", "conhost", "openconsole" };

    private readonly Func<ProfileData> _profile;
    private readonly IWindowApi _windows;
    private readonly ISystemLauncher _launcher;
    private readonly DiagnosticsService _diag;
    private readonly RuntimeEventBus _bus;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private readonly Dictionary<string, WorkspaceReport> _reports = new();

    public WorkspaceManager(Func<ProfileData> profile, IWindowApi windows, ISystemLauncher launcher, DiagnosticsService diag, RuntimeEventBus bus, TimeProvider time)
    { _profile = profile; _windows = windows; _launcher = launcher; _diag = diag; _bus = bus; _time = time; }

    public IReadOnlyList<WorkspaceIntent> Workspaces => _profile().Workspaces;

    public WorkspaceReport? LastReport(string workspaceId) { lock (_gate) return _reports.GetValueOrDefault(workspaceId); }

    public Task<WorkspaceReport> PrepareAsync(string workspaceId, IProgress<WorkspaceItemResult>? progress, CancellationToken cancellationToken) =>
        PrepareItemsAsync(workspaceId, null, progress, cancellationToken);

    /// <summary>Prepare all items, or only <paramref name="itemIds"/> (retry). Retried results replace their earlier entries.</summary>
    public async Task<WorkspaceReport> PrepareItemsAsync(string workspaceId, IReadOnlyCollection<string>? itemIds, IProgress<WorkspaceItemResult>? progress, CancellationToken ct)
    {
        var intent = Workspaces.FirstOrDefault(w => w.WorkspaceId == workspaceId) ?? throw new KeyNotFoundException($"Workspace '{workspaceId}' does not exist.");
        var project = _profile().FindProject(intent.ProjectId);
        var items = intent.Items.OrderBy(i => i.Order).Where(i => itemIds is null || itemIds.Contains(i.ItemId)).ToList();
        var snapshot = _windows.ListTopLevel(); // resolve once

        async Task<WorkspaceItemResult> One(WorkspaceItem item)
        {
            var sw = Stopwatch.StartNew();
            WorkspaceItemResult r;
            try { r = project is null ? new(item.ItemId, WorkspaceItemOutcome.Failed, null, $"Project '{intent.ProjectId}' is not registered.", sw.Elapsed) : await Task.Run(() => Prepare(item, project, snapshot, sw), ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _diag.Record(DiagnosticLevel.Warning, "workspace", "workspace.item-failed", $"{item.Label}: {ex.GetType().Name}");
                r = new(item.ItemId, WorkspaceItemOutcome.Failed, null, ex is FileNotFoundException or DirectoryNotFoundException ? "Target not found." : "Could not open it (" + ex.GetType().Name + ").", sw.Elapsed);
            }
            try { progress?.Report(r); } catch { }
            return r;
        }

        var results = (await Task.WhenAll(items.Select(One)).ConfigureAwait(false)).ToList();
        if (itemIds is not null && LastReport(workspaceId) is { } prior)
        {
            var kept = prior.Items.Where(p => !itemIds.Contains(p.ItemId));
            results = kept.Concat(results).ToList();
        }
        var order = intent.Items.ToDictionary(i => i.ItemId, i => i.Order);
        results = results.OrderBy(r => order.GetValueOrDefault(r.ItemId)).ToList();
        var required = intent.Items.Where(i => i.Required).Select(i => i.ItemId).ToHashSet();
        var complete = results.Where(r => required.Contains(r.ItemId)).All(r => r.Outcome is WorkspaceItemOutcome.Opened or WorkspaceItemOutcome.Reused)
            && results.All(r => r.Outcome != WorkspaceItemOutcome.Failed);
        var report = new WorkspaceReport(workspaceId, intent.ProjectId, results, complete, _time.GetUtcNow());
        lock (_gate) _reports[workspaceId] = report;
        _bus.Publish("workspace.changed", new { workspaceId, complete }, persist: true);
        return report;
    }

    private WorkspaceItemResult Prepare(WorkspaceItem item, ProjectRecord project, IReadOnlyList<WindowRef> windows, Stopwatch sw)
    {
        WorkspaceItemResult R(WorkspaceItemOutcome o, WindowRef? w, string? d) => new(item.ItemId, o, w, d, sw.Elapsed);
        var root = project.RootPath;
        var target = Expand(item.Target, root, item.Kind);
        var settings = _profile().Settings;

        switch (item.Kind)
        {
            case WorkspaceItemKind.ProjectFolder:
            {
                var path = string.IsNullOrWhiteSpace(target) ? root : target;
                if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return R(WorkspaceItemOutcome.Missing, null, "Folder does not exist.");
                var leaf = Leaf(path);
                var hit = leaf.Length == 0 ? null : Single(windows.Where(w => w.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase) && (w.Title.Equals(leaf, StringComparison.OrdinalIgnoreCase) || w.Title.Equals(path.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))));
                if (hit is not null) return R(WorkspaceItemOutcome.Reused, hit, "Existing Explorer window.");
                _launcher.Launch("explorer.exe", Quote(path), null);
                return R(WorkspaceItemOutcome.Opened, null, "Opened in Explorer.");
            }
            case WorkspaceItemKind.File:
            {
                if (!File.Exists(target)) return R(WorkspaceItemOutcome.Missing, null, "File does not exist.");
                var name = Path.GetFileName(target);
                // Reuse needs process evidence: only the configured editor's own window counts, and the title must name the file as a whole token.
                var editorProc = string.IsNullOrWhiteSpace(settings.EditorPath) ? null : Path.GetFileNameWithoutExtension(settings.EditorPath);
                var parent = Leaf(Path.GetDirectoryName(target) ?? "");
                var rootLeaf = Leaf(root ?? "");
                bool PathEvidence(WindowRef w) => (parent.Length > 0 && Completion.CompletionEngine.TitleNames(w.Title, parent, Path.GetDirectoryName(target) ?? parent))
                    || (rootLeaf.Length > 0 && Completion.CompletionEngine.TitleNames(w.Title, rootLeaf, root!));
                var hit = name.Length == 0 ? null
                    : Single(windows.Where(w => !w.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase) && !TerminalProcesses.Contains(w.ProcessName.ToLowerInvariant())
                        && Completion.CompletionEngine.TitleNames(w.Title, name, target)
                        && (editorProc is not null ? w.ProcessName.Equals(editorProc, StringComparison.OrdinalIgnoreCase) : PathEvidence(w))));
                if (hit is not null) return R(WorkspaceItemOutcome.Reused, hit, "Already open.");
                if (!string.IsNullOrWhiteSpace(settings.EditorPath)) _launcher.Launch(settings.EditorPath!, Quote(target), root);
                else _launcher.Launch(target, null, root);
                return R(WorkspaceItemOutcome.Opened, null, string.IsNullOrWhiteSpace(settings.EditorPath) ? "Opened with the default app." : "Opened in the configured editor.");
            }
            case WorkspaceItemKind.Terminal:
            {
                var dir = string.IsNullOrWhiteSpace(target) ? root : target;
                if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return R(WorkspaceItemOutcome.Missing, null, "Directory does not exist.");
                var leaf = Leaf(dir);
                // Terminal process, and the title carries the full path or the folder name as a whole token. Ambiguous or weak evidence opens a new one.
                var hit = leaf.Length == 0 ? Single(windows.Where(w => TerminalProcesses.Contains(w.ProcessName.ToLowerInvariant()) && w.Title.Contains(dir.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)))
                    : Single(windows.Where(w => TerminalProcesses.Contains(w.ProcessName.ToLowerInvariant()) && Completion.CompletionEngine.TitleNames(w.Title, leaf, dir)));
                if (hit is not null) return R(WorkspaceItemOutcome.Reused, hit, "Existing terminal for this folder.");
                _launcher.OpenTerminal(dir);
                return R(WorkspaceItemOutcome.Opened, null, "Opened a terminal (nothing was typed).");
            }
            case WorkspaceItemKind.Conversation:
            {
                if (target.StartsWith("app:", StringComparison.OrdinalIgnoreCase))
                {
                    var proc = target[4..];
                    var hit = Single(windows.Where(w => w.ProcessName.Equals(proc, StringComparison.OrdinalIgnoreCase)));
                    return hit is not null ? R(WorkspaceItemOutcome.Reused, hit, "App is running (not focused).") : R(WorkspaceItemOutcome.Missing, null, $"{proc} is not running or has several windows.");
                }
                if (Uri.TryCreate(target, UriKind.Absolute, out var u) && u.Scheme is "http" or "https")
                {
                    _launcher.OpenUrl(target);
                    return R(WorkspaceItemOutcome.Opened, null, "Opened in the default browser.");
                }
                return R(WorkspaceItemOutcome.Failed, null, "Conversation target must be an http(s) URL or app:<process>.");
            }
            case WorkspaceItemKind.Tool:
            {
                var exeName = Path.GetFileNameWithoutExtension(target);
                var hit = Single(windows.Where(w => w.ProcessName.Equals(exeName, StringComparison.OrdinalIgnoreCase)));
                if (hit is not null) return R(WorkspaceItemOutcome.Reused, hit, "Already running.");
                if (Path.IsPathRooted(target) && !File.Exists(target)) return R(WorkspaceItemOutcome.Missing, null, "Program does not exist.");
                _launcher.Launch(target, null, root);
                return R(WorkspaceItemOutcome.Opened, null, "Launched.");
            }
            case WorkspaceItemKind.Url:
                if (!(Uri.TryCreate(target, UriKind.Absolute, out var url) && url.Scheme is "http" or "https")) return R(WorkspaceItemOutcome.Failed, null, "Not an http(s) URL.");
                _launcher.OpenUrl(target);
                return R(WorkspaceItemOutcome.Opened, null, "Opened in the default browser.");
            default:
                return R(WorkspaceItemOutcome.Skipped, null, "Unsupported item kind.");
        }
    }

    private static string Expand(string target, string? root, WorkspaceItemKind kind)
    {
        target = (target ?? "").Trim();
        if (root is null) return target;
        target = target.Replace("{root}", root, StringComparison.OrdinalIgnoreCase);
        var relative = target.Length > 0 && !Path.IsPathRooted(target) && !target.StartsWith("app:", StringComparison.OrdinalIgnoreCase)
            && !target.Contains("://") && (kind is WorkspaceItemKind.File or WorkspaceItemKind.ProjectFolder or WorkspaceItemKind.Terminal || target.Contains('\\') || target.Contains('/'));
        if (relative) target = Path.Combine(root, target);
        return target;
    }

    private static string Leaf(string path) => Path.GetFileName(path.TrimEnd('\\', '/'));
    private static string Quote(string p) => "\"" + p + "\"";
    private static WindowRef? Single(IEnumerable<WindowRef> hits) { var l = hits.Take(2).ToList(); return l.Count == 1 ? l[0] : null; }
}
