using System.Text.RegularExpressions;
using LogiCoolJ.Contracts.Hardware;
using LogiCoolJ.Contracts.Runtime;
using LogiCoolJ.Runtime.Actions;
using LogiCoolJ.Runtime.Completion;
using LogiCoolJ.Runtime.Context;
using LogiCoolJ.Runtime.Forge;
using LogiCoolJ.Runtime.Workspace;
using LogiCoolJ.Runtime.Diagnostics;
using LogiCoolJ.Runtime.Hardware;
using LogiCoolJ.Runtime.HighTemplar;
using LogiCoolJ.Runtime.Privacy;
using LogiCoolJ.Runtime.Profile;
using LogiCoolJ.Runtime.Providers;
using LogiCoolJ.Runtime.Staging;
using LogiCoolJ.Runtime.Storage;

namespace LogiCoolJ.Runtime;

public sealed class RuntimeOptions
{
    public DataRoot? DataRoot { get; init; }
    public required IHardwareService Hardware { get; init; }
    public IClipboardAccess? Clipboard { get; init; }
    public IWindowApi? Windows { get; init; }
    public ISystemLauncher? Launcher { get; init; }
    public IProcessRunner? ProcessRunner { get; init; }
    public TimeProvider? Time { get; init; }
    public Func<string, string?>? FindShell { get; init; }
    public bool StartHardware { get; init; } = true;
    /// <summary>High Templar transport; null uses the always-unavailable default until the transport spike lands.</summary>
    public IHighTemplarTransport? HighTemplarTransport { get; init; }
    public HighTemplarOptions? HighTemplarOptions { get; init; }
}

/// <summary>Composition of the runtime services. Experiences added later register builtins and dynamic views here.</summary>
public sealed class LogiRuntime : IAsyncDisposable
{
    public DataRoot Root { get; }
    public TimeProvider Time { get; }
    public DiagnosticsService Diagnostics { get; }
    public RuntimeEventBus Events { get; }
    public ProfileStore Profile { get; }
    public PrivacyRouter Privacy { get; }
    public ContextService Context { get; }
    public ProjectResolver Projects { get; }
    public StagingService Staging { get; }
    public RoutineRunner Routines { get; }
    public BuiltinRegistry Builtins { get; }
    public ActionInvoker Invoker { get; }
    public RecipeEngine Recipes { get; }
    public ProviderRegistry Providers { get; }
    public DelegatingSecretBroker SecretBroker { get; }
    public IHardwareService Hardware { get; }
    public HardwareProjection Projection { get; }
    public CompletionEngine Completion { get; }
    public WorkspaceManager Workspaces { get; }
    public ForgeEngine Forge { get; }
    public HighTemplarService HighTemplar { get; }
    public RecoveryCatalog Recovery { get; }
    public IClipboardAccess Clipboard { get; }
    public ISystemLauncher Launcher { get; }
    public JsonlLog HistoryLog { get; }
    public JsonlLog EventLog { get; }
    public JsonlLog DiagnosticsLog { get; }

    private readonly RuntimeOptions _options;
    private Dictionary<string, string?> _lastRoots = new();
    private Regex[] _ownerPatterns = Array.Empty<Regex>();
    private object? _ownerPatternsSource;

