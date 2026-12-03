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

    private static int RunWindowed(HostRuntime host, HostOptions opts, EventWaitHandle showEvent)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var window = new DashboardWindow(host, opts.ResolveDashboardDir());
        using var tray = new TrayIcon(
            open: () => window.ShowAndActivate(),
            handBack: () => _ = host.Runtime.ReleaseHardwareAsync(),
            reconnect: () => _ = host.Runtime.Recovery.RunAsync("reconnect-hardware", default),
            quit: () => { window.Quitting = true; app.Dispatcher.Invoke(() => { window.Close(); app.Shutdown(); }); });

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
