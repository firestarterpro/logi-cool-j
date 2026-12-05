using System.Security.Cryptography;
using System.Text;
using System.Windows;
using LogiCoolJ.Runtime.Storage;

namespace LogiCoolJ.Host;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var importAt = Array.IndexOf(args, "--import-profile");
        if (importAt >= 0) return ImportProfile(args.Skip(importAt + 1).ToArray());
        var opts = HostOptions.Parse(args);
        var root = new DataRoot();
        root.EnsureCreated();

        // Single instance per data root. A second launch asks the first to show itself and exits.
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root.Root.ToLowerInvariant())))[..12];
        using var mutex = new Mutex(true, $"Local\\LogiCoolJ.Host.{key}", out var first);
        using var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, $"Local\\LogiCoolJ.Host.Show.{key}");
        if (!first)
        {
            if (!opts.Headless) showEvent.Set();
            return 0;
        }

        var host = HostRuntime.StartAsync(opts, root).GetAwaiter().GetResult();
        try
        {
            WriteApiInfo(opts, host);
            if (opts.Headless)
            {
                Console.Out.WriteLine($"LOGICOOLJ_READY {host.BaseUrl} mode={host.HardwareMode}");
                Console.Out.Flush();
                Console.CancelKeyPress += (_, e) => { e.Cancel = true; host.ShutdownRequested.TrySetResult(); };
                host.ShutdownRequested.Task.GetAwaiter().GetResult();
                return 0;
            }
            return RunWindowed(host, opts, showEvent);
        }
        finally
        {
            host.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    /// <summary>Optional --api-info-file: lets the owner's desk-session runner (v3/tools/desk-session) reach the loopback API of a windowed host. Best effort; a failure never stops the host.</summary>
    private static void WriteApiInfo(HostOptions opts, HostRuntime host)
    {
        if (string.IsNullOrWhiteSpace(opts.ApiInfoFile)) return;
        try
        {
            var json = System.Text.Json.JsonSerializer.Serialize(new { baseUrl = host.BaseUrl, token = host.Token, pid = Environment.ProcessId, mode = host.HardwareMode });
            File.WriteAllText(opts.ApiInfoFile, json);
        }
        catch { }
    }

    /// <summary>--import-profile [census-actions.json|-] [census-recipes.json|-] [keys.yaml|-]: writes library candidates and bindings.proposed.json into the data root profile.</summary>
    private static int ImportProfile(string[] a)
    {
        string? P(int i) => i < a.Length && a[i] != "-" && !a[i].StartsWith("--") ? a[i] : null;
        var root = new DataRoot();
        var report = LogiCoolJ.Runtime.Profile.ProfileImporter.Import(root, P(0), P(1), P(2));
        Console.Out.WriteLine($"Imported into {root.Profile}: {report.CensusActions} census actions, {report.CensusRecipes} recipes, {report.V2Buttons} v2 buttons; {report.Unresolved.Count} unresolved; {report.ProposedBindingActionIds.Count} proposed bindings (bindings.proposed.json). No bindings or tiles were created.");
        return 0;
    }

    private static int RunWindowed(HostRuntime host, HostOptions opts, EventWaitHandle showEvent)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var window = new DashboardWindow(host, opts.ResolveDashboardDir());
        using var tray = new TrayIcon(
            open: () => window.ShowAndActivate(),
            handBack: () => { _ = host.Runtime.ReleaseHardwareAsync(); _ = host.HandBackLogitechAsync(); },
            reconnect: () => _ = host.Runtime.Recovery.RunAsync("reconnect-hardware", default),
            takeOver: async () => { var r = await host.Factory.TakeOverAsync(); var (ok, msg) = (r.Ok, r.Message); System.Windows.MessageBox.Show(msg, "Logi Cool J", System.Windows.MessageBoxButton.OK, ok ? System.Windows.MessageBoxImage.Information : System.Windows.MessageBoxImage.Warning); },
            quit: () => { window.Quitting = true; app.Dispatcher.Invoke(() => { window.Close(); app.Shutdown(); }); },
            toggleInput: on => host.InputLayer?.SetEnabled(on),
            toggleCloseToTray: on => host.AppSettings.Update(s => s with { CloseToTray = on }),
            closeLogitech: () => _ = host.CloseLogitechAsync());
        host.ConfirmCloseLogitech = () => app.Dispatcher.InvokeAsync(() =>
            System.Windows.MessageBox.Show(HostRuntime.CloseLogitechConfirmation, "Close Logitech?",
                System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Warning, System.Windows.MessageBoxResult.No) == System.Windows.MessageBoxResult.Yes).Task;
        if (host.LogitechClosed != null)
        {
            tray.SetLogitechClosed(host.LogitechClosed.Active);
            host.LogitechClosed.Changed += () => tray.SetLogitechClosed(host.LogitechClosed.Active);
        }
        window.CloseToTray = () => host.AppSettings.Current.CloseToTray;
        window.QuitRequested = () => { window.Quitting = true; window.Close(); app.Shutdown(); };
        tray.SetCloseToTray(host.AppSettings.Current.CloseToTray);
        host.AppSettings.Changed += s => tray.SetCloseToTray(s.CloseToTray);

        host.StartInputLayer();
        void SyncInput()
        {
            var st = host.InputLayer!.Status;
            tray.SetInputState(st.Running, st.Enabled, st.DisabledReason);
        }
        host.InputLayer!.StatusChanged += () => app.Dispatcher.BeginInvoke(SyncInput);
        SyncInput();

        host.Runtime.Projection.DashboardRequested += (_, _) => app.Dispatcher.BeginInvoke(window.ShowWithoutActivation);
        host.Runtime.Projection.ReviewRequested += (_, _) => app.Dispatcher.BeginInvoke(window.ShowWithoutActivation);
        host.ShutdownRequested.Task.ContinueWith(_ => app.Dispatcher.BeginInvoke(() => { window.Quitting = true; window.Close(); app.Shutdown(); }));

        var waiter = new Thread(() =>
        {
            while (true)
            {
                showEvent.WaitOne();
                app.Dispatcher.BeginInvoke(window.ShowAndActivate);
            }
        }) { IsBackground = true };
        waiter.Start();

        window.Show();
        return app.Run();
    }
}
