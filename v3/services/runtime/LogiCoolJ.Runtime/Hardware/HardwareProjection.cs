using LogiCoolJ.Contracts.Hardware;
using LogiCoolJ.Contracts.Library;
using LogiCoolJ.Contracts.Runtime;
using LogiCoolJ.Runtime.Actions;
using LogiCoolJ.Runtime.Diagnostics;
using LogiCoolJ.Runtime.Profile;
using LogiCoolJ.Runtime.Staging;
using LogiCoolJ.Runtime.Storage;
using System.Diagnostics;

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
    public static readonly TimeSpan ArmWindow = StagingService.RunArmWindow;

    // The transaction the owner last selected on a tile. Pinned tiles (Copy, Return, ...) act on it, never on "whatever is newest".
    private string? _selectedTx;

    // Render owner: one task renders (latest wins). Gesture handling only requests a render and never awaits the device.
    private sealed class LastSent
    {
        public string ViewId = "";
        public int Brightness = -1;
        public readonly Dictionary<int, byte[]> Tiles = new();
        public readonly Dictionary<int, (Rgb Color, int Width)> Glows = new();
    }
    private readonly Dictionary<string, LastSent> _lastSent = new();
    private bool _renderPending, _renderRunning;
    private Task _renderTask = Task.CompletedTask;
    private readonly HashSet<Task> _inflight = new();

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

    private readonly Dictionary<string, Func<ControlKind, int, Task>> _rotation = new();
    /// <summary>
    /// A view may take over dial and roller rotation (for example mode and transcript-slot selection). The handler must only
    /// perform reversible selection changes: rotation never commits a consequential action.
    /// </summary>
    public void RegisterRotationHandler(string viewId, Func<ControlKind, int, Task> handler) { lock (_gate) _rotation[viewId] = handler; }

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

    public async Task WhenIdleAsync()
    {
        while (true)
        {
            Task tail, render; Task[] inflight;
            lock (_gate) { tail = _tail; inflight = _inflight.ToArray(); render = _renderRunning ? _renderTask : Task.CompletedTask; }
            await tail.ConfigureAwait(false);
            foreach (var t in inflight) { try { await t.ConfigureAwait(false); } catch { } }
            try { await render.ConfigureAwait(false); } catch { }
            lock (_gate) { if (ReferenceEquals(tail, _tail) && _inflight.Count == 0 && !_renderRunning && !_renderPending) return; }
        }
    }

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
            RequestRender();
            await Task.CompletedTask;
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

    private void DisarmLocked(bool central = true) { _armed = null; _armTimer?.Dispose(); _armTimer = null; if (central) _staging.DisarmRun(); }
    private void OnDeviceStatus(object? s, DeviceStatus st)
    {
        if (st.Identity.Kind != DeviceKind.Keypad || st.State != ConnectionState.Claimed) return;
        lock (_gate) _lastSent.Remove(st.Identity.DeviceId); // a (re)claimed device has unknown contents: send the full grid again
        Enqueue(() => { RequestRender(); return Task.CompletedTask; });
    }

    private void OnGesture(object? s, GestureEvent g) => Enqueue(() => HandleGestureAsync(g));

    private void OnRaw(object? s, RawInputEvent e)
    {
        if (e.Kind != InputKind.Down || e.Control.Kind != ControlKind.LcdKey) return;
        // Freeze what the control means at press time; a context change before release must not redirect the press.
        lock (_gate)
        {
            if (_current.Slots.FirstOrDefault(x => x.TileIndex == e.Control.Index) is { } slot)
                _frozen[(e.DeviceId, e.Control)] = (Effective(slot), _currentArgs.GetValueOrDefault(e.Control.Index)); // resolved action, not the raw slot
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
            if (dyn)
            {
                // Selection follows the transaction, not the tile index: tiles may reorder when items change.
                string? keep = _selected is { } sel ? _currentArgs.GetValueOrDefault(sel)?.GetValueOrDefault("transactionId") : null;
                (_current, _currentArgs) = Resolve(_current.ViewId);
                if (keep is not null) { var m = _currentArgs.FirstOrDefault(kv => kv.Value.GetValueOrDefault("transactionId") == keep); if (m.Value is not null) _selected = m.Key; }
            }
        }
        if (dyn) RequestRender();
        else _bus.Publish("hardware.changed");
        await Task.CompletedTask;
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
            _selected = null; _selectedTx = null;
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
            _selectedTx = _selected is { } bs ? _currentArgs.GetValueOrDefault(bs)?.GetValueOrDefault("transactionId") : null;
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
            _stack.Clear(); _selections.Clear(); _stack.Add(home); _selections.Add(null); _selected = null; _selectedTx = null;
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
                _ = HomeAsync(CancellationToken.None);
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
                Func<ControlKind, int, Task>? rot; lock (_gate) rot = _rotation.GetValueOrDefault(_current.ViewId);
                if (rot is not null && g.Controls[0].Kind is ControlKind.Dial or ControlKind.Roller)
                {
                    try { await rot(g.Controls[0].Kind, g.Magnitude).ConfigureAwait(false); }
                    catch (Exception ex) { _diag.Record(DiagnosticLevel.Warning, "projection", "projection.fault", ex.GetType().Name); }
                    RequestRender();
                }
                else if (g.Controls[0].Kind == ControlKind.Dial) await MoveAsync(g.Magnitude).ConfigureAwait(false);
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
            if (_frozen.Remove((deviceId, c), out var f)) { slot = f.Slot; args = f.Args; } // already resolved at press time
            else
            {
                slot = _current.Slots.FirstOrDefault(x => x.TileIndex == c.Index) ?? new SlotAssignment(c.Index, SlotRole.Empty, null, null, null, LiveState.Idle, null);
                args = _currentArgs.GetValueOrDefault(c.Index);
                slot = Effective(slot);
            }
            if (slot.ActionId is null && slot.Label is null) return;
            _selected = c.Index; // tap selects
            // Remember the item the owner picked; tapping a pinned tile must not lose it (Copy, Return and Ack act on it).
            if (args?.GetValueOrDefault("transactionId") is { } tapTx) _selectedTx = tapTx;
            if (_armed is { } ar && ar.Tile == c.Index && Canon(slot.ActionId) == BuiltinIds.MasterShellRun) commitArmed = true;
        }
        if (commitArmed) { await ChooseAsync().ConfigureAwait(false); return; }
        if (slot.ActionId is null || IsSelectOnly(slot)) { RequestRender(); return; }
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
            case "nav.back": _ = BackAsync(CancellationToken.None); break;
            case "nav.home": _ = HomeAsync(CancellationToken.None); break;
            case "nav.dashboard": try { DashboardRequested?.Invoke(this, EventArgs.Empty); } catch { } break;
            case "nav.ack": _ = AcknowledgeAsync(); break;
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
        var canon = Canon(slot.ActionId);
        if (canon == BuiltinIds.MasterShellRun)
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
            // The authoritative arm lives in StagingService and is consumed by the run path itself.
            bool commit; int tile;
            lock (_gate)
            {
                tile = _selected!.Value;
                var fp = _staging.List().FirstOrDefault(t => t.TransactionId == tx)?.Fingerprint ?? "";
                commit = _armed is { } a && a.TransactionId == tx && a.Tile == tile && a.Fingerprint == fp && a.Expires > _time.GetUtcNow();
                if (commit) DisarmLocked(central: false);
                else
                {
                    DisarmLocked();
                    _armed = new Armed(tx, tile, fp, _time.GetUtcNow() + ArmWindow);
                    _staging.ArmRun(tx);
                    _armTimer = _time.CreateTimer(_ => Enqueue(() => { lock (_gate) { if (_armed is { } x && x.Expires <= _time.GetUtcNow().AddMilliseconds(50)) DisarmLocked(); } RequestRender(); return Task.CompletedTask; }), null, ArmWindow + TimeSpan.FromMilliseconds(100), Timeout.InfiniteTimeSpan);
                }
            }
            if (!commit) { RequestRender(); return; }
        }
        // Choose is the deliberate step for select-only tiles and copies after a Forge transform.
        if (canon == "catcher.item") { await InvokeSlotAsync(slot with { ActionId = "catcher.return" }, args, InvocationSource.Dialpad).ConfigureAwait(false); return; }
        if (canon == "workspace.item") { await InvokeSlotAsync(slot with { ActionId = "workspace.open" }, args, InvocationSource.Dialpad).ConfigureAwait(false); return; }
        if (canon == "forge.transform")
        {
            // Copy only what this Choose just produced: a failed or blocked transform copies nothing.
            await InvokeSlotAsync(slot, args, InvocationSource.Dialpad, then: res => res.Outcome == InvocationOutcome.Done ? (slot with { ActionId = "forge.copy" }, args) : null).ConfigureAwait(false);
            return;
        }
        await InvokeSlotAsync(slot, args, InvocationSource.Dialpad).ConfigureAwait(false);
    }

    public Task AcknowledgeAsync()
    {
        lock (_gate) _overlay.Clear();
        return RenderAsync(CancellationToken.None);
    }

    /// <summary>
    /// Prepares the invocation on the gesture queue (arguments are frozen now), then runs it on its own tracked task, so a long
    /// command never blocks the next gesture. <paramref name="then"/> may name a follow-up invocation for a successful result.
    /// </summary>
    private Task InvokeSlotAsync(SlotAssignment slot, IReadOnlyDictionary<string, string>? args, InvocationSource source,
        Func<InvocationResult, (SlotAssignment Slot, IReadOnlyDictionary<string, string>? Args)?>? then = null)
    {
        var id = slot.ActionId!;
        if (id.StartsWith("nav.", StringComparison.Ordinal))
        {
            switch (id)
            {
                case "nav.back": _ = BackAsync(CancellationToken.None); break;
                case "nav.home": _ = HomeAsync(CancellationToken.None); break;
                case "nav.choose": return ChooseAsync();
                case "nav.ack": _ = AcknowledgeAsync(); break;
                case "nav.dashboard": try { DashboardRequested?.Invoke(this, EventArgs.Empty); } catch { } break;
            }
            return Task.CompletedTask;
        }
        var first = (id, PrepareArgs(id, args));
        var work = Task.Run(async () =>
        {
            try
            {
                var res = await InvokeNowAsync(first.id, first.Item2, source).ConfigureAwait(false);
                if (then?.Invoke(res) is { } next && next.Slot.ActionId is { } nid)
                    await InvokeNowAsync(nid, PrepareArgs(nid, next.Args), source).ConfigureAwait(false);
            }
            catch (Exception ex) { _diag.Record(DiagnosticLevel.Warning, "projection", "projection.fault", ex.GetType().Name + ": " + ex.Message); }
        });
        lock (_gate) _inflight.Add(work);
        _ = work.ContinueWith(t => { lock (_gate) _inflight.Remove(t); }, TaskScheduler.Default);
        return Task.CompletedTask;
    }

    /// <summary>Alias bindings resolve to their built-in id so the arming and select-only rules cannot be sidestepped by an alias.</summary>
    private string Canon(string? actionId)
    {
        if (actionId is null) return "";
        var b = _profile().FindBinding(actionId);
        return b is { Kind: BindingKinds.Builtin } && b.Parameters.TryGetValue("builtin", out var bid) ? bid : actionId;
    }

    private Dictionary<string, string> PrepareArgs(string id, IReadOnlyDictionary<string, string>? args)
    {
        var a = args is null ? new Dictionary<string, string>() : new Dictionary<string, string>(args);
        var canon = Canon(id);
        // MasterShell actions act on the transaction the owner selected, never on whatever is newest.
        if (canon.StartsWith("mastershell.", StringComparison.Ordinal) && canon != BuiltinIds.MasterShellCapture && !a.ContainsKey("transactionId"))
        {
            lock (_gate) if (_selectedTx is { } tid) a["transactionId"] = tid;
        }
        if (canon.StartsWith("catcher.", StringComparison.Ordinal) || canon.StartsWith("workspace.", StringComparison.Ordinal) || canon.StartsWith("forge.", StringComparison.Ordinal))
        {
            lock (_gate)
                if (_selected is { } sel2 && _currentArgs.TryGetValue(sel2, out var sa2)) foreach (var kv in sa2) a.TryAdd(kv.Key, kv.Value);
        }
        return a;
    }

    private async Task<InvocationResult> InvokeNowAsync(string id, Dictionary<string, string> a, InvocationSource source)
    {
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
        var canon = Canon(id);
        // Staged tiles take their state from the transaction itself, so run results never overlay every staged tile.
        if (canon is not (BuiltinIds.MasterShellRun or "catcher.item" or "workspace.item" or "forge.transform")) lock (_gate) _overlay[id] = (state, badge);
        _bus.Publish("invocation", new { actionId = id, outcome = result.Outcome, result.Message, result.TransactionId });

        if (result.TransactionId is not null && result.Outcome is InvocationOutcome.Staged or InvocationOutcome.NeedsReview && canon == BuiltinIds.MasterShellCapture)
        {
            bool has; lock (_gate) has = _dynamic.ContainsKey(MasterShellView.ViewId);
            if (has) { await ShowViewAsync(MasterShellView.ViewId, true, CancellationToken.None).ConfigureAwait(false); SelectTransaction(result.TransactionId); }
            _bus.Publish("review.requested", new { transactionId = result.TransactionId });
            try { ReviewRequested?.Invoke(this, result.TransactionId); } catch { }
        }
        RequestRender();
        return result;
    }

    private void SelectTransaction(string txId)
    {
        lock (_gate)
            foreach (var kv in _currentArgs)
                if (kv.Value.GetValueOrDefault("transactionId") == txId) { _selected = kv.Key; _selectedTx = txId; break; }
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
        _ = ShowViewAsync(target, false, CancellationToken.None);
        await Task.CompletedTask;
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
            if (_currentArgs.GetValueOrDefault(live[pos])?.GetValueOrDefault("transactionId") is { } mtx) _selectedTx = mtx;
        }
        RequestRender();
        await Task.CompletedTask;
    }

    private Task ToggleScopeAsync()
    {
        lock (_gate) _scope = _scope == NavScope.Tiles ? NavScope.Views : NavScope.Tiles;
        RequestRender();
        return Task.CompletedTask;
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
        var canon = Canon(slot.ActionId);
        if (canon is BuiltinIds.MasterShellRun or "catcher.item" or "workspace.item") return true;
        var profile = _profile();
        var a = profile.FindAction(slot.ActionId!);
        if (a is not null) return a.Confirmation is Confirmations.Approve or Confirmations.TypedConfirmation;
        var rc = profile.FindRecipe(slot.ActionId!);
        return rc is not null && (rc.Confirmation is Confirmations.Approve or Confirmations.TypedConfirmation || rc.Risk != Risks.Read);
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

    /// <summary>Requests a render and returns the task of the render owner. Callers on the gesture path ignore it (they never wait for a device).</summary>
    public Task RenderAsync(CancellationToken ct)
    {
        var t = RequestRender();
        return ct.CanBeCanceled ? t.WaitAsync(ct) : t;
    }

    private Task RequestRender()
    {
        lock (_gate)
        {
            _renderPending = true;
            if (!_renderRunning) { _renderRunning = true; _renderTask = Task.Run(RenderLoopAsync); }
            return _renderTask;
        }
    }

    private async Task RenderLoopAsync()
    {
        while (true)
        {
            string? deviceId = null;
            try
            {
                RenderBatch? batch = null; Action? commit = null;
                lock (_gate)
                {
                    if (!_renderPending) { _renderRunning = false; return; }
                    _renderPending = false;
                    deviceId = _hw.Devices.FirstOrDefault(d => d.Identity.Kind == DeviceKind.Keypad && d.State == ConnectionState.Claimed)?.Identity.DeviceId;
                    var preview = PreviewLocked(out var hw);
                    if (deviceId is not null) batch = BuildBatchLocked(deviceId, preview, hw, out commit);
                }
                _bus.Publish("hardware.changed");
                if (batch is null) continue;
                var res = await _hw.RenderAsync(batch, CancellationToken.None).ConfigureAwait(false);
                lock (_gate)
                {
                    if (res.Outcome is RenderOutcome.Acknowledged or RenderOutcome.SubmittedUnacknowledged) commit?.Invoke();
                    else _lastSent.Remove(deviceId!); // superseded or failed: the device contents are unknown, so the next render is full
                }
            }
            catch (Exception ex)
            {
                if (deviceId is not null) lock (_gate) _lastSent.Remove(deviceId);
                _diag.Record(DiagnosticLevel.Warning, "projection", "projection.render-failed", ex.GetType().Name, "repaint-hardware");
            }
        }
    }

    /// <summary>
    /// Full batch for a first paint, a (re)claimed device or a view change (one atomic grid update); otherwise only what changed
    /// since the last acknowledged send: brightness only when it changes, tiles and glows only when their pixels or colours differ.
    /// Returns null when nothing changed.
    /// </summary>
    private RenderBatch? BuildBatchLocked(string deviceId, ProjectionPreview preview, HardwareProfile hw, out Action? commit)
    {
        _lastSent.TryGetValue(deviceId, out var last);
        var full = last is null || last.ViewId != preview.ViewId;
        var cmds = new List<RenderCommand>();
        var newTiles = new Dictionary<int, byte[]>();
        var newGlows = new Dictionary<int, (Rgb Color, int Width)>();
        if (full || last!.Brightness != hw.Brightness) cmds.Add(new BrightnessSet(hw.Brightness));
        foreach (var t in preview.Tiles)
        {
            var glowOn = hw.EdgeGlowEnabled && t.Slot.State != LiveState.Idle && (t.Slot.ActionId is not null || t.Slot.Label is not null);
            var glow = (glowOn ? TileRenderer.AccentColor(t.Slot.State) : new Rgb(0, 0, 0), glowOn ? 3 : 0);
            if (full || !last!.Tiles.TryGetValue(t.Index, out var prev) || !prev.AsSpan().SequenceEqual(t.Image.Bgra))
                cmds.Add(new TileRender(t.Index, t.Image));
            newTiles[t.Index] = t.Image.Bgra;
            if (full || !last!.Glows.TryGetValue(t.Index, out var pg) || pg != glow)
                cmds.Add(new EdgeGlow(t.Index, glow.Item1, glow.Item2));
            newGlows[t.Index] = glow;
        }
        var viewId = preview.ViewId; var brightness = hw.Brightness;
        commit = () =>
        {
            var ls = new LastSent { ViewId = viewId, Brightness = brightness };
            foreach (var kv in newTiles) ls.Tiles[kv.Key] = kv.Value;
            foreach (var kv in newGlows) ls.Glows[kv.Key] = kv.Value;
            _lastSent[deviceId] = ls;
        };
        if (cmds.Count == 0) { commit(); commit = null; return null; }
        return new RenderBatch(deviceId, ++_generation, cmds, true);
    }
}
