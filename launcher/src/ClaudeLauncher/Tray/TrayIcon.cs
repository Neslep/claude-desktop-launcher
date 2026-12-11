using ClaudeLauncher.Core.Logging;
using Forms = System.Windows.Forms;

namespace ClaudeLauncher.Tray;

/// <summary>System-tray icon (spec 7.6): Mở launcher · each profile · Đồng bộ · Thoát.
/// The menu is rebuilt on every open so running state and the identity mask are current.</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly MainWindow _window;
    private readonly Forms.NotifyIcon _icon;
    private readonly Forms.ContextMenuStrip _menu = new();

    public TrayIcon(MainWindow window)
    {
        _window = window;
        _icon = new Forms.NotifyIcon
        {
            Icon = LoadIcon(),
            Text = "Claude Launcher",
            ContextMenuStrip = _menu,
        };
        _menu.Opening += (_, _) => Rebuild();
        _icon.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) _window.ShowFromTray(); };
        Rebuild();
        _icon.Visible = true;
    }

    private void Rebuild()
    {
        _menu.Items.Clear();
        _menu.Renderer = new Forms.ToolStripProfessionalRenderer(new FlatMenuColors(ThemeManager.IsDark)) { RoundedEdges = false };
        _menu.ForeColor = ThemeManager.IsDark ? System.Drawing.Color.FromArgb(0xE8, 0xE8, 0xE8) : System.Drawing.Color.FromArgb(0x1F, 0x1F, 0x1F);
        var open = new Forms.ToolStripMenuItem("Mở launcher", null, (_, _) => _window.ShowFromTray());
        open.Font = new System.Drawing.Font(open.Font, System.Drawing.FontStyle.Bold);
        _menu.Items.Add(open);
        _menu.Items.Add(new Forms.ToolStripSeparator());
        foreach (var row in _window.Rows.ToList())
        {
            // MenuLabel carries the email only through IdentityMask (spec 7.3c).
            var item = new Forms.ToolStripMenuItem(row.MenuLabel, null, (_, _) => _window.Launch(row))
            {
                ToolTipText = !_window.CanLaunch ? "Đang đồng bộ" : row.IsRunning ? $"Chuyển tới {row.Name}" : $"Mở {row.Name}",
                Enabled = _window.CanLaunch, // never start Claude during a sync
            };
            _menu.Items.Add(item);
        }
        if (_window.Rows.Count > 0) _menu.Items.Add(new Forms.ToolStripSeparator());
        _menu.Items.Add(new Forms.ToolStripMenuItem("Đồng bộ…", null, (_, _) => _ = _window.OpenSyncAsync()));
        _menu.Items.Add(new Forms.ToolStripSeparator());
        _menu.Items.Add(new Forms.ToolStripMenuItem("Thoát", null, (_, _) => _window.ExitApp()));
    }

    public void ShowHint(string text)
    {
        try { _icon.ShowBalloonTip(4000, "Claude Launcher", text, Forms.ToolTipIcon.None); }
        catch { }
    }

    private static System.Drawing.Icon LoadIcon()
    {
        try
        {
            var res = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/launcher.ico"));
            if (res is not null)
                using (var s = res.Stream)
                    return new System.Drawing.Icon(s, Forms.SystemInformation.SmallIconSize);
        }
        catch (Exception ex) { Log.Write($"tray icon load failed: {ex.GetType().Name}"); }
        return System.Drawing.SystemIcons.Application;
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        _menu.Dispose();
    }
}

/// <summary>Flat menu colours from the global constraints (dark: fill #2A2A2A, border #3B3B3B, hover #3B3B3B;
/// light mirrors it). WinForms menus cannot have rounded corners.</summary>
internal sealed class FlatMenuColors : Forms.ProfessionalColorTable
{
    private readonly System.Drawing.Color _fill, _border, _hover;
    public FlatMenuColors(bool dark)
    {
        UseSystemColors = false;
        _fill = dark ? System.Drawing.Color.FromArgb(0x2A, 0x2A, 0x2A) : System.Drawing.Color.FromArgb(0xFF, 0xFF, 0xFF);
        _border = dark ? System.Drawing.Color.FromArgb(0x3B, 0x3B, 0x3B) : System.Drawing.Color.FromArgb(0xE5, 0xE5, 0xE5);
        _hover = dark ? System.Drawing.Color.FromArgb(0x3B, 0x3B, 0x3B) : System.Drawing.Color.FromArgb(0xF0, 0xF0, 0xF0);
    }
    public override System.Drawing.Color ToolStripDropDownBackground => _fill;
    public override System.Drawing.Color ImageMarginGradientBegin => _fill;
    public override System.Drawing.Color ImageMarginGradientMiddle => _fill;
    public override System.Drawing.Color ImageMarginGradientEnd => _fill;
    public override System.Drawing.Color MenuBorder => _border;
    public override System.Drawing.Color MenuItemBorder => _hover;
    public override System.Drawing.Color MenuItemSelected => _hover;
    public override System.Drawing.Color MenuItemSelectedGradientBegin => _hover;
    public override System.Drawing.Color MenuItemSelectedGradientEnd => _hover;
    public override System.Drawing.Color SeparatorDark => _border;
    public override System.Drawing.Color SeparatorLight => _fill;
}
