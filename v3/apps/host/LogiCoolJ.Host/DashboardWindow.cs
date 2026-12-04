using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace LogiCoolJ.Host;

/// <summary>
/// One window; the whole client area is a single WebView2 (lock D3). No WPF element overlaps it (airspace), so all chrome
/// lives in the web page. Closing quits, unless the owner turned on "Close to tray" (then it asks).
/// </summary>
public sealed class DashboardWindow : Window
{
    private const string VirtualHost = "dashboard.logicoolj.local";
    private readonly HostRuntime _host;
    private readonly string _dashboardDir;
    private readonly WebView2 _web = new();
    public bool Quitting { get; set; }
    /// <summary>Reads the "Close to tray" setting.</summary>
    public Func<bool> CloseToTray { get; set; } = () => false;
    /// <summary>Quits the whole app (same path as the tray's Quit).</summary>
    public Action? QuitRequested { get; set; }

    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int cmd);

    public DashboardWindow(HostRuntime host, string dashboardDir)
    {
        _host = host; _dashboardDir = dashboardDir;
        Title = "Logi Cool J";
        Width = 1320; Height = 840; MinWidth = 720; MinHeight = 520;
        Content = _web; // the only child
        _web.CreationProperties = new CoreWebView2CreationProperties
        {
            UserDataFolder = Path.Combine(host.Runtime.Root.Cache, "webview2"),
            AdditionalBrowserArguments = Environment.GetEnvironmentVariable("LOGICOOLJ_WEBVIEW_ARGS"),
        };
        Loaded += async (_, _) => await InitAsync();
    }

    private async Task InitAsync()
    {
        try
        {
            await _web.EnsureCoreWebView2Async();
            var core = _web.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = true;
            core.Settings.IsStatusBarEnabled = false;
            core.SetVirtualHostNameToFolderMapping(VirtualHost, _dashboardDir, CoreWebView2HostResourceAccessKind.Allow);
            // Per-launch token and API address, injected before any page script runs.
            await core.AddScriptToExecuteOnDocumentCreatedAsync($"window.__LOGICOOLJ__ = {{ api: '{_host.BaseUrl}', token: '{_host.Token}' }};");
            core.NavigationStarting += (_, e) =>
            {
                if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var u) || !string.Equals(u.Host, VirtualHost, StringComparison.OrdinalIgnoreCase)) e.Cancel = true;
            };
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.DownloadStarting += (_, e) => e.Cancel = true;
            core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            core.Navigate($"https://{VirtualHost}/index.html");
        }
        catch (Exception ex)
        {
            // WebView2 runtime missing or failed: say so in the (single) content slot instead of overlaying anything.
            Content = new System.Windows.Controls.TextBlock
            {
                Text = "The Dashboard could not start WebView2 (" + ex.GetType().Name + ").\nInstall the Evergreen WebView2 Runtime, or open " + _host.BaseUrl + " with the token from a headless launch.",
                Margin = new Thickness(24), TextWrapping = TextWrapping.Wrap,
            };
        }
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (Quitting) { base.OnClosing(e); return; }
        e.Cancel = true;
        if (!CloseToTray()) { Dispatcher.BeginInvoke(() => QuitRequested?.Invoke()); return; }
        var answer = MessageBox.Show(this,
            "Keep Logi Cool J running in the tray?" + Environment.NewLine + Environment.NewLine +
            "Yes: hide the window, keep running in the tray." + Environment.NewLine + "No: quit Logi Cool J." + Environment.NewLine + Environment.NewLine +
            "(Turn this question off in Settings > Close to tray.)",
            "Logi Cool J", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Yes);
        if (answer == MessageBoxResult.Yes) Hide();
        else if (answer == MessageBoxResult.No) Dispatcher.BeginInvoke(() => QuitRequested?.Invoke());
    }

    /// <summary>Deliberate owner action (tray, relaunch): show and focus.</summary>
    public void ShowAndActivate()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    /// <summary>Hardware-triggered: reveal the window without taking keyboard focus.</summary>
    public void ShowWithoutActivation()
    {
        if (!IsVisible) { ShowActivated = false; Show(); }
        var h = new WindowInteropHelper(this).Handle;
        if (h != IntPtr.Zero && WindowState == WindowState.Minimized) ShowWindow(h, 4 /* SW_SHOWNOACTIVATE */);
    }
}
