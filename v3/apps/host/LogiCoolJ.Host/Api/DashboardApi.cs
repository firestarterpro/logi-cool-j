using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LogiCoolJ.Contracts.Hardware;
using LogiCoolJ.Contracts.Library;
using LogiCoolJ.Contracts.Runtime;
using LogiCoolJ.Runtime;
using LogiCoolJ.Runtime.Actions;
using LogiCoolJ.Runtime.Context;
using LogiCoolJ.Runtime.Hardware;
using LogiCoolJ.Host;
using LogiCoolJ.Input;
using LogiCoolJ.Runtime.Privacy;
using LogiCoolJ.Runtime.Profile;
using LogiCoolJ.Runtime.Staging;
using LogiCoolJ.Runtime.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace LogiCoolJ.Host.Api;

/// <summary>Loopback HTTP + WebSocket API (lock D4): bearer token, Origin check, nothing but 127.0.0.1.</summary>
public sealed class DashboardApi
{
    public const string DashboardOrigin = "https://dashboard.logicoolj.local";

    private readonly LogiRuntime _rt;
    private readonly string _token;
    private readonly HashSet<string> _origins = new(StringComparer.OrdinalIgnoreCase) { DashboardOrigin };
    private readonly WebSocketHub _hub = new();
    private readonly SwitchableHardware _hardware;
    private readonly HardwareFactory _factory;
    private string _mode => _hardware.Mode;
    private readonly Action? _shutdown;
    private readonly Func<InputLayerService?> _input;
    private readonly AppSettingsStore? _appSettings;
    /// <summary>Logitech closed mode hooks (null in headless/test hosts).</summary>
    public Func<object>? LogitechStatus { get; set; }
    public Func<Task<bool>>? CloseLogitech { get; set; }
    public Func<Task>? HandBackLogitech { get; set; }
    /// <summary>Live HID++ control reader for the Keys &amp; Buttons page (null in headless/test hosts: devices then show as not connected).</summary>
    public LogiCoolJ.Hardware.Adapters.IControlInventory? ControlInventory { get; set; }
    private InputProfileEditor? _editor;
    private InputProfileEditor Editor => _editor ??= new InputProfileEditor(_rt.Root.Profile, ActionExists, () => _rt.Profile.Load());

    private bool ActionExists(string id) =>
        _rt.Profile.Current.FindAction(id) is not null || _rt.Profile.Current.FindRecipe(id) is not null || BuiltinIds.All.Contains(id) || _rt.Builtins.TryGet(id, out _);

    public DashboardApi(LogiRuntime rt, string token, SwitchableHardware hardware, HardwareFactory factory, Action? shutdown, Func<InputLayerService?>? input = null, AppSettingsStore? appSettings = null)
    {
        _input = input ?? (() => null);
        _appSettings = appSettings;
        _rt = rt; _token = token; _hardware = hardware; _factory = factory; _shutdown = shutdown;
        _rt.Events.Published += (_, e) => _hub.Broadcast(e.Type, e.At, e.Payload);
        _rt.Diagnostics.Recorded += (_, d) => _hub.Broadcast("diagnostic", d.At, d);
    }

    public void AllowOrigin(string origin) => _origins.Add(origin);

    private static readonly JsonSerializerOptions Json = LogiJson.Options;

    // ---------- pipeline ----------

