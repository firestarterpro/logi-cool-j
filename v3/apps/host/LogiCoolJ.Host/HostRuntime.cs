using System.Security.Cryptography;
using LogiCoolJ.Host.Api;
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
    public TaskCompletionSource ShutdownRequested { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private HostRuntime(LogiRuntime rt, WebApplication app, string token, int port, SwitchableHardware hw, HardwareFactory factory, bool served)
    { Runtime = rt; App = app; Token = token; Port = port; Hardware = hw; Factory = factory; DashboardServedByKestrel = served; }

    public static async Task<HostRuntime> StartAsync(HostOptions opts, DataRoot root)
    {
        var startupLog = new List<string>();
        var factory = new HardwareFactory(m => { lock (startupLog) startupLog.Add(m); });
        var hw = await factory.CreateAsync(opts.Hardware);
        var rt = new LogiRuntime(new RuntimeOptions { DataRoot = root, Hardware = hw, StartHardware = !factory.StartedAlready });
        await rt.StartAsync();
        lock (startupLog)
            foreach (var m in startupLog)
                rt.Diagnostics.Record(LogiCoolJ.Contracts.Runtime.DiagnosticLevel.Info, "hardware", m.Contains("explicit --direct") ? "hardware.explicit-direct" : "hardware.note", m);
        var rootInfo = LogiCoolJ.Runtime.Diagnostics.DataRootDiagnostics.Describe(root);
        rt.Diagnostics.Record(rootInfo.Warning is null ? LogiCoolJ.Contracts.Runtime.DiagnosticLevel.Info : LogiCoolJ.Contracts.Runtime.DiagnosticLevel.Warning,
            "storage", rootInfo.Virtualized ? "storage.virtualized" : "storage.data-root", rootInfo.Warning ?? $"Data root: {rootInfo.Root}");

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
        var api = new DashboardApi(rt, token, hw, factory, () => self?.ShutdownRequested.TrySetResult());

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
        self = new HostRuntime(rt, app, token, port, hw, factory, serve);
        return self;
    }

    public async ValueTask DisposeAsync()
    {
        try { await App.StopAsync(TimeSpan.FromSeconds(3)); } catch { }
        await Runtime.DisposeAsync(); // releases device handles so Options+ can reclaim them
        await App.DisposeAsync();
    }
}
