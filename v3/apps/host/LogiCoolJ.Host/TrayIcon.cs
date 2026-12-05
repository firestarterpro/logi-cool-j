using System.Drawing;
using System.Windows.Forms;

namespace LogiCoolJ.Host;

/// <summary>Tray icon: Open Dashboard, Hand back to Logitech (release devices), Reconnect devices, Quit.</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly NotifyIcon _icon;
    private readonly Icon _drawn;
    private readonly ToolStripMenuItem? _inputItem;
    private readonly ContextMenuStrip _menu;
    private ToolStripMenuItem? _trayItem;
    private ToolStripMenuItem? _closedItem;

    public TrayIcon(Action open, Action handBack, Action reconnect, Func<Task> takeOver, Action quit, Action<bool>? toggleInput = null, Action<bool>? toggleCloseToTray = null, Action? closeLogitech = null)
    {
        // Same icon as the exe and Start menu shortcut (Assets\logicoolj.ico); fall back to a drawn one.
        _drawn = LoadAppIcon() ?? DrawFallback();
        var menu = _menu = new ContextMenuStrip();
        menu.Items.Add("Open Dashboard", null, (_, _) => open());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Take over from Logitech (close Options+ first)", null, async (_, _) => await takeOver());
        if (closeLogitech != null)
        {
            _closedItem = new ToolStripMenuItem("Close Logitech and keep it closed…");
            _closedItem.Click += (_, _) => closeLogitech();
            menu.Items.Add(_closedItem);
        }
        menu.Items.Add("Hand back to Logitech", null, (_, _) => handBack());
        menu.Items.Add("Reconnect devices", null, (_, _) => reconnect());
        menu.Items.Add(new ToolStripSeparator());
        if (toggleInput != null)
        {
            _inputItem = new ToolStripMenuItem("Keyboard/mouse layer: on") { CheckOnClick = false, Enabled = false };
            _inputItem.Click += (_, _) => toggleInput(!_inputItem.Checked);
            menu.Items.Add(_inputItem);
            menu.Items.Add(new ToolStripSeparator());
        }
        if (toggleCloseToTray != null)
        {
            _trayItem = new ToolStripMenuItem("Close to tray (ask when closing)") { CheckOnClick = false };
            _trayItem.Click += (_, _) => toggleCloseToTray(!_trayItem.Checked);
            menu.Items.Add(_trayItem);
        }
        menu.Items.Add("Quit", null, (_, _) => quit());
        _icon = new NotifyIcon { Icon = _drawn, Text = "Logi Cool J", Visible = true, ContextMenuStrip = menu };
        _icon.DoubleClick += (_, _) => open();
    }

    /// <summary>Reflects the layer state. Safe from any thread.</summary>
    public void SetInputState(bool available, bool on, string? note)
    {
        if (_inputItem == null) return;
        void Apply()
        {
            _inputItem.Enabled = available;
            _inputItem.Checked = on;
            _inputItem.Text = available ? "Keyboard/mouse layer: " + (on ? "on" : "off") : "Keyboard/mouse layer: unavailable";
            _inputItem.ToolTipText = note ?? "";
        }
        if (_menu.IsHandleCreated && _menu.InvokeRequired) _menu.BeginInvoke(Apply); else Apply();
    }

    /// <summary>Reflects the Close to tray setting. Safe from any thread.</summary>
    public void SetCloseToTray(bool on)
    {
        if (_trayItem == null) return;
        void Apply() => _trayItem.Checked = on;
        if (_menu.IsHandleCreated && _menu.InvokeRequired) _menu.BeginInvoke(Apply); else Apply();
    }

    private static Icon? LoadAppIcon()
    {
        try { return Environment.ProcessPath is { } exe ? Icon.ExtractAssociatedIcon(exe) : null; } catch { return null; }
    }

    private static Icon DrawFallback()
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            using var bg = new SolidBrush(Color.FromArgb(24, 72, 132));
            g.FillRectangle(bg, 2, 2, 28, 28);
            using var fg = new SolidBrush(Color.White);
            for (var r = 0; r < 3; r++) for (var c = 0; c < 3; c++) g.FillRectangle(fg, 6 + c * 8, 6 + r * 8, 6, 6);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }

    /// <summary>Shows whether Logitech is being kept closed. Safe from any thread.</summary>
    public void SetLogitechClosed(bool closed)
    {
        if (_closedItem == null) return;
        void Apply() { _closedItem.Checked = closed; _closedItem.Enabled = !closed; _closedItem.Text = closed ? "Logitech closed (Hand back to restore)" : "Close Logitech and keep it closed…"; }
        if (_menu.IsHandleCreated && _menu.InvokeRequired) _menu.BeginInvoke(Apply); else Apply();
    }

    public void Dispose() { _icon.Visible = false; _icon.Dispose(); _drawn.Dispose(); }
}