    public LogiRuntime(RuntimeOptions options)
    {
        _options = options;
        Root = options.DataRoot ?? new DataRoot();
        Root.EnsureCreated();
        Time = options.Time ?? TimeProvider.System;
        HistoryLog = new JsonlLog(Path.Combine(Root.History, "history.jsonl"));
        EventLog = new JsonlLog(Path.Combine(Root.Logs, "events.jsonl"));
        DiagnosticsLog = new JsonlLog(Path.Combine(Root.Diagnostics, "diagnostics.jsonl"));
        Diagnostics = new DiagnosticsService(DiagnosticsLog, Time);
        Events = new RuntimeEventBus(EventLog, Time);
        Profile = new ProfileStore(Root, Diagnostics);
        Privacy = new PrivacyRouter(() => Profile.Current.Privacy.OutboundEnabled, OwnerPatterns);
        Clipboard = options.Clipboard ?? new Win32Clipboard();
        Launcher = options.Launcher ?? new SystemLauncher();
        var windows = options.Windows ?? new Win32WindowApi();
        Projects = new ProjectResolver(() => Profile.Current.Projects);
        Context = new ContextService(Clipboard, windows, Projects, Time);
        var runner = options.ProcessRunner ?? new ProcessRunner();
        Staging = new StagingService(Root, Privacy, runner, Context, Launcher, Clipboard, Time, () => Profile.Current, Diagnostics, Events, HistoryLog, options.FindShell);
        Routines = new RoutineRunner(Root, () => Profile.Current, runner, Privacy, HistoryLog, Time, options.FindShell);
        Providers = new ProviderRegistry(Diagnostics, Time);
        SecretBroker = new DelegatingSecretBroker();
        Builtins = new BuiltinRegistry();
        Invoker = new ActionInvoker(() => Profile.Current, Builtins, Routines, Providers, Launcher, Clipboard, Privacy, Diagnostics, HistoryLog, Time);
        Recipes = new RecipeEngine(() => Profile.Current, Invoker, Time);
        Invoker.AttachRecipes(Recipes);
        new MasterShellBuiltins(Context, Staging, () => Profile.Current, Clipboard, Diagnostics).Register(Builtins);
        Hardware = options.Hardware;
        Projection = new HardwareProjection(Hardware, () => Profile.Current, Invoker, Staging, Time, Diagnostics, Events);
        Projection.RegisterDynamicView(MasterShellView.ViewId, () => MasterShellView.Build(Staging, Privacy));
        Completion = new CompletionEngine(Root, Projects, Context, () => Profile.Current, Privacy, Diagnostics, Events, Time, HistoryLog);
        Workspaces = new WorkspaceManager(() => Profile.Current, windows, Launcher, Diagnostics, Events, Time);
        Forge = new ForgeEngine(Privacy, new JsonlLog(Path.Combine(Root.History, "forge.jsonl")), Time);
        var forgeState = new ForgeViewState();
        Projection.RegisterDynamicView(ViewIds.Catcher, () => CatcherView.Build(Completion));
        Projection.RegisterDynamicView(ViewIds.Workspace, () => WorkspaceView.Build(Workspaces));
        Projection.RegisterDynamicView(ViewIds.Forge, () => ForgeView.Build(Forge, forgeState));
        new ExperienceBuiltins(Completion, Workspaces, Forge, forgeState, Clipboard, () => Profile.Current, () => Projection, Context).Register(Builtins);
        HighTemplar = new HighTemplarService(options.HighTemplarTransport, Diagnostics, Events, Time, options.HighTemplarOptions);
        Projection.RegisterDynamicView(HighTemplarView.ViewId, () => HighTemplarView.Build(HighTemplar));
        // Dial = mode, roller = transcript slot. Only reversible selection actions are reachable from rotation.
        Projection.RegisterRotationHandler(HighTemplarView.ViewId, (kind, mag) =>
        {
            if (mag == 0) return Task.CompletedTask;
            var id = kind == ControlKind.Dial ? (mag > 0 ? HighTemplarIds.ModeNext : HighTemplarIds.ModePrevious) : (mag > 0 ? HighTemplarIds.SlotNext : HighTemplarIds.SlotPrevious);
            return Invoker.InvokeAsync(new InvocationRequest(id, InvocationSource.Dialpad, null, null), CancellationToken.None);
        });
        new HighTemplarBuiltins(HighTemplar, (view, ct) => Projection.ShowViewAsync(view, true, ct)).Register(Builtins);
        HighTemplar.Changed += (_, _) => _ = Projection.RefreshAsync();
        Completion.Changed += (_, _) => UpdateCatcherAlert();
        Projection.ViewChanged += (_, _) => RefreshSuggestions();
        Recovery = new RecoveryCatalog();
        RegisterRecovery();
        Profile.Reloaded += (_, _) => OnProfileReloaded();
        Hardware.DeviceStatusChanged += (_, st) => Events.Publish("device.changed", new { deviceId = st.Identity.DeviceId, kind = st.Identity.Kind, state = st.State });
    }

    private IReadOnlyList<Regex> OwnerPatterns()
    {
        var src = Profile.Current.Privacy;
        if (!ReferenceEquals(src, _ownerPatternsSource))
        {
            _ownerPatterns = src.ConfidentialPatterns.Select(p => new Regex(p, RegexOptions.None, TimeSpan.FromMilliseconds(100))).ToArray();
            _ownerPatternsSource = src;
        }
        return _ownerPatterns;
    }

