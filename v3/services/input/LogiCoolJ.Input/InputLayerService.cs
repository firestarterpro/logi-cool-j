using System.Threading.Channels;
using LogiCoolJ.Contracts.Input;
using Microsoft.Win32;

namespace LogiCoolJ.Input;

/// <summary>
/// Glue between the hooks, the pure <see cref="RemapEngine"/>, the injector and action dispatch. The hook callback only runs the
/// engine under a gate; injection and action dispatch happen on other threads.
/// </summary>
public sealed class InputLayerService : IAsyncDisposable
{
    public const string EnvVar = "LOGICOOLJ_INPUT_LAYER";

    private readonly Func<InputProfile?> _profile;
    private readonly IInputHookFactory _hooks;
    private readonly IInputInjector _injector;
    private readonly Func<TriggeredAction, Task> _dispatch;
    private readonly Action<string, string> _diag;
    private readonly string? _disableFlagPath;
    private readonly Func<string, string?> _env;

    private readonly object _gate = new();
    private RemapEngine? _engine;
    private IDisposable? _hookHandle;
    private System.Threading.Timer? _timer;
    private string? _reason = "Not started.";
    private bool _configured;
    private bool _subscribed;
    private DateTimeOffset? _lastAt;
    private string? _lastTrigger;
    private int _disposed;

    private readonly Channel<IReadOnlyList<SyntheticInput>> _queue = Channel.CreateUnbounded<IReadOnlyList<SyntheticInput>>(
        new UnboundedChannelOptions { SingleReader = true });
    private Task? _consumer;

    public event Action? StatusChanged;

    public InputLayerService(Func<InputProfile?> profile, IInputHookFactory hooks, IInputInjector injector, Func<TriggeredAction, Task> dispatch,
        Action<string, string> diag, string? disableFlagPath = null, Func<string, string?>? env = null)
    {
        _profile = profile; _hooks = hooks; _injector = injector; _dispatch = dispatch; _diag = diag;
        _disableFlagPath = disableFlagPath;
        _env = env ?? Environment.GetEnvironmentVariable;
    }

    public InputLayerStatus Status
    {
        get
        {
            lock (_gate)
            {
                var e = _engine;
                return new InputLayerStatus(_configured, _hookHandle != null, e?.Enabled ?? false, _hookHandle != null && e?.Enabled == true ? null : _reason,
                    e?.BindingCount ?? 0, e?.GestureCount ?? 0, e?.Issues.ToList() ?? new List<string>(), _lastAt, _lastTrigger);
            }
        }
    }

