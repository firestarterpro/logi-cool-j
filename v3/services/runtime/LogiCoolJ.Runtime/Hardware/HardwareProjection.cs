using LogiCoolJ.Contracts.Hardware;
using LogiCoolJ.Contracts.Library;
using LogiCoolJ.Contracts.Runtime;
using LogiCoolJ.Runtime.Actions;
using LogiCoolJ.Runtime.Diagnostics;
using LogiCoolJ.Runtime.Profile;
using LogiCoolJ.Runtime.Staging;
using LogiCoolJ.Runtime.Storage;

namespace LogiCoolJ.Runtime.Hardware;

public enum NavScope { Tiles, Views }

public sealed record PreviewTile(int Index, SlotAssignment Slot, Bitmap32 Image);

public sealed record ProjectionPreview(string ViewId, string Title, IReadOnlyList<string> Stack, int? SelectedTile, NavScope Scope, IReadOnlyList<PreviewTile> Tiles, int TileWidth, int TileHeight);

/// <summary>
/// Renders views to 3x3 tile bitmaps plus edge glow and routes gestures to invocations (lock "Hardware interaction conventions").
/// Rotation never commits. Choose on a staged item runs it only when its approval is current; otherwise it opens review.
/// Pinned slots never move; only Suggestion slots take context suggestions.
/// </summary>
public sealed class HardwareProjection : IHardwareProjection, IDisposable
{
    private readonly object _gate = new();
    private readonly IHardwareService _hw;
    private readonly Func<ProfileData> _profile;
    private readonly IActionInvoker _invoker;
    private readonly StagingService _staging;
    private readonly TimeProvider _time;
    private readonly DiagnosticsService _diag;
    private readonly RuntimeEventBus _bus;

    private readonly List<string> _stack = new();
    private readonly List<int?> _selections = new();
    private readonly Dictionary<string, Func<DynamicView>> _dynamic = new();
    private readonly Dictionary<string, (LiveState State, string? Badge)> _overlay = new();
    private readonly Dictionary<(string Device, ControlId Control), (SlotAssignment Slot, IReadOnlyDictionary<string, string>? Args)> _frozen = new();
    private readonly Dictionary<(string View, int Tile), string> _suggestions = new();
    private SurfaceView _current;
    private IReadOnlyDictionary<int, IReadOnlyDictionary<string, string>> _currentArgs = new Dictionary<int, IReadOnlyDictionary<string, string>>();
    private int? _selected;
    private NavScope _scope = NavScope.Tiles;
    private long _generation;
    private Task _tail = Task.CompletedTask;
    private bool _attached;
    private sealed record Armed(string TransactionId, int Tile, string Fingerprint, DateTimeOffset Expires);
    private Armed? _armed;
    private ITimer? _armTimer;
    public static readonly TimeSpan ArmWindow = TimeSpan.FromSeconds(4);

    public event EventHandler<SurfaceView>? ViewChanged;
    public event EventHandler<string>? ReviewRequested;
    public event EventHandler<(string? ActionId, string? TransactionId)>? DetailRequested;
    public event EventHandler? DashboardRequested;

    public HardwareProjection(IHardwareService hw, Func<ProfileData> profile, IActionInvoker invoker, StagingService staging, TimeProvider time, DiagnosticsService diag, RuntimeEventBus bus)
    {
        _hw = hw; _profile = profile; _invoker = invoker; _staging = staging; _time = time; _diag = diag; _bus = bus;
        var home = _profile().Hardware.HomeViewId;
        _stack.Add(home); _selections.Add(null);
        (_current, _currentArgs) = Resolve(home);
    }

    public SurfaceView CurrentView { get { lock (_gate) return _current; } }
    public IReadOnlyList<string> ViewStack { get { lock (_gate) return _stack.ToList(); } }
    public int? SelectedTile { get { lock (_gate) return _selected; } }
    public NavScope Scope { get { lock (_gate) return _scope; } }

    public void RegisterDynamicView(string viewId, Func<DynamicView> factory) { lock (_gate) _dynamic[viewId] = factory; }

    // ---------- lifecycle ----------

    public void Attach()
    {
        if (_attached) return;
        _attached = true;
        _hw.Gesture += OnGesture;
        _hw.RawInput += OnRaw;
        _hw.DeviceStatusChanged += OnDeviceStatus;
        _staging.Changed += OnStagingChanged;
    }