    /// <summary>Fills Suggestion slots from the current context on a deliberate trigger (a view being shown). No polling.</summary>
    private void RefreshSuggestions()
    {
        if (!Projection.CurrentView.Slots.Any(s => s.Role == SlotRole.Suggestion)) return;
        _ = Task.Run(async () =>
        {
            try
            {
                var snap = await Context.CaptureAsync(new ContextCaptureOptions(false, false, null), CancellationToken.None).ConfigureAwait(false);
                await Projection.SetSuggestionsAsync(SuggestionEngine.Rank(snap, Profile.Current.Actions, 9), CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) { Diagnostics.Record(DiagnosticLevel.Warning, "projection", "projection.suggestions-failed", ex.GetType().Name); }
        });
    }

    private void UpdateCatcherAlert()
    {
        var items = Completion.Items();
        var state = items.Any(i => i.Event.Kind == CompletionKind.NeedsInput) ? LiveState.NeedsInput
            : items.Any(i => i.Event.Kind == CompletionKind.Failed) ? LiveState.Failed
            : items.Count > 0 ? LiveState.Completed : LiveState.Idle;
        // Edge glow + badge on the Catcher tile only: no view change, no focus change.
        _ = Projection.SetLiveStateAsync("catcher.open", state, items.Count == 0 ? null : Math.Min(items.Count, 99).ToString(), CancellationToken.None);
        _ = Projection.RefreshAsync();
    }

    private void OnProfileReloaded()
    {
        var before = _lastRoots;
        _lastRoots = Profile.Current.Projects.ToDictionary(p => p.Id, p => p.RootPath);
        Providers.Load(Profile.Current.Providers);
        Staging.OnProfileReloaded(before);
        Projection.OnProfileReloaded();
        Events.Publish("profile.reloaded", new { issues = Profile.Current.Issues.Count(i => i.Severity != "info") });
    }

    private void RegisterRecovery()
    {
        Recovery.Register(new("reload-profile", "Reload profile", "Re-read the JSON profile files and re-validate them."), ct => { Profile.Load(); return Task.FromResult($"Profile reloaded; {Profile.Current.Issues.Count(i => i.Severity != "info")} issue(s)."); });
        Recovery.Register(new("repaint-hardware", "Repaint devices", "Render the current view again."), async ct => { await Projection.RenderAsync(ct); return "Repainted."; });
        Recovery.Register(new("reconnect-hardware", "Reconnect devices", "Release the devices and discover them again."), async ct =>
        {
            // Same guard as Take over: a reconnect after a hand back must not claim devices while Logitech software runs.
            if (Hardware is SwitchableHardware sw && sw.Active is not LogiCoolJ.Contracts.Hardware.IHardwareSimulator && sw.StartGuard?.Invoke() is { } refusal) return refusal;
            await Hardware.StopAsync(ct);
            try { await Hardware.StartAsync(ct); }
            catch (InvalidOperationException ex) { return ex.Message; }
            await Projection.RenderAsync(ct);
            return "Devices reconnected.";
        });
        Recovery.Register(new("reconnect-high-templar", "Reconnect High Templar", "Try the High Templar connection again now."), async ct => { await HighTemplar.ReconnectNowAsync(ct); return $"High Templar: {HighTemplar.Status.Connection}."; });
        Recovery.Register(new("release-hardware", "Hand back to Logitech", "Release device handles so Logitech Options+ can reclaim them."), async ct => { await Hardware.StopAsync(ct); return "Devices released."; });
        Recovery.Register(new("check-providers", "Check providers", "Run a health check on every provider."), async ct => { var h = await Providers.CheckAllAsync(ct); return $"{h.Count} provider(s) checked."; });
        Recovery.Register(new("expire-stale-staging", "Expire stale staging", "Mark expired staging items as expired."), ct => Task.FromResult($"{Staging.List().Count(t => t.State == StagingState.Expired)} expired item(s)."));
    }

    public async Task StartAsync(CancellationToken ct = default)
    {
        Profile.Load();
        Staging.LoadPersisted();
        Projection.Attach();
        Completion.Start();
        await HighTemplar.StartAsync(ct).ConfigureAwait(false);
        await Providers.CheckAllAsync(ct).ConfigureAwait(false);
        if (_options.StartHardware)
        {
            try { await Hardware.StartAsync(ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Diagnostics.Record(DiagnosticLevel.Error, "hardware", "hardware.start-failed", ex.GetType().Name + ": " + ex.Message, "reconnect-hardware");
            }
        }
        await Projection.RenderAsync(ct).ConfigureAwait(false);
        Events.Publish("runtime.started", null, persist: true);
    }

    /// <summary>Release devices (Hand back to Logitech).</summary>
    public Task ReleaseHardwareAsync(CancellationToken ct = default) => Hardware.StopAsync(ct);

    public async ValueTask DisposeAsync()
    {
        Completion.Dispose();
        await HighTemplar.DisposeAsync().ConfigureAwait(false);
        Projection.Dispose();
        // No orphaned children: cancel running commands (ProcessRunner kills the process tree) and give them a moment to unwind.
        Staging.CancelAll();
        for (var i = 0; i < 20 && Staging.RunningCount > 0; i++) await Task.Delay(100).ConfigureAwait(false);
        try { await Hardware.StopAsync(CancellationToken.None).ConfigureAwait(false); } catch { }
        await Hardware.DisposeAsync().ConfigureAwait(false);
    }
}
