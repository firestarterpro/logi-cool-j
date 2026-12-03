using System.Drawing;
using System.Windows.Forms;

namespace LogiCoolJ.Host;

/// <summary>Tray icon: Open Dashboard, Hand back to Logitech (release devices), Reconnect devices, Quit.</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly NotifyIcon _icon;
    private readonly Icon _drawn;

    public TrayIcon(Action open, Action handBack, Action reconnect, Func<Task> takeOver, Action quit)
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
        _drawn = Icon.FromHandle(bmp.GetHicon());
        var menu = new ContextMenuStrip();
        menu.Items.Add("Open Dashboard", null, (_, _) => open());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Take over from Logitech (close Options+ first)", null, async (_, _) => await takeOver());
        menu.Items.Add("Hand back to Logitech", null, (_, _) => handBack());
        menu.Items.Add("Reconnect devices", null, (_, _) => reconnect());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Quit", null, (_, _) => quit());
        _icon = new NotifyIcon { Icon = _drawn, Text = "Logi Cool J", Visible = true, ContextMenuStrip = menu };
        _icon.DoubleClick += (_, _) => open();
    }

    public void Dispose() { _icon.Visible = false; _icon.Dispose(); _drawn.Dispose(); }
}