    public void Dispose()
    {
        if (!_attached) return;
        _hw.Gesture -= OnGesture; _hw.RawInput -= OnRaw; _hw.DeviceStatusChanged -= OnDeviceStatus; _staging.Changed -= OnStagingChanged;
        _attached = false;
    }

    /// <summary>Completes when every queued gesture or refresh has been processed (tests, shutdown).</summary>
    /// <summary>Re-resolve the current dynamic view and render (state behind a dynamic view changed).</summary>
    public Task RefreshAsync() { Enqueue(() => RefreshIfDynamicAsync()); return Task.CompletedTask; }

    public Task WhenIdleAsync() { lock (_gate) return _tail; }

    public void OnProfileReloaded()
    {
        Enqueue(async () =>
        {
            lock (_gate)
            {
                var home = _profile().Hardware.HomeViewId;
                if (!ViewExists(_stack[^1])) { _stack.Clear(); _selections.Clear(); _stack.Add(home); _selections.Add(null); _selected = null; }
                (_current, _currentArgs) = Resolve(_stack[^1]);
            }
            await RenderAsync(CancellationToken.None).ConfigureAwait(false);
        });
    }

    private void OnStagingChanged(object? s, string id) => Enqueue(() =>
    {
        lock (_gate)
        {
            if (_armed is { } a && a.TransactionId == id && !(_staging.HasCurrentGrant(id) && _staging.List().FirstOrDefault(t => t.TransactionId == id)?.Fingerprint == a.Fingerprint))
                DisarmLocked();
        }
        return RefreshIfDynamicAsync();
    });

    public bool IsArmed { get { lock (_gate) return _armed is { } a && a.Expires > _time.GetUtcNow(); } }

    private void DisarmLocked() { _armed = null; _armTimer?.Dispose(); _armTimer = null; }
    private void OnDeviceStatus(object? s, DeviceStatus st) { if (st.Identity.Kind == DeviceKind.Keypad && st.State == ConnectionState.Claimed) Enqueue(() => RenderAsync(CancellationToken.None)); }

    private void OnGesture(object? s, GestureEvent g) => Enqueue(() => HandleGestureAsync(g));

    private void OnRaw(object? s, RawInputEvent e)
    {
        if (e.Kind != InputKind.Down || e.Control.Kind != ControlKind.LcdKey) return;
        // Freeze what the control means at press time; a context change before release must not redirect the press.
        lock (_gate)
        {
            if (_current.Slots.FirstOrDefault(x => x.TileIndex == e.Control.Index) is { } slot)
                _frozen[(e.DeviceId, e.Control)] = (slot, _currentArgs.GetValueOrDefault(e.Control.Index));
        }
    }

    private void Enqueue(Func<Task> work)
    {
        lock (_gate)
        {
            _tail = _tail.ContinueWith(async _ =>
            {
                try { await work().ConfigureAwait(false); }
                catch (Exception ex) { _diag.Record(DiagnosticLevel.Warning, "projection", "projection.fault", ex.GetType().Name + ": " + ex.Message, "repaint-hardware"); }
            }, TaskScheduler.Default).Unwrap();
        }
    }

    private async Task RefreshIfDynamicAsync()
    {
        bool dyn;
        lock (_gate)
        {
            dyn = _dynamic.ContainsKey(_current.ViewId);
            if (dyn) (_current, _currentArgs) = Resolve(_current.ViewId);
        }
        if (dyn) await RenderAsync(CancellationToken.None).ConfigureAwait(false);
        else _bus.Publish("hardware.changed");
    }

    // ---------- IHardwareProjection ----------

    public Task ShowViewAsync(string viewId, bool push, CancellationToken cancellationToken)
    {
        SurfaceView view;
        lock (_gate)
        {
            if (!ViewExists(viewId)) { _diag.Record(DiagnosticLevel.Warning, "projection", "projection.unknown-view", $"View '{viewId}' does not exist."); return Task.CompletedTask; }
            _selections[^1] = _selected;
            if (push) { _stack.Add(viewId); _selections.Add(null); } else { _stack[^1] = viewId; _selections[^1] = null; }
            _selected = null;
            (_current, _currentArgs) = Resolve(viewId);
            view = _current;
        }
        RaiseView(view);
        return RenderAsync(cancellationToken);
    }

