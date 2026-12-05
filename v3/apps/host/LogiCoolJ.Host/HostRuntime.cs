using System.Security.Cryptography;
using LogiCoolJ.Contracts.Runtime;
using LogiCoolJ.Host.Api;
using LogiCoolJ.Input;
using LogiCoolJ.Input.Windows;
using LogiCoolJ.Runtime;
using LogiCoolJ.Runtime.Hardware;
using LogiCoolJ.Runtime.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LogiCoolJ.Host;

/// <summary>Runtime + loopback API, independent of any window so it also runs headless for tests.</summary>
public sealed class HostRuntime : IAsyncDisposable
{
    public LogiRuntime Runtime { get; }
    public WebApplication App { get; }
    public string Token { get; }
    public int Port { get; }
    public SwitchableHardware Hardware { get; }
    public HardwareFactory Factory { get; }
    public string HardwareMode => Hardware.Mode;
    public string BaseUrl => $"http://127.0.0.1:{Port}";
    public bool DashboardServedByKestrel { get; }
    public InputLayerService? InputLayer { get; private set; }
    public AppSettingsStore AppSettings { get; private set; } = null!;
    public IInputInjector Injector { get; }
    public TaskCompletionSource ShutdownRequested { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private HostRuntime(LogiRuntime rt, WebApplication app, string token, int port, SwitchableHardware hw, HardwareFactory factory, bool served, IInputInjector injector)
    { Injector = injector; Runtime = rt; App = app; Token = token; Port = port; Hardware = hw; Factory = factory; DashboardServedByKestrel = served; }

    public static async Task<HostRuntime> StartAsync(HostOptions opts, DataRoot root)
    {
        var startupLog = new List<string>();
        var factory = new HardwareFactory(m => { lock (startupLog) startupLog.Add(m); });
        var hw = await factory.CreateAsync(opts.Hardware);
        var injector = new SendInputInjector();
        var rt = new LogiRuntime(new RuntimeOptions { DataRoot = root, Hardware = hw, StartHardware = !factory.StartedAlready });
        await rt.StartAsync();
        factory.Recorder = (level, comp, code, msg) => rt.Diagnostics.Record(level, comp, code, msg);
        lock (startupLog)
            foreach (var m in startupLog)
                rt.Diagnostics.Record(LogiCoolJ.Contracts.Runtime.DiagnosticLevel.Info, "hardware", m.Contains("explicit --direct") ? "hardware.explicit-direct" : "hardware.note", m);
        var rootInfo = LogiCoolJ.Runtime.Diagnostics.DataRootDiagnostics.Describe(root);
        rt.Diagnostics.Record(rootInfo.Warning is null ? LogiCoolJ.Contracts.Runtime.DiagnosticLevel.Info : LogiCoolJ.Contracts.Runtime.DiagnosticLevel.Warning,
            "storage", rootInfo.Virtualized ? "storage.virtualized" : "storage.data-root", rootInfo.Warning ?? $"Data root: {rootInfo.Root}");

        RegisterInputKeys(rt, injector);
        RegisterInputText(rt, injector);

        var token = opts.Token ?? Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls($"http://127.0.0.1:{opts.Port}");
        builder.Services.ConfigureHttpJsonOptions(o =>
        {
            var src = LogiJson.Options;
            o.SerializerOptions.PropertyNamingPolicy = src.PropertyNamingPolicy;
            o.SerializerOptions.PropertyNameCaseInsensitive = true;
            foreach (var c in src.Converters) o.SerializerOptions.Converters.Add(c);
        });
        var app = builder.Build();

        HostRuntime? self = null;
        var appSettings = new AppSettingsStore(rt.Root.State);
        var api = new DashboardApi(rt, token, hw, factory, () => self?.ShutdownRequested.TrySetResult(), () => self?.InputLayer, appSettings);

        var dashDir = opts.ResolveDashboardDir();
        var serve = opts.ServeDashboard && Directory.Exists(dashDir);
        if (serve)
        {
            var files = new PhysicalFileProvider(dashDir);
            app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = files });
            app.UseStaticFiles(new StaticFileOptions { FileProvider = files });
        }
        api.Map(app);
        await app.StartAsync();
        var addr = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        var port = new Uri(addr).Port;
        api.AllowOrigin($"http://127.0.0.1:{port}");
        api.AllowOrigin($"http://localhost:{port}");
        self = new HostRuntime(rt, app, token, port, hw, factory, serve, injector) { AppSettings = appSettings };
        var me = self;
        api.LogitechStatus = () => new { available = me.LogitechClosed != null, closed = me.LogitechClosed?.Active == true, problem = me.LogitechClosed?.LastProblem };
        api.CloseLogitech = () => me.CloseLogitechAsync();
        api.HandBackLogitech = () => me.HandBackLogitechAsync();
        return self;
    }

    /// <summary>Built-in input.keys lives here, not in Runtime, so Runtime keeps no Win32 dependency.</summary>
    private static void RegisterInputKeys(LogiRuntime rt, IInputInjector injector) =>
        rt.Builtins.Register("input.keys", (req, p, ct) =>
        {
            p.TryGetValue("keys", out var keys);
            if (!ChordInjection.TryBuild(keys, out var inputs, out var error))
                return Task.FromResult(new InvocationResult(req.ActionId, InvocationOutcome.Failed, error ?? "Invalid keys.", null, null));
            try { injector.Send(inputs); }
            catch (Exception ex) { return Task.FromResult(new InvocationResult(req.ActionId, InvocationOutcome.Failed, "Send failed: " + ex.Message, null, null)); }
            return Task.FromResult(new InvocationResult(req.ActionId, InvocationOutcome.Done, $"Sent {keys!.Trim()}.", null, null));
        });

    /// <summary>Built-in input.text: types the "text" parameter as Unicode (independent of keyboard layout).</summary>
    private static void RegisterInputText(LogiRuntime rt, IInputInjector injector) =>
        rt.Builtins.Register("input.text", (req, p, ct) =>
        {
            p.TryGetValue("text", out var text);
            if (!ChordInjection.TryBuildText(text, out var inputs, out var error))
                return Task.FromResult(new InvocationResult(req.ActionId, InvocationOutcome.Failed, error ?? "Invalid text.", null, null));
            try { injector.Send(inputs); }
            catch (Exception ex) { return Task.FromResult(new InvocationResult(req.ActionId, InvocationOutcome.Failed, "Send failed: " + ex.Message, null, null)); }
            return Task.FromResult(new InvocationResult(req.ActionId, InvocationOutcome.Done, $"Typed {text!.Length} characters.", null, null));
        });

    /// <summary>Creates and starts the keyboard/mouse layer (normal launch only).</summary>
    public void StartInputLayer()
    {
        if (InputLayer != null) return;
        var rt = Runtime;
        var svc = new InputLayerService(
            () => rt.Profile.Current.Input, new WindowsInputHooks(), Injector,
            async a =>
            {
                var r = await rt.Invoker.InvokeAsync(new InvocationRequest(a.ActionId, a.FromMouse ? InvocationSource.Mouse : InvocationSource.Keyboard, a.Arguments, null), CancellationToken.None);
                if (r.Outcome != InvocationOutcome.Done)
                    rt.Diagnostics.Record(DiagnosticLevel.Warning, "input", "input.action", $"{a.ActionId} ({a.Trigger}): {r.Outcome}: {r.Message}");
            },
            (level, msg) => rt.Diagnostics.Record(level switch { "error" => DiagnosticLevel.Error, "warning" => DiagnosticLevel.Warning, _ => DiagnosticLevel.Info }, "input", "input." + level, msg),
            Path.Combine(rt.Root.State, "input-layer.disabled"));
        _profileReloaded = (_, _) => { svc.Reload(); _ = RebuildReleaseAsync(); };
        rt.Profile.Reloaded += _profileReloaded;
        InputLayer = svc;
        svc.StatusChanged += () => _ = SyncReleaseAsync();
        svc.StatusChanged += () =>
        {
            var st = svc.Status;
            if (!_restoringToggle && st.Running && AppSettings.Current.InputLayerOn != st.Enabled) AppSettings.Update(s => s with { InputLayerOn = st.Enabled });
        };
        _ = RebuildReleaseAsync();
        SetUpLogitechClosed();
        _restoringToggle = true;
        svc.Start();
        svc.SetEnabled(AppSettings.Current.InputLayerOn); // remembered state; off unless the owner turned it on
        _restoringToggle = false;
    }

    private LogiCoolJ.Hardware.Adapters.ControlReleaseService? _release;
    private readonly SemaphoreSlim _releaseGate = new(1, 1);

    /// <summary>Builds the Logitech control release from input.json (releaseFromLogitech) and syncs it with the layer state.</summary>
    private async Task RebuildReleaseAsync()
    {
        await _releaseGate.WaitAsync();
        try
        {
            if (_release != null) { await _release.DisposeAsync(); _release = null; }
            var list = new List<LogiCoolJ.Hardware.Adapters.ReleasedControl>();
            foreach (var r in Runtime.Profile.Current.Input?.ReleaseFromLogitech ?? Array.Empty<LogiCoolJ.Contracts.Input.ReleaseFromLogitech>())
            {
                if (!ushort.TryParse(r.ProductId, System.Globalization.NumberStyles.HexNumber, null, out var pid)) continue;
                foreach (var c in r.Controls)
                    if (ushort.TryParse(c, System.Globalization.NumberStyles.HexNumber, null, out var cid)) list.Add(new(pid, cid));
            }
            BuildDeviceGestures();
            if (list.Count > 0)
                _release = new LogiCoolJ.Hardware.Adapters.ControlReleaseService(new LogiCoolJ.Hardware.Hid.WindowsHidProvider(), list,
                    (level, msg) => Runtime.Diagnostics.Record(level == "warning" ? DiagnosticLevel.Warning : DiagnosticLevel.Info, "input", "input.release", msg));
        }
        finally { _releaseGate.Release(); }
        await SyncReleaseAsync();
    }

    private LogiCoolJ.Hardware.Adapters.HidppDivertedListener? _gestureListener;
    private DeviceGestureRecognizer? _gestureRecognizer;
    private readonly object _gestureGate = new();

    /// <summary>Builds the listen-only device gesture reader from input.json deviceGestures (Stage A). Caller holds _releaseGate.</summary>
    private void BuildDeviceGestures()
    {
        if (_gestureListener != null) { _gestureListener.StopAsync().GetAwaiter().GetResult(); _gestureListener = null; }
        if (_gestureClaim != null) { _gestureClaim.DisposeAsync().AsTask().GetAwaiter().GetResult(); _gestureClaim = null; }
        var defs = Runtime.Profile.Current.Input?.DeviceGestures ?? Array.Empty<LogiCoolJ.Contracts.Input.DeviceGestureDefinition>();
        if (defs.Count == 0) { _gestureRecognizer = null; return; }
        var rec = new DeviceGestureRecognizer(defs);
        foreach (var i in rec.Issues) Runtime.Diagnostics.Record(DiagnosticLevel.Warning, "input", "input.device-gesture", "input.json: " + i);
        if (rec.Count == 0) return;
        _gestureRecognizer = rec;
        var listener = new LogiCoolJ.Hardware.Adapters.HidppDivertedListener(new LogiCoolJ.Hardware.Hid.WindowsHidProvider(), rec.ProductIds.ToList(),
            (level, msg) => Runtime.Diagnostics.Record(level == "warning" ? DiagnosticLevel.Warning : DiagnosticLevel.Info, "input", "input.device-gesture", msg));
        listener.Held += (pid, held) =>
        {
            TriggeredAction? a;
            lock (_gestureGate) a = rec.OnHeld(pid, held, Environment.TickCount64);
            if (a != null) _ = DispatchGestureAsync(a);
        };
        listener.RawXY += (pid, dx, dy) => { lock (_gestureGate) rec.OnRawXY(pid, dx, dy); };
        listener.Lost += _ => { lock (_gestureGate) rec.Reset(); };
        _gestureListener = listener;

        var parsed = defs.Where(d => d.Route).Select(d => (Def: d, Ok: ushort.TryParse(d.ProductId, System.Globalization.NumberStyles.HexNumber, null, out var pid)
                                                              & ushort.TryParse(d.Control, System.Globalization.NumberStyles.HexNumber, null, out var cid), pid, cid))
                         .Where(x => x.Ok).ToList();
        var routed = parsed.Select(x => new LogiCoolJ.Hardware.Adapters.ReleasedControl(x.pid, x.cid)).Distinct().ToList();
        // Click-only controls (Forward, top button) need no raw XY: the pointer keeps moving while they are held.
        var clickOnly = parsed.Where(x => x.Def.Up == null && x.Def.Down == null && x.Def.Left == null && x.Def.Right == null)
                              .Select(x => new LogiCoolJ.Hardware.Adapters.ReleasedControl(x.pid, x.cid)).ToList();
        var closedOnly = parsed.Where(x => x.Def.OnlyWhenLogitechClosed).Select(x => new LogiCoolJ.Hardware.Adapters.ReleasedControl(x.pid, x.cid)).ToHashSet();
        if (routed.Count > 0)
            _gestureClaim = new LogiCoolJ.Hardware.Adapters.ControlClaimService(new LogiCoolJ.Hardware.Hid.WindowsHidProvider(), routed,
                (level, msg) => Runtime.Diagnostics.Record(level == "warning" ? DiagnosticLevel.Warning : DiagnosticLevel.Info, "input", "input.route", msg),
                withoutRawXy: clickOnly,
                claimNow: c => !closedOnly.Contains(c) || !OptionsAgentRunningCached());
    }

    // The Options+ agent check runs on every gesture and every claim pass; one process scan per second is enough.
    private long _optionsCheckedAt = long.MinValue / 2;
    private bool _optionsRunning;
    private bool OptionsAgentRunningCached()
    {
        var now = Environment.TickCount64;
        if (now - _optionsCheckedAt > 1000) { _optionsRunning = LogiCoolJ.Hardware.Adapters.LogitechProcessDetector.OptionsAgentRunning(); _optionsCheckedAt = now; }
        return _optionsRunning;
    }

    private LogiCoolJ.Hardware.Adapters.ControlClaimService? _gestureClaim;

    // ---- Logitech closed mode (owner-started, confirm first; LIFT_GESTURE_ASSESSMENT.md / handoff "queued next item") ----
    public LogiCoolJ.Hardware.Adapters.LogitechQuietMode? LogitechClosed { get; private set; }
    private LogiCoolJ.Hardware.Adapters.ControlReleaseService? _closedRelease;
    /// <summary>Shows the owner the confirmation (set by the window host). Returns true only on an explicit yes.</summary>
    public Func<Task<bool>>? ConfirmCloseLogitech { get; set; }

    public const string CloseLogitechConfirmation =
        "Close Logitech Options+ and Logi Plugin Service, and keep them closed until Hand Back?\n\n" +
        "While Logitech is closed:\n" +
        "- Lift: the buttons set up in Logi Cool J (Back gestures, Forward, the top button) keep working through Logi Cool J when the " +
        "keyboard/mouse layer is on, also after the mouse wakes or reconnects. Other Lift buttons (e.g. Middle-button gestures) return to the mouse's built-in behaviour.\n" +
        "- MX Keys: Options+ shortcuts stop. Calculator (types the bullet) and Play/Pause (F9) are handled by Logi Cool J when the layer is on. " +
        "Brightness-up (Win+H) and the emoji key go back to their built-in functions. Media, volume, show desktop and task view keep working.\n" +
        "- Creative Keypad and Dialpad lose their Options+ profiles.\n\n" +
        "Hand Back (tray or Settings) or quitting Logi Cool J starts Logitech again. Nothing is uninstalled and no Options+ setting is changed.";

    private void SetUpLogitechClosed()
    {
        var rt = Runtime;
        LogitechClosed = new LogiCoolJ.Hardware.Adapters.LogitechQuietMode(new LogiCoolJ.Hardware.Adapters.WindowsProcessControl(), rt.Root.State,
            (level, msg) => rt.Diagnostics.Record(level == "warning" ? DiagnosticLevel.Warning : DiagnosticLevel.Info, "logitech", "logitech.closed", msg));
        LogitechClosed.RecoverAfterCrash();
    }

    /// <summary>Asks the owner, then closes Logitech and returns captured keys to their built-in behaviour. False if declined.</summary>
    public async Task<bool> CloseLogitechAsync()
    {
        if (LogitechClosed == null || LogitechClosed.Active) return LogitechClosed?.Active == true;
        if (ConfirmCloseLogitech == null || !await ConfirmCloseLogitech()) return false;
        LogitechClosed.Start();
        var provider = new LogiCoolJ.Hardware.Hid.WindowsHidProvider();
        var pids = provider.Enumerate().Where(i => i.VendorId == 0x046D && i.UsagePage == 0xFF43 && i.OutputReportLength == 20 && i.ProductId is not 0xC354 and not 0xBC00)
                           .Select(i => i.ProductId).Distinct().ToList();
        var routed = new List<LogiCoolJ.Hardware.Adapters.ReleasedControl>();
        foreach (var d in Runtime.Profile.Current.Input?.DeviceGestures ?? Array.Empty<LogiCoolJ.Contracts.Input.DeviceGestureDefinition>())
            if (d.Route && ushort.TryParse(d.ProductId, System.Globalization.NumberStyles.HexNumber, null, out var p) && ushort.TryParse(d.Control, System.Globalization.NumberStyles.HexNumber, null, out var c))
                routed.Add(new(p, c));
        _closedRelease = new LogiCoolJ.Hardware.Adapters.ControlReleaseService(provider, pids, routed,
            (level, msg) => Runtime.Diagnostics.Record(level == "warning" ? DiagnosticLevel.Warning : DiagnosticLevel.Info, "logitech", "logitech.release", msg));
        await _closedRelease.SetActiveAsync(true);
        return true;
    }

    /// <summary>Hand Back: put captured keys back, then start Logitech again (it re-applies its own settings).</summary>
    public async Task HandBackLogitechAsync()
    {
        if (_closedRelease != null) { try { await _closedRelease.DisposeAsync(); } catch { } _closedRelease = null; }
        LogitechClosed?.Stop();
    }

    private async Task DispatchGestureAsync(TriggeredAction a)
    {
        // "DeviceGesture:<id>:<slot>": a control marked onlyWhenLogitechClosed belongs to Options+ while its agent runs.
        var parts = a.Trigger.Split(':');
        if (parts.Length >= 2 && parts[0] == "DeviceGesture"
            && (Runtime.Profile.Current.Input?.DeviceGestures?.Any(d => d.Id == parts[1] && d.OnlyWhenLogitechClosed) ?? false)
            && OptionsAgentRunningCached())
            return;
        var r = await Runtime.Invoker.InvokeAsync(new InvocationRequest(a.ActionId, InvocationSource.Mouse, a.Arguments, null), CancellationToken.None);
        if (r.Outcome != InvocationOutcome.Done)
            Runtime.Diagnostics.Record(DiagnosticLevel.Warning, "input", "input.action", $"{a.ActionId} ({a.Trigger}): {r.Outcome}: {r.Message}");
    }

    private async Task SyncReleaseAsync()
    {
        await _releaseGate.WaitAsync();
        try
        {
            var st = InputLayer?.Status;
            var on = st is { Running: true, Enabled: true };
            if (_release != null) await _release.SetActiveAsync(on);
            if (_gestureClaim != null) await _gestureClaim.SetActiveAsync(on);
            if (_gestureListener != null)
            {
                if (on) _gestureListener.Start();
                else { await _gestureListener.StopAsync(); lock (_gestureGate) _gestureRecognizer?.Reset(); }
            }
        }
        catch (Exception ex) { Runtime.Diagnostics.Record(DiagnosticLevel.Warning, "input", "input.release", "Logitech control release failed: " + ex.Message); }
        finally { _releaseGate.Release(); }
    }

    private EventHandler? _profileReloaded;
    private volatile bool _restoringToggle;

    public async ValueTask DisposeAsync()
    {
        if (_profileReloaded != null) Runtime.Profile.Reloaded -= _profileReloaded;
        try { await HandBackLogitechAsync(); } catch { } // quitting always brings Logitech back
        if (_gestureListener != null) { try { await _gestureListener.DisposeAsync(); } catch { } }
        if (_gestureClaim != null) { try { await _gestureClaim.DisposeAsync(); } catch { } } // put the Lift back as it was
        if (_release != null) { try { await _release.DisposeAsync(); } catch { } } // hand controls back to Logitech first
        if (InputLayer != null) await InputLayer.DisposeAsync(); // then unhook, before devices are released
        try { await App.StopAsync(TimeSpan.FromSeconds(3)); } catch { }
        await Runtime.DisposeAsync(); // releases device handles so Options+ can reclaim them
        await App.DisposeAsync();
    }
}