    public void Map(WebApplication app)
    {
        app.UseWebSockets();
        app.Use(async (ctx, next) =>
        {
            var path = ctx.Request.Path;
            var isApi = path.StartsWithSegments("/api") || path.StartsWithSegments("/ws");
            if (!isApi) { await next(); return; }

            var origin = ctx.Request.Headers.Origin.ToString();
            if (origin.Length > 0)
            {
                if (!_origins.Contains(origin)) { ctx.Response.StatusCode = StatusCodes.Status403Forbidden; await ctx.Response.WriteAsJsonAsync(new ErrorDto("origin", "Origin not allowed."), Json); return; }
                ctx.Response.Headers["Access-Control-Allow-Origin"] = origin;
                ctx.Response.Headers["Vary"] = "Origin";
                ctx.Response.Headers["Access-Control-Allow-Headers"] = "authorization, content-type";
                ctx.Response.Headers["Access-Control-Allow-Methods"] = "GET, POST, PUT, OPTIONS";
                ctx.Response.Headers["Access-Control-Allow-Private-Network"] = "true";
            }
            if (HttpMethods.IsOptions(ctx.Request.Method)) { ctx.Response.StatusCode = StatusCodes.Status204NoContent; return; }

            var supplied = ctx.Request.Headers.Authorization.ToString();
            if (supplied.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) supplied = supplied[7..];
            else supplied = path.StartsWithSegments("/ws") ? ctx.Request.Query["token"].ToString() : "";
            if (!FixedTimeEquals(supplied, _token)) { ctx.Response.StatusCode = StatusCodes.Status401Unauthorized; await ctx.Response.WriteAsJsonAsync(new ErrorDto("unauthorized", "Missing or wrong token."), Json); return; }
            try { await next(); }
            catch (StagingException ex) { await Fail(ctx, StatusCodes.Status409Conflict, ex.Code, ex.Message); }
            catch (RoutineException ex) { await Fail(ctx, StatusCodes.Status400BadRequest, ex.Code, ex.Message); }
            catch (KeyNotFoundException ex) { await Fail(ctx, StatusCodes.Status404NotFound, "not-found", ex.Message); }
            catch (ArgumentException ex) { await Fail(ctx, StatusCodes.Status400BadRequest, "bad-request", ex.Message); }
        });

        app.Map("/ws", async ctx =>
        {
            if (!ctx.WebSockets.IsWebSocketRequest) { ctx.Response.StatusCode = StatusCodes.Status400BadRequest; return; }
            using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
            await _hub.HandleAsync(ws, ctx.RequestAborted);
        });

        var api = app.MapGroup("/api");
        api.MapGet("/state", async () => await BuildState());
        api.MapGet("/library", () => BuildLibrary());
        api.MapGet("/projects", () => _rt.Profile.Current.Projects.Select(p => new ProjectDto(p.Id, p.Name, p.RootPath, p.DefaultShell)));
        api.MapGet("/windows", () => _rt.Context.ListWindows().Select(w => new WindowDto(w.Hwnd, w.ProcessId, w.ProcessName, w.Title)));
        api.MapPost("/actions/review", (ReviewBody b) => Results.Json(IssueReview(b.ActionId), Json));
        api.MapPost("/invoke", async (InvokeBody b) => await InvokeFromDashboard(b));
        api.MapPost("/library/slot", (SlotBody b) => SetSlot(b));
        api.MapPost("/profile/reload", () => { _rt.Profile.Load(); return Results.Ok(new { issues = _rt.Profile.Current.Issues }); });

        // MasterShell
        var ms = api.MapGroup("/mastershell");
        ms.MapGet("/staging", () => _rt.Staging.List().Select(t => View(t, includeResult: false)).ToList());
        ms.MapGet("/staging/{id}", async (string id) => await ViewById(id));
        ms.MapPost("/capture", async (CaptureBody b) =>
        {
            var args = new Dictionary<string, string>();
            if (!string.IsNullOrWhiteSpace(b.ProjectId)) args["projectId"] = b.ProjectId!;
            if (!string.IsNullOrWhiteSpace(b.WorkingDirectory)) args["workingDirectory"] = b.WorkingDirectory!;
            if (!string.IsNullOrWhiteSpace(b.Shell)) args["shell"] = b.Shell!;
            return await Invoke(BuiltinIds.MasterShellCapture, args, true);
        });
        ms.MapPost("/stage", async (StageBody b) =>
        {
            var project = string.IsNullOrWhiteSpace(b.ProjectId) ? null : b.ProjectId;
            var rec = project is null ? null : _rt.Profile.Current.FindProject(project);
            var dir = string.IsNullOrWhiteSpace(b.WorkingDirectory) ? rec?.RootPath : b.WorkingDirectory;
            var shell = ShellResolver.Resolve(b.Text ?? "", b.Shell, rec?.DefaultShell ?? _rt.Profile.Current.Settings.DefaultShell);
            var target = b.ReturnHwnd is { } h ? _rt.Context.ExplicitTarget(h) : new ReturnTarget(null, "unknown", null, Confidence.Unknown);
            var tx = await _rt.Staging.StageAsync(StagingOrigin.Manual, new StagedCommand(b.Text ?? "", shell.Shell, shell.Reason, dir, project, target), null, default);
            return Results.Json(View(tx, true), Json);
        });
        ms.MapPost("/{id}/edit", async (string id, EditBody b) =>
        {
            var cur = await _rt.Staging.GetAsync(id, default) ?? throw new KeyNotFoundException("No such staging.");
            var target = b.ReturnHwnd is { } h ? _rt.Context.ExplicitTarget(h)
                : b.KeepReturnTarget == false ? new ReturnTarget(null, "unknown", null, Confidence.Unknown) : cur.Command.ReturnTarget;
            var project = string.IsNullOrWhiteSpace(b.ProjectId) ? null : b.ProjectId;
            // A blank directory with a chosen project falls back to the project's root, as /stage does.
            var dir = string.IsNullOrWhiteSpace(b.WorkingDirectory)
                ? (project is null ? null : _rt.Profile.Current.FindProject(project)?.RootPath)
                : b.WorkingDirectory;
            var cmd = new StagedCommand(b.Text ?? "", string.IsNullOrWhiteSpace(b.Shell) ? "auto" : b.Shell!, null,
                string.IsNullOrWhiteSpace(dir) ? null : dir, project, target);
            var tx = await _rt.Staging.EditAsync(id, cmd, default);
            return Results.Json(View(tx, true), Json);
        });
        ms.MapPost("/{id}/approve", async (string id, FingerprintBody b) =>
        {
            await _rt.Staging.ApproveAsync(id, b.Fingerprint, "dashboard-run", default);
            return await ViewById(id);
        });
        ms.MapPost("/{id}/run", async (string id) =>
        {
            var r = await Invoke(BuiltinIds.MasterShellRun, new Dictionary<string, string> { ["transactionId"] = id }, true);
            return r;
        });
        ms.MapPost("/{id}/approve-run", async (string id, FingerprintBody b) =>
        {
            await _rt.Staging.ApproveAsync(id, b.Fingerprint, "dashboard-run", default);
            return await Invoke(BuiltinIds.MasterShellRun, new Dictionary<string, string> { ["transactionId"] = id }, true);
        });
        ms.MapPost("/{id}/open-terminal", async (string id) => await Invoke(BuiltinIds.MasterShellOpenTerminal, new Dictionary<string, string> { ["transactionId"] = id }, true));
        ms.MapPost("/{id}/cancel", async (string id) => await Invoke(BuiltinIds.MasterShellCancel, new Dictionary<string, string> { ["transactionId"] = id }, true));
        ms.MapPost("/{id}/copy-result", async (string id) => await Invoke(BuiltinIds.MasterShellCopyResult, new Dictionary<string, string> { ["transactionId"] = id }, true));
        ms.MapPost("/{id}/return", async (string id) => await Invoke(BuiltinIds.MasterShellReturnToSource, new Dictionary<string, string> { ["transactionId"] = id }, true));

        // Hardware
        var hw = api.MapGroup("/hardware");
        hw.MapGet("", () => BuildHardware());
        hw.MapPost("/input", async (HardwareInputBody b) => await HardwareInput(b));
        hw.MapPost("/connect", (DeviceBody b) => { Simulator().Connect(ParseKind(b.Kind)); return Results.Ok(); });
        hw.MapPost("/disconnect", (DeviceBody b) => { Simulator().Disconnect(ParseKind(b.Kind)); return Results.Ok(); });
        hw.MapPost("/release", async () => Results.Ok(new { message = await _rt.Recovery.RunAsync("release-hardware", default) }));
        hw.MapPost("/takeover", async () => { var r = await _factory.TakeOverAsync(); return Results.Json(new { ok = r.Ok, message = r.Message, mode = _mode, discovery = r.Discovery }, Json); });
        hw.MapGet("/discovery", () => Results.Json(_factory.Discovery(), Json));
        hw.MapPost("/to-simulator", async () => Results.Ok(new { message = await _factory.BackToSimulatorAsync(), mode = _mode }));
        hw.MapPost("/reconnect", async () => Results.Ok(new { message = await _rt.Recovery.RunAsync("reconnect-hardware", default) }));

        // Completion Catcher
        var cc = api.MapGroup("/completion");
        cc.MapGet("", () => new CompletionDto(_rt.Completion.Items(), _rt.Completion.Sources));
        cc.MapPost("/{id}/ack", async (string id) => { await _rt.Completion.AcknowledgeAsync(id, default); return Results.Ok(); });
        cc.MapPost("/ack-all", async () => { await _rt.Completion.AcknowledgeAllAsync(); return Results.Ok(); });
        cc.MapPost("/{id}/return", async (string id) => await Invoke("catcher.return", new Dictionary<string, string> { ["eventId"] = id }, true));
        cc.MapPost("/ingest", async () => Results.Ok(new { ingested = await _rt.Completion.IngestAllAsync() }));

        // High Templar (state only: no transcript text, summaries or ids)
        var ht = api.MapGroup("/high-templar");
        ht.MapGet("/status", () => Results.Json(HighTemplarStatusDto.From(_rt.HighTemplar.Status, _rt.HighTemplar.Snapshot), Json));
        ht.MapPost("/reconnect", async () => Results.Ok(new { message = await _rt.Recovery.RunAsync("reconnect-high-templar", default) }));

        // Ready Workspace
        var wsg = api.MapGroup("/workspaces");
        wsg.MapGet("", () => _rt.Workspaces.Workspaces.Select(w => new WorkspaceDto(w.WorkspaceId, w.ProjectId, _rt.Profile.Current.FindProject(w.ProjectId)?.Name, w.Items.OrderBy(i => i.Order).ToList(), _rt.Workspaces.LastReport(w.WorkspaceId))).ToList());
        wsg.MapPost("/{id}/open", async (string id) => Results.Json(await _rt.Workspaces.PrepareAsync(id, null, default), Json));
        wsg.MapPost("/{id}/retry", async (string id, RetryBody b) => Results.Json(await _rt.Workspaces.PrepareItemsAsync(id, b.ItemIds ?? Array.Empty<string>(), null, default), Json));

        // Text Forge
        var fg = api.MapGroup("/forge");
        fg.MapGet("", () => new ForgeDto(_rt.Forge.Templates, _rt.Forge.Current, _rt.Forge.Session.Take(20).ToList()));
        fg.MapPost("/transform", async (ForgeBody b) =>
        {
            var args = new Dictionary<string, string> { ["templateId"] = b.TemplateId };
            if (!string.IsNullOrEmpty(b.Text)) args["text"] = b.Text!;
            if (b.Confidential == true) args["confidential"] = "true";
            var r = await Invoke("forge.transform", args, true);
            return r;
        });
        fg.MapPost("/copy", async () => await Invoke("forge.copy", null, true));
        fg.MapPost("/restore-original", async () => await Invoke("forge.restore-original", null, true));

        // History, diagnostics, recovery
        api.MapGet("/history", (int? max) => _rt.HistoryLog.Tail(Math.Clamp(max ?? 100, 1, 500)).Reverse());
        api.MapGet("/events", (int? max) => _rt.EventLog.Tail(Math.Clamp(max ?? 100, 1, 500)).Reverse());
        api.MapGet("/diagnostics", () => new DiagnosticsDto(_rt.Diagnostics.Recent(200), _rt.Recovery.List().Cast<object>().ToList(), _rt.Profile.Current.Issues.Where(i => i.Severity != "info").ToList()));
        api.MapPost("/recovery/{id}", async (string id) => Results.Ok(new { message = await _rt.Recovery.RunAsync(id, default) }));
        api.MapGet("/input/status", () => Results.Json(_input()?.Status ?? new LogiCoolJ.Contracts.Input.InputLayerStatus(
            _rt.Profile.Current.Input != null, false, false, "Input layer is not running in this host.", 0, 0, Array.Empty<string>(), null, null), Json));
        api.MapPost("/input/enabled", (InputEnabledBody b) =>
        {
            var svc = _input() ?? throw new ArgumentException("Input layer is not running in this host.");
            svc.SetEnabled(b.Enabled);
            return Results.Json(svc.Status, Json);
        });
        // Keys & Buttons editor (INPUT_LAYER.md): live controls merged with input.json, whole-profile read/write with backups.
        api.MapGet("/input/controls", async () => Results.Json(await new InputControlsService(ControlInventory ?? new NoInventory()).GetAsync(_rt.Profile.Current.Input), Json));
        api.MapGet("/input/trigger-names", () => Results.Json(VirtualKeys.Names, Json));
        api.MapGet("/input/profile", () => Results.Json(new { exists = Editor.Exists, profile = Editor.Load(), issues = Editor.Validate(Editor.Load()), backups = Editor.Backups().Count }, Json));
        api.MapPut("/input/profile", (LogiCoolJ.Contracts.Input.InputProfile body) =>
        {
            var r = Editor.Save(body);
            return Results.Json(new { saved = r.Saved, issues = r.Issues, backup = r.BackupFile, profile = Editor.Load(), backups = Editor.Backups().Count }, Json);
        });
        api.MapPost("/input/profile/restore", () =>
        {
            var r = Editor.Restore();
            return Results.Json(new { restored = r.Restored, message = r.Message, profile = Editor.Load(), issues = Editor.Validate(Editor.Load()), backups = Editor.Backups().Count }, Json);
        });
        api.MapGet("/app-settings", () => Results.Json(_appSettings?.Current ?? new AppSettings(), Json));
        api.MapPost("/app-settings", (AppSettingsBody b) =>
        {
            var store = _appSettings ?? throw new ArgumentException("App settings are not available in this host.");
            return Results.Json(store.Update(s => s with { CloseToTray = b.CloseToTray ?? s.CloseToTray }), Json);
        });
        api.MapGet("/logitech/closed", () => Results.Json(LogitechStatus?.Invoke() ?? new { available = false, closed = false, problem = (string?)null }, Json));
        // Closing always goes through the owner confirmation dialog on the desktop; the API cannot skip it.
        api.MapPost("/logitech/closed", async (LogitechClosedBody b) =>
        {
            if (b.Closed) { var ok = CloseLogitech != null && await CloseLogitech(); return Results.Json(new { confirmed = ok, status = LogitechStatus?.Invoke() }, Json); }
            if (HandBackLogitech != null) await HandBackLogitech();
            return Results.Json(new { confirmed = true, status = LogitechStatus?.Invoke() }, Json);
        });
        api.MapPost("/shutdown", () => { _shutdown?.Invoke(); return Results.Ok(); });
    }