    public Task BackAsync(CancellationToken cancellationToken)
    {
        SurfaceView view;
        lock (_gate)
        {
            if (_stack.Count <= 1) return Task.CompletedTask;
            _stack.RemoveAt(_stack.Count - 1); _selections.RemoveAt(_selections.Count - 1);
            _selected = _selections[^1]; // back returns to the prior selection
            (_current, _currentArgs) = Resolve(_stack[^1]);
            view = _current;
        }
        RaiseView(view);
        return RenderAsync(cancellationToken);
    }

    public Task HomeAsync(CancellationToken cancellationToken)
    {
        SurfaceView view;
        lock (_gate)
        {
            var home = _profile().Hardware.HomeViewId;
            _stack.Clear(); _selections.Clear(); _stack.Add(home); _selections.Add(null); _selected = null;
            (_current, _currentArgs) = Resolve(home);
            view = _current;
        }
        RaiseView(view);
        return RenderAsync(cancellationToken);
    }

    public Task SetLiveStateAsync(string actionId, LiveState state, string? badge, CancellationToken cancellationToken)
    {
        lock (_gate) { if (state == LiveState.Idle && badge is null) _overlay.Remove(actionId); else _overlay[actionId] = (state, badge); }
        return RenderAsync(cancellationToken);
    }

    /// <summary>Edge glow + badge on the relevant slot. Never changes the view and never touches window focus.</summary>
    public Task AlertAsync(string actionId, LiveState state, CancellationToken cancellationToken) =>
        SetLiveStateAsync(actionId, state, state switch { LiveState.Completed => "OK", LiveState.Failed => "ERR", LiveState.NeedsInput => "?", LiveState.NeedsReview => "REV", _ => null }, cancellationToken);