    public void Start()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        Restart(preserveToggle: false);
    }

    /// <summary>Rebuilds the engine from the current profile. A layer the user toggled off stays off if the profile still enables it.</summary>
    public void Reload()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        Restart(preserveToggle: true);
    }

    public void SetEnabled(bool enabled)
    {
        EngineDecision? d;
        lock (_gate)
        {
            if (_engine == null) return;
            d = _engine.SetEnabled(enabled);
        }
        if (d.EnabledChanged is { } b) _diag("info", $"Keyboard/mouse layer {(b ? "enabled" : "disabled")}.");
        Raise();
    }

    private void Restart(bool preserveToggle)
    {
        bool? wasEnabled; IDisposable? old;
        lock (_gate) { wasEnabled = _engine?.Enabled; old = DetachLocked(); }
        DisposeHooks(old); // outside the gate: the hook thread may be waiting on it
        lock (_gate) StartLocked(preserveToggle, wasEnabled);
        Raise();
    }

    private void StartLocked(bool preserveToggle, bool? wasEnabled)
    {
        var p = _profile();
        _configured = p != null;
        if (p == null) { _reason = "No input.json in the profile."; return; }
        if (!p.Enabled) { _reason = "Disabled in input.json (enabled: false)."; return; }
        if (string.Equals(_env(EnvVar), "off", StringComparison.OrdinalIgnoreCase)) { _reason = $"Disabled by {EnvVar}=off."; return; }
        if (_disableFlagPath != null && File.Exists(_disableFlagPath)) { _reason = $"Disabled by flag file {_disableFlagPath}."; return; }

        var engine = new RemapEngine(p);
        foreach (var issue in engine.Issues) _diag("warning", "input.json: " + issue);
        if (preserveToggle && wasEnabled == false) engine.SetEnabled(false);
        _engine = engine;
        try
        {
            _hookHandle = _hooks.Install(OnEvent, ex => _diag("error", "Input handler failed; the event passed through: " + ex.Message));
        }
        catch (Exception ex)
        {
            _engine = null;
            _reason = "Hooks could not be installed: " + ex.Message;
            _diag("error", _reason);
            return;
        }
        _reason = null;
        _consumer ??= Task.Run(ConsumeAsync);
        _timer = new System.Threading.Timer(_ => OnTick(), null, 250, 250);
        if (!_subscribed)
        {
            SystemEvents.PowerModeChanged += OnPower;
            SystemEvents.SessionSwitch += OnSession;
            _subscribed = true;
        }
        _diag("info", $"Keyboard/mouse layer started: {engine.BindingCount} bindings, {engine.GestureCount} gestures{(engine.Enabled ? "" : " (paused)")}.");
    }

    private IDisposable? DetachLocked()
    {
        _timer?.Dispose(); _timer = null;
        var h = _hookHandle; _hookHandle = null;
        _engine = null;
        return h;
    }

    private void DisposeHooks(IDisposable? h)
    {
        if (h == null) return;
        try { h.Dispose(); } catch (Exception ex) { _diag("warning", "Unhooking failed: " + ex.Message); }
    }

    // Runs on the hook thread.
    private bool OnEvent(InputEvent e)
    {
        EngineDecision d;
        lock (_gate)
        {
            if (_engine is not { } eng) return false;
            d = eng.Process(e);
        }
        if (d.IsPlainPass) return false;
        if (d.Inject.Count > 0) _queue.Writer.TryWrite(d.Inject);
        foreach (var a in d.Actions)
        {
            lock (_gate) { _lastAt = DateTimeOffset.UtcNow; _lastTrigger = a.Trigger; }
            var action = a;
            _ = Task.Run(async () =>
            {
                try { await _dispatch(action).ConfigureAwait(false); }
                catch (Exception ex) { _diag("warning", $"Action '{action.ActionId}' from {action.Trigger} failed: {ex.Message}"); }
            });
        }
        if (d.EnabledChanged is { } b)
        {
            _diag("info", $"Keyboard/mouse layer {(b ? "enabled" : "disabled")} by the kill chord.");
            _ = Task.Run(Raise);
        }
        return d.Suppress;
    }

    private async Task ConsumeAsync()
    {
        var r = _queue.Reader;
        while (await r.WaitToReadAsync().ConfigureAwait(false))
            while (r.TryRead(out var batch))
            {
                try { _injector.Send(batch); }
                catch (Exception ex) { _diag("error", "Injection failed: " + ex.Message); }
            }
    }

    private void OnTick()
    {
        try
        {
            bool cancelled;
            lock (_gate) cancelled = _engine?.Tick(Environment.TickCount64) ?? false;
            if (cancelled) _diag("warning", "A gesture button was held for too long; the gesture was cancelled.");
        }
        catch (Exception ex) { _diag("warning", "Tick failed: " + ex.Message); }
    }

    private void OnPower(object? s, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend) ReleaseAll(resync: false);
        else if (e.Mode == PowerModes.Resume) ReleaseAll(resync: true);
    }

    private void OnSession(object? s, SessionSwitchEventArgs e)
    {
        switch (e.Reason)
        {
            case SessionSwitchReason.SessionLock: case SessionSwitchReason.ConsoleDisconnect: case SessionSwitchReason.RemoteDisconnect:
                ReleaseAll(resync: false); break;
            case SessionSwitchReason.SessionUnlock: case SessionSwitchReason.ConsoleConnect: case SessionSwitchReason.RemoteConnect:
                ReleaseAll(resync: true); break;
        }
    }

    internal void ReleaseAll(bool resync)
    {
        try
        {
            var down = resync ? _hooks.ReadDownModifiers() : Array.Empty<ushort>();
            lock (_gate)
            {
                if (_engine is not { } eng) return;
                eng.ReleaseAll();
                if (resync) eng.SyncModifiers(down);
            }
        }
        catch (Exception ex) { _diag("warning", "Releasing input state failed: " + ex.Message); }
    }

    private void Raise()
    {
        try { StatusChanged?.Invoke(); } catch { }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        IDisposable? old;
        lock (_gate)
        {
            if (_subscribed) { SystemEvents.PowerModeChanged -= OnPower; SystemEvents.SessionSwitch -= OnSession; _subscribed = false; }
            old = DetachLocked();
            _reason = "Stopped.";
        }
        DisposeHooks(old); // hooks first, then the injector queue
        _queue.Writer.TryComplete();
        if (_consumer != null) await Task.WhenAny(_consumer, Task.Delay(2000)).ConfigureAwait(false);
    }
}