    // ---------- helpers ----------

    private static bool FixedTimeEquals(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

    private static Task Fail(HttpContext ctx, int status, string code, string message)
    {
        if (ctx.Response.HasStarted) return Task.CompletedTask;
        ctx.Response.StatusCode = status;
        return ctx.Response.WriteAsJsonAsync(new ErrorDto(code, message), Json);
    }

    // ---------- explicit confirmation (never auto-set by the server) ----------

    private sealed record Nonce(string ActionId, DateTimeOffset Expires);
    private readonly Dictionary<string, Nonce> _nonces = new();
    private static readonly TimeSpan NonceLifetime = TimeSpan.FromMinutes(2);

    private (bool Required, bool Typed, string Risk, string Confirmation) ConfirmationFor(string actionId)
    {
        var p = _rt.Profile.Current;
        var action = p.FindAction(actionId); var recipe = action is null ? p.FindRecipe(actionId) : null;
        if (action is null && recipe is null) return (false, false, "read", "none");
        var risk = action?.Risk ?? recipe!.Risk; var conf = action?.Confirmation ?? recipe!.Confirmation;
        var typed = conf == Confirmations.TypedConfirmation;
        return (risk != Risks.Read || conf is Confirmations.Approve or Confirmations.TypedConfirmation, typed, risk, conf);
    }

    private ReviewDto IssueReview(string actionId)
    {
        var (required, typed, risk, conf) = ConfirmationFor(actionId);
        if (!required) return new ReviewDto(actionId, false, false, null, null, risk, conf);
        var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        lock (_nonces)
        {
            foreach (var k in _nonces.Where(kv => kv.Value.Expires < DateTimeOffset.UtcNow).Select(kv => kv.Key).ToList()) _nonces.Remove(k);
            _nonces[nonce] = new Nonce(actionId, DateTimeOffset.UtcNow + NonceLifetime);
        }
        return new ReviewDto(actionId, true, typed, nonce, typed ? actionId : null, risk, conf);
    }

    private bool ConsumeNonce(string? nonce, string actionId)
    {
        if (string.IsNullOrEmpty(nonce)) return false;
        lock (_nonces)
        {
            if (!_nonces.Remove(nonce, out var n)) return false;
            return n.ActionId == actionId && n.Expires > DateTimeOffset.UtcNow;
        }
    }

    private async Task<IResult> InvokeFromDashboard(InvokeBody b)
    {
        var args = b.Arguments is null ? new Dictionary<string, string>() : new Dictionary<string, string>(b.Arguments);
        args.Remove("confirmed"); // a client can never assert its own confirmation
        var (required, typed, _, _) = ConfirmationFor(b.ActionId);
        if (required && ConsumeNonce(b.ConfirmationNonce, b.ActionId)
            && (!typed || string.Equals(b.TypedPhrase?.Trim(), b.ActionId, StringComparison.Ordinal)))
            args["confirmed"] = "true";
        return await Invoke(b.ActionId, args, confirmedByDashboard: false);
    }

    private async Task<IResult> Invoke(string actionId, Dictionary<string, string>? args, bool confirmedByDashboard)
    {
        var a = args is null ? new Dictionary<string, string>() : new Dictionary<string, string>(args);
        if (confirmedByDashboard) a["confirmed"] = "true"; // internal MasterShell/Forge/Catcher endpoints only (built-ins, no consequential binding)
        var r = await _rt.Invoker.InvokeAsync(new InvocationRequest(actionId, InvocationSource.Dashboard, a, null), default);
        return Results.Json(new { result = r, staging = r.TransactionId is null ? null : await TryView(r.TransactionId) }, Json);
    }

    private async Task<StagingViewDto?> TryView(string id)
    {
        var tx = await _rt.Staging.GetAsync(id, default);
        return tx is null ? null : View(tx, true);
    }

    private async Task<IResult> ViewById(string id)
    {
        var tx = await _rt.Staging.GetAsync(id, default) ?? throw new KeyNotFoundException("No such staging.");
        return Results.Json(View(tx, true), Json);
    }

    private StagingViewDto View(StagingTransaction tx, bool includeResult)
    {
        var d = _rt.Privacy.Classify(tx.Command.Text, false, PrivacyRouter.LocalDestination);
        var grant = _rt.Staging.GetGrant(tx.TransactionId);
        var result = includeResult ? _rt.Staging.GetResult(tx.TransactionId) : null;
        bool? verified = tx.Command.ReturnTarget.Window is null ? null : _rt.Context.VerifyReturnTargetAsync(tx.Command.ReturnTarget, default).GetAwaiter().GetResult();
        // The one-line summary is never raw text when the command is sensitive.
        var sensitive = d.Sensitivity is Sensitivity.Secret or Sensitivity.Confidential or Sensitivity.Uncertain;
        var first = sensitive ? "(redacted: sensitive command)" : tx.Command.Text.TrimStart().Split('\n', 2)[0].Trim();
        return new StagingViewDto(tx, grant is not null, grant?.ExpiresAt, result, includeResult && result is not null ? _rt.Staging.GetResultText(tx.TransactionId) : null,
            new PrivacyViewDto(d.Sensitivity.ToString().ToLowerInvariant(), d.Route.ToString().ToLowerInvariant(), d.Findings.Select(f => f.Kind).Distinct().ToList(), d.Reason),
            verified, first.Length > 80 ? first[..80] + "…" : first);
    }

    private async Task<StateDto> BuildState()
    {
        var p = _rt.Profile.Current;
        var health = _rt.Providers.LastHealth();
        var providers = p.Providers.Select(r =>
        {
            var h = health.FirstOrDefault(x => x.ProviderId == r.Id);
            return new ProviderDto(r.Id, r.Name, r.Kind, (h?.Availability ?? ProviderAvailability.Unknown).ToString().ToLowerInvariant(), h?.LastObservedAt, h?.Detail, h?.Source);
        }).ToList();
        var staging = _rt.Staging.List();
        var issues = p.Issues.Where(i => i.Severity != "info").ToList();
        await Task.CompletedTask;
        var lp = HardwareFactory.LogitechProcesses();
        return new StateDto("0.1.0", _mode, lp, (_mode != "direct" || _hardware.Released || !_hardware.Devices.Any(d => d.State == ConnectionState.Claimed)) && lp.Count == 0, _rt.Root.Root, true, "Loopback only. No outbound network calls are made.",
            Devices(), providers,
            new PrivacyStateDto(p.Privacy.OutboundEnabled, "local", p.Privacy.ConfidentialPatterns.Count,
                p.Privacy.OutboundEnabled ? "An outbound route is enabled; every send needs your review." : "No outbound AI route is enabled. Text stays on this machine."),
            new CountsDto(p.Actions.Count, p.Recipes.Count, p.Bindings.Count, p.Routines.Count, p.Projects.Count, p.Providers.Count),
            new ProfileStateDto(issues.Count(i => i.Severity == "error"), issues.Count(i => i.Severity == "warning"), p.LoadedAt, issues),
            staging.Count(t => t.State is StagingState.Staged or StagingState.Approved or StagingState.Running),
            staging.Count(t => t.State == StagingState.Staged),
            _rt.Projection.CurrentView.ViewId, _rt.Projection.ViewStack)
        {
            DataRootInfo = LogiCoolJ.Runtime.Diagnostics.DataRootDiagnostics.Describe(_rt.Root, _rt.Completion.InboxRoots()),
            HardwareReleased = _hardware.Released,
        };
    }

    private IReadOnlyList<DeviceDto> Devices() => _rt.Hardware.Devices.Select(d =>
        new DeviceDto(d.Identity.DeviceId, d.Identity.Kind.ToString().ToLowerInvariant(), d.Identity.DisplayName, d.State.ToString().ToLowerInvariant(), d.BatteryPercent, d.Charging, d.Detail, d.ObservedAt)).ToList();

    private sealed class NoInventory : LogiCoolJ.Hardware.Adapters.IControlInventory
    {
        public Task<IReadOnlyList<LogiCoolJ.Hardware.Adapters.DeviceControls>> ReadAsync(IReadOnlyCollection<ushort> productIds, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<LogiCoolJ.Hardware.Adapters.DeviceControls>>(Array.Empty<LogiCoolJ.Hardware.Adapters.DeviceControls>());
    }

    private LibraryDto BuildLibrary()
    {
        var p = _rt.Profile.Current;
        return new LibraryDto(p.Actions, p.Recipes, p.Bindings,
            p.Routines.Select(r => new AllowlistedRoutineDto(r.Id, r.Name, r.Shell, Path.GetFileName(r.ScriptPath), r.ScriptSha256.Length >= 12 ? r.ScriptSha256[..12] : r.ScriptSha256, r.Parameters, r.TimeoutSeconds)).ToList(),
            p.Hardware, BuiltinIds.Navigation);
    }

    private IResult SetSlot(SlotBody b)
    {
        var hw = _rt.Profile.Current.Hardware;
        var view = hw.Views.FirstOrDefault(v => v.ViewId == b.ViewId) ?? throw new KeyNotFoundException($"View '{b.ViewId}' does not exist.");
        if (b.TileIndex is < 0 or > 8) throw new ArgumentException("tileIndex must be 0-8.");
        if (b.ActionId is not null && !b.ActionId.StartsWith("nav.") && _rt.Profile.Current.FindAction(b.ActionId) is null && _rt.Profile.Current.FindRecipe(b.ActionId) is null && !BuiltinIds.All.Contains(b.ActionId))
            throw new ArgumentException($"Unknown action '{b.ActionId}'.");
        var role = Enum.TryParse<SlotRole>(b.Role, true, out var r) ? r : (b.ActionId is null ? SlotRole.Empty : SlotRole.Pinned);
        var slots = view.Slots.Select(s => s.TileIndex == b.TileIndex
            ? new SlotAssignment(s.TileIndex, b.ActionId is null && role != SlotRole.Suggestion ? SlotRole.Empty : role, b.ActionId, b.Label, b.Icon, LiveState.Idle, null)
            : s).ToList();
        var views = hw.Views.Select(v => v.ViewId == b.ViewId ? v with { Slots = slots } : v).ToList();
        _rt.Profile.SaveHardware(hw with { Views = views });
        return Results.Json(_rt.Profile.Current.Hardware, Json);
    }

    private HardwareDto BuildHardware()
    {
        var pv = _rt.Projection.RenderPreview();
        var tiles = pv.Tiles.Select(t => new HardwareTileDto(t.Index, t.Slot.ActionId, t.Slot.Label, t.Slot.Icon, t.Slot.Role.ToString().ToLowerInvariant(),
            t.Slot.State.ToString().ToLowerInvariant(), t.Slot.Badge, Convert.ToBase64String(PngEncoder.Encode(t.Image)))).ToList();
        return new HardwareDto(_mode, Devices(), pv.ViewId, pv.Title, pv.Stack, pv.SelectedTile, pv.Scope.ToString().ToLowerInvariant(), pv.TileWidth, pv.TileHeight, tiles, _hardware.Simulator is not null);
    }

    private IHardwareSimulator Simulator() => _hardware.Simulator ?? throw new ArgumentException("Simulator controls are only available in simulator mode.");

    private static DeviceKind ParseKind(string s) => Enum.TryParse<DeviceKind>(s, true, out var k) ? k : throw new ArgumentException("kind must be keypad or dialpad.");

    private async Task<IResult> HardwareInput(HardwareInputBody b)
    {
        var kind = ParseKind(b.Device);
        var dev = _rt.Hardware.Devices.FirstOrDefault(d => d.Identity.Kind == kind && d.State == ConnectionState.Claimed)
            ?? throw new ArgumentException($"The {kind} is not connected.");
        if (!Enum.TryParse<ControlKind>(b.ControlKind, true, out var ck)) throw new ArgumentException("Unknown control kind.");
        var control = new ControlId(ck, b.Index);
        if (_hardware.Simulator is { } sim)
        {
            var id = dev.Identity.DeviceId;
            switch (b.Gesture.ToLowerInvariant())
            {
                case "tap": sim.Press(id, control); sim.Release(id, control); break;
                case "hold": sim.Press(id, control); sim.AdvanceTime(TimeSpan.FromMilliseconds(700)); sim.Release(id, control); break;
                case "rotate": sim.Rotate(id, control, b.Delta ?? 1); break;
                default: throw new ArgumentException("gesture must be tap, hold or rotate.");
            }
        }
        else
        {
            // Direct mode: route a synthetic gesture straight to the projection (the same path a real press takes).
            var now = System.Diagnostics.Stopwatch.GetTimestamp();
            var g = b.Gesture.ToLowerInvariant() switch
            {
                "tap" => new GestureEvent(dev.Identity.DeviceId, GestureKind.Tap, new[] { control }, 0, TimeSpan.Zero, null, now, 0),
                "hold" => new GestureEvent(dev.Identity.DeviceId, GestureKind.HoldStart, new[] { control }, 0, TimeSpan.Zero, null, now, 0),
                "rotate" => new GestureEvent(dev.Identity.DeviceId, GestureKind.Rotate, new[] { control }, b.Delta ?? 1, TimeSpan.Zero, null, now, 0),
                _ => throw new ArgumentException("gesture must be tap, hold or rotate."),
            };
            await _rt.Projection.HandleGestureAsync(g);
        }
        await _rt.Projection.WhenIdleAsync();
        return Results.Json(BuildHardware(), Json);
    }
}