    /// <summary>Context suggestions fill only slots whose role is Suggestion; Pinned slots are never altered.</summary>
    public Task SetSuggestionsAsync(IReadOnlyList<string> actionIds, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            var viewId = _current.ViewId;
            foreach (var k in _suggestions.Keys.Where(k => k.View == viewId).ToList()) _suggestions.Remove(k);
            var targets = _current.Slots.Where(s => s.Role == SlotRole.Suggestion).OrderBy(s => s.TileIndex).ToList();
            for (var i = 0; i < Math.Min(targets.Count, actionIds.Count); i++) _suggestions[(viewId, targets[i].TileIndex)] = actionIds[i];
        }
        return RenderAsync(cancellationToken);
    }

    // ---------- gestures ----------

    public async Task HandleGestureAsync(GestureEvent g)
    {
        var kind = DeviceKindOf(g);
        lock (_gate)
        {
            if (_armed is { } a)
            {
                var commit = g.Kind == GestureKind.Tap && g.Controls.Count > 0 &&
                    ((g.Controls[0].Kind == ControlKind.LcdKey && g.Controls[0].Index == a.Tile) ||
                     (g.Controls[0].Kind == ControlKind.Button && ChooseButton(g.Controls[0].Index)));
                var neutral = g.Kind is GestureKind.HoldEnd; // releasing a hold is not a new input
                if (!commit && !neutral) DisarmLocked();
            }
        }
        switch (g.Kind)
        {
            case GestureKind.Tap when g.Controls.Count > 0:
                await HandleTapAsync(g.DeviceId, g.Controls[0]).ConfigureAwait(false);
                break;
            case GestureKind.Chord when g.Controls.Any(c => c is { Kind: ControlKind.PageKey, Index: 0 }) && g.Controls.Any(c => c is { Kind: ControlKind.PageKey, Index: 1 }):
                await HomeAsync(CancellationToken.None).ConfigureAwait(false);
                break;
            case GestureKind.Repeat when g.Controls.Count > 0 && g.Controls[0].Kind == ControlKind.PageKey:
                await PageAsync(g.Controls[0].Index == 0 ? -1 : 1).ConfigureAwait(false);
                break;
            case GestureKind.HoldStart when g.Controls.Count > 0 && g.Controls[0].Kind == ControlKind.LcdKey:
                RaiseDetail(g.DeviceId, g.Controls[0]);
                break;
            case GestureKind.HoldEnd when g.Controls.Count > 0:
                lock (_gate) _frozen.Remove((g.DeviceId, g.Controls[0]));
                break;
            case GestureKind.Rotate when g.Controls.Count > 0:
                if (g.Controls[0].Kind == ControlKind.Dial) await MoveAsync(g.Magnitude).ConfigureAwait(false);
                else if (g.Controls[0].Kind == ControlKind.Roller) await ToggleScopeAsync().ConfigureAwait(false);
                break;
            case GestureKind.Swipe when g.Direction is SwipeDirection.Left or SwipeDirection.Right:
                await PageAsync(g.Direction == SwipeDirection.Left ? 1 : -1).ConfigureAwait(false);
                break;
        }
        _ = kind;
    }

    private bool ChooseButton(int index)
    {
        var map = _profile().Hardware.Dialpad.ButtonActions;
        return index < map.Count && map[index] == "nav.choose";
    }

    private async Task HandleTapAsync(string deviceId, ControlId c)
    {
        switch (c.Kind)
        {
            case ControlKind.PageKey: await PageAsync(c.Index == 0 ? -1 : 1).ConfigureAwait(false); break;
            case ControlKind.LcdKey: await TapTileAsync(deviceId, c).ConfigureAwait(false); break;
            case ControlKind.Button: await ButtonAsync(c.Index).ConfigureAwait(false); break;
        }
    }

    private async Task TapTileAsync(string deviceId, ControlId c)
    {
        SlotAssignment slot; IReadOnlyDictionary<string, string>? args; var commitArmed = false;
        lock (_gate)
        {
            if (_frozen.Remove((deviceId, c), out var f)) { slot = f.Slot; args = f.Args; }
            else { slot = _current.Slots.FirstOrDefault(x => x.TileIndex == c.Index) ?? new SlotAssignment(c.Index, SlotRole.Empty, null, null, null, LiveState.Idle, null); args = _currentArgs.GetValueOrDefault(c.Index); }
            slot = Effective(slot);
            if (slot.ActionId is null && slot.Label is null) return;
            _selected = c.Index; // tap selects
            if (_armed is { } ar && ar.Tile == c.Index && slot.ActionId == BuiltinIds.MasterShellRun) commitArmed = true;
        }
        if (commitArmed) { await ChooseAsync().ConfigureAwait(false); return; }
        if (slot.ActionId is null || IsSelectOnly(slot)) { await RenderAsync(CancellationToken.None).ConfigureAwait(false); return; }
        await InvokeSlotAsync(slot, args, InvocationSource.Keypad).ConfigureAwait(false);
    }

    private async Task ButtonAsync(int index)
    {
        var map = _profile().Hardware.Dialpad.ButtonActions;
        var action = index < map.Count ? map[index] : null;
        switch (action)
        {
            case null: return;
            case "nav.choose": await ChooseAsync().ConfigureAwait(false); break;
            case "nav.back": await BackAsync(CancellationToken.None).ConfigureAwait(false); break;
            case "nav.home": await HomeAsync(CancellationToken.None).ConfigureAwait(false); break;
            case "nav.dashboard": try { DashboardRequested?.Invoke(this, EventArgs.Empty); } catch { } break;
            case "nav.ack": await AcknowledgeAsync().ConfigureAwait(false); break;
            default: await InvokeSlotAsync(new SlotAssignment(-1, SlotRole.Pinned, action, null, null, LiveState.Idle, null), null, InvocationSource.Dialpad).ConfigureAwait(false); break;
        }
    }

    public async Task ChooseAsync()
    {
        SlotAssignment? slot; IReadOnlyDictionary<string, string>? args;
        lock (_gate)
        {
            if (_selected is not { } i) return;
            slot = _current.Slots.FirstOrDefault(s => s.TileIndex == i);
            args = _currentArgs.GetValueOrDefault(i);
            if (slot is null) return;
            slot = Effective(slot);
        }
        if (slot.ActionId is null) return;
        if (slot.ActionId == BuiltinIds.MasterShellRun)
        {
            var tx = args?.GetValueOrDefault("transactionId");
            if (tx is null) return;
            if (!_staging.HasCurrentGrant(tx))
            {
                // Choose never creates approval: open review on the Dashboard instead of running.
                _bus.Publish("review.requested", new { transactionId = tx });
                try { ReviewRequested?.Invoke(this, tx); } catch { }
                return; // the staged tile already shows NeedsReview from its transaction state
            }
            // Armed toggle: the first Choose only arms; a second press of the same tile inside the window commits.
            bool commit; int tile;
            lock (_gate)
            {
                tile = _selected!.Value;
                var fp = _staging.List().FirstOrDefault(t => t.TransactionId == tx)?.Fingerprint ?? "";
                commit = _armed is { } a && a.TransactionId == tx && a.Tile == tile && a.Fingerprint == fp && a.Expires > _time.GetUtcNow();
                if (commit) DisarmLocked();
                else
                {
                    DisarmLocked();
                    _armed = new Armed(tx, tile, fp, _time.GetUtcNow() + ArmWindow);
                    _armTimer = _time.CreateTimer(_ => Enqueue(async () => { lock (_gate) { if (_armed is { } x && x.Expires <= _time.GetUtcNow().AddMilliseconds(50)) DisarmLocked(); } await RenderAsync(CancellationToken.None); }), null, ArmWindow + TimeSpan.FromMilliseconds(100), Timeout.InfiniteTimeSpan);
                }
            }
            if (!commit) { await RenderAsync(CancellationToken.None).ConfigureAwait(false); return; }
        }
        // Choose is the deliberate step for select-only tiles and copies after a Forge transform.
        if (slot.ActionId == "catcher.item") { await InvokeSlotAsync(slot with { ActionId = "catcher.return" }, args, InvocationSource.Dialpad).ConfigureAwait(false); return; }
        if (slot.ActionId == "workspace.item") { await InvokeSlotAsync(slot with { ActionId = "workspace.open" }, args, InvocationSource.Dialpad).ConfigureAwait(false); return; }
        if (slot.ActionId == "forge.transform")
        {
            await InvokeSlotAsync(slot, args, InvocationSource.Dialpad).ConfigureAwait(false);
            await InvokeSlotAsync(slot with { ActionId = "forge.copy" }, args, InvocationSource.Dialpad).ConfigureAwait(false);
            return;
        }
        await InvokeSlotAsync(slot, args, InvocationSource.Dialpad).ConfigureAwait(false);
    }

    public Task AcknowledgeAsync()
    {
        lock (_gate) _overlay.Clear();
        return RenderAsync(CancellationToken.None);
    }

    private async Task InvokeSlotAsync(SlotAssignment slot, IReadOnlyDictionary<string, string>? args, InvocationSource source)
    {
        var id = slot.ActionId!;
        if (id.StartsWith("nav.", StringComparison.Ordinal))
        {
            switch (id)
            {
                case "nav.back": await BackAsync(CancellationToken.None).ConfigureAwait(false); break;
                case "nav.home": await HomeAsync(CancellationToken.None).ConfigureAwait(false); break;
                case "nav.choose": await ChooseAsync().ConfigureAwait(false); break;
                case "nav.ack": await AcknowledgeAsync().ConfigureAwait(false); break;
                case "nav.dashboard": try { DashboardRequested?.Invoke(this, EventArgs.Empty); } catch { } break;
            }
            return;
        }
        var a = args is null ? new Dictionary<string, string>() : new Dictionary<string, string>(args);
        // MasterShell actions act on the selected staged tile.
        if (id.StartsWith("mastershell.", StringComparison.Ordinal) && id != BuiltinIds.MasterShellCapture && !a.ContainsKey("transactionId"))
        {
            lock (_gate)
                if (_selected is { } sel && _currentArgs.TryGetValue(sel, out var sa) && sa.TryGetValue("transactionId", out var tid)) a["transactionId"] = tid;
        }
        if (id.StartsWith("catcher.", StringComparison.Ordinal) || id.StartsWith("workspace.", StringComparison.Ordinal) || id.StartsWith("forge.", StringComparison.Ordinal))
        {
            lock (_gate)
                if (_selected is { } sel2 && _currentArgs.TryGetValue(sel2, out var sa2)) foreach (var kv in sa2) a.TryAdd(kv.Key, kv.Value);
        }
        InvocationResult result;
        try { result = await _invoker.InvokeAsync(new InvocationRequest(id, source, a, null), CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) { _diag.Record(DiagnosticLevel.Warning, "projection", "projection.invoke-failed", $"{id}: {ex.GetType().Name}"); result = new InvocationResult(id, InvocationOutcome.Failed, ex.Message, null, null); }

        var (state, badge) = result.Outcome switch
        {
            InvocationOutcome.Done => (LiveState.Completed, "OK"),
            InvocationOutcome.Failed => (LiveState.Failed, "ERR"),
            InvocationOutcome.Blocked => (LiveState.Failed, "BLK"),
            InvocationOutcome.NeedsReview or InvocationOutcome.Staged => (LiveState.NeedsReview, "REV"),
            _ => (LiveState.Offline, (string?)null),
        };
        // Staged tiles take their state from the transaction itself, so run results never overlay every staged tile.
        if (id is not (BuiltinIds.MasterShellRun or "catcher.item" or "workspace.item" or "forge.transform")) lock (_gate) _overlay[id] = (state, badge);
        _bus.Publish("invocation", new { actionId = id, outcome = result.Outcome, result.Message, result.TransactionId });

        if (result.TransactionId is not null && result.Outcome is InvocationOutcome.Staged or InvocationOutcome.NeedsReview && id == BuiltinIds.MasterShellCapture)
        {
            bool has; lock (_gate) has = _dynamic.ContainsKey(MasterShellView.ViewId);
            if (has) { await ShowViewAsync(MasterShellView.ViewId, true, CancellationToken.None).ConfigureAwait(false); SelectTransaction(result.TransactionId); }
            _bus.Publish("review.requested", new { transactionId = result.TransactionId });
            try { ReviewRequested?.Invoke(this, result.TransactionId); } catch { }
        }
        await RenderAsync(CancellationToken.None).ConfigureAwait(false);
    }

    private void SelectTransaction(string txId)
    {
        lock (_gate)
            foreach (var kv in _currentArgs)
                if (kv.Value.GetValueOrDefault("transactionId") == txId) { _selected = kv.Key; break; }
    }

    private async Task PageAsync(int delta)
    {
        string? target;
        lock (_gate)
        {
            var views = _profile().Hardware.Views.Where(v => !v.Temporary).ToList();
            if (views.Count == 0) return;
            var idx = views.FindIndex(v => v.ViewId == _stack[^1]);
            target = views[((idx < 0 ? 0 : idx) + delta + views.Count) % views.Count].ViewId;
        }
        await ShowViewAsync(target, false, CancellationToken.None).ConfigureAwait(false);
    }

    private async Task MoveAsync(int magnitude)
    {
        if (magnitude == 0) return;
        if (Scope == NavScope.Views) { await PageAsync(Math.Sign(magnitude)).ConfigureAwait(false); return; }
        lock (_gate)
        {
            var live = _current.Slots.Where(s => s.ActionId is not null || s.Label is not null).Select(s => s.TileIndex).OrderBy(i => i).ToList();
            if (live.Count == 0) return;
            var step = Math.Clamp(magnitude, -8, 8);
            var pos = _selected is { } sel ? live.IndexOf(sel) : (step > 0 ? -1 : 0);
            if (pos < 0 && _selected is not null) pos = 0;
            pos = (((pos + step) % live.Count) + live.Count) % live.Count;
            _selected = live[pos]; // rotation only moves selection
        }
        await RenderAsync(CancellationToken.None).ConfigureAwait(false);
    }

    private Task ToggleScopeAsync()
    {
        lock (_gate) _scope = _scope == NavScope.Tiles ? NavScope.Views : NavScope.Tiles;
        return RenderAsync(CancellationToken.None);
    }

    private static DeviceKind? DeviceKindOf(GestureEvent g) => g.Controls.Count == 0 ? null : g.Controls[0].Kind is ControlKind.LcdKey or ControlKind.PageKey ? DeviceKind.Keypad : DeviceKind.Dialpad;

    private void RaiseDetail(string deviceId, ControlId c)
    {
        string? action = null, tx = null;
        lock (_gate)
        {
            action = _current.Slots.FirstOrDefault(s => s.TileIndex == c.Index)?.ActionId;
            tx = _currentArgs.GetValueOrDefault(c.Index)?.GetValueOrDefault("transactionId");
        }
        _bus.Publish("detail.requested", new { actionId = action, transactionId = tx });
        try { DetailRequested?.Invoke(this, (action, tx)); } catch { }
    }

    private void RaiseView(SurfaceView v) { try { ViewChanged?.Invoke(this, v); } catch { } }

    // ---------- views and rendering ----------

    private bool ViewExists(string id) => _dynamic.ContainsKey(id) || _profile().Hardware.Views.Any(v => v.ViewId == id);

    private (SurfaceView, IReadOnlyDictionary<int, IReadOnlyDictionary<string, string>>) Resolve(string viewId)
    {
        if (_dynamic.TryGetValue(viewId, out var f)) { var d = f(); return (d.View, d.Arguments); }
        var v = _profile().Hardware.Views.FirstOrDefault(x => x.ViewId == viewId) ?? _profile().Hardware.Views[0];
        return (v, new Dictionary<int, IReadOnlyDictionary<string, string>>());
    }

    /// <summary>Label/icon from the library when the slot does not set them, then context suggestion, then live-state overlay.</summary>
    private SlotAssignment Effective(SlotAssignment slot)
    {
        var profile = _profile();
        if (slot.Role == SlotRole.Suggestion && _suggestions.TryGetValue((_current.ViewId, slot.TileIndex), out var sid))
            slot = slot with { ActionId = sid, Label = null, Icon = null };
        if (slot.ActionId is { } id)
        {
            var action = profile.FindAction(id);
            var recipe = action is null ? profile.FindRecipe(id) : null;
            slot = slot with
            {
                Label = slot.Label ?? action?.Display?.Label ?? action?.Name ?? recipe?.Name,
                Icon = slot.Icon ?? action?.Display?.Icon,
            };
            if (_overlay.TryGetValue(id, out var o)) slot = slot with { State = o.State, Badge = o.Badge ?? slot.Badge };
        }
        return slot;
    }

    private bool IsSelectOnly(SlotAssignment slot)
    {
        if (slot.ActionId is BuiltinIds.MasterShellRun or "catcher.item" or "workspace.item") return true;
        var a = _profile().FindAction(slot.ActionId!);
        return a is not null && a.Confirmation is Confirmations.Approve or Confirmations.TypedConfirmation;
    }

    public ProjectionPreview RenderPreview()
    {
        lock (_gate) return PreviewLocked(out _);
    }

    public ProjectionState Preview()
    {
        lock (_gate) return new ProjectionState(_current, _armed is { } a && a.Expires > _time.GetUtcNow() ? a.Tile : null);
    }

    private ProjectionPreview PreviewLocked(out HardwareProfile hw)
    {
        hw = _profile().Hardware;
        var (w, h) = TileSize();
        var tiles = new List<PreviewTile>();
        for (var i = 0; i < 9; i++)
        {
            var raw = _current.Slots.FirstOrDefault(s => s.TileIndex == i) ?? new SlotAssignment(i, SlotRole.Empty, null, null, null, LiveState.Idle, null);
            var slot = Effective(raw);
            if (_armed is { } arm && arm.Tile == i && arm.Expires > _time.GetUtcNow()) slot = slot with { Label = "Run?", State = LiveState.Armed, Badge = "ARM" };
            tiles.Add(new PreviewTile(i, slot, TileRenderer.Render(slot, w, h, _selected == i)));
        }
        return new ProjectionPreview(_current.ViewId, _current.Title, _stack.ToList(), _selected, _scope, tiles, w, h);
    }

    private (int W, int H) TileSize()
    {
        var kp = _hw.Devices.FirstOrDefault(d => d.Identity.Kind == DeviceKind.Keypad);
        var caps = kp is null ? null : _hw.GetCapabilities(kp.Identity.DeviceId);
        return caps is { TilePixelWidth: > 0, TilePixelHeight: > 0 } ? (caps.TilePixelWidth, caps.TilePixelHeight) : (90, 90);
    }

    public async Task RenderAsync(CancellationToken ct)
    {
        string? deviceId = _hw.Devices.FirstOrDefault(d => d.Identity.Kind == DeviceKind.Keypad && d.State == ConnectionState.Claimed)?.Identity.DeviceId;
        RenderBatch? batch = null;
        lock (_gate)
        {
            var preview = PreviewLocked(out var hw);
            if (deviceId is not null)
            {
                var cmds = new List<RenderCommand> { new BrightnessSet(hw.Brightness) };
                foreach (var t in preview.Tiles)
                {
                    cmds.Add(new TileRender(t.Index, t.Image));
                    var glow = hw.EdgeGlowEnabled && t.Slot.State != LiveState.Idle && (t.Slot.ActionId is not null || t.Slot.Label is not null);
                    cmds.Add(new EdgeGlow(t.Index, glow ? TileRenderer.AccentColor(t.Slot.State) : new Rgb(0, 0, 0), glow ? 3 : 0));
                }
                batch = new RenderBatch(deviceId, ++_generation, cmds, true);
            }
        }
        _bus.Publish("hardware.changed");
        if (batch is null) return;
        try { await _hw.RenderAsync(batch, ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _diag.Record(DiagnosticLevel.Warning, "projection", "projection.render-failed", ex.GetType().Name, "repaint-hardware");
        }
    }
}
