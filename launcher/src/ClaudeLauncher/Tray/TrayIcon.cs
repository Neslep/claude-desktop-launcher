using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using ClaudeLauncher.Core.Logging;
using Forms = System.Windows.Forms;

namespace ClaudeLauncher.Tray;

/// <summary>System-tray icon (spec 7.6): Mở launcher · each profile · Đồng bộ · Thoát.
/// The menu is a WPF ContextMenu styled like Claude's dropdowns (fill, 1px border, radius 10, item hover radius 6,
/// Anthropic Sans via <c>UiFont</c>); it is rebuilt on every open so running state and the identity mask are current.</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly MainWindow _window;
    private readonly Forms.NotifyIcon _icon;
    private ContextMenu? _menu;
    private int _iconSize;

    public TrayIcon(MainWindow window)
    {
        _window = window;
        _iconSize = Native.TrayIconSize();
        _icon = new Forms.NotifyIcon { Icon = LoadIcon(_iconSize), Text = "Claude Launcher" };
        _icon.MouseUp += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Right) ShowMenu();
            else if (e.Button == Forms.MouseButtons.Left) _window.ShowFromTray();
        };
        _icon.Visible = true;
    }

    // ───────────────────────── menu ─────────────────────────

    /// <summary>Hidden window owned by this thread. Making it the foreground window before the menu opens gives the UI
    /// thread the foreground (WPF popups are no-activate windows), so mouse capture sees clicks elsewhere and the menu
    /// closes on click-away (the classic tray-menu SetForegroundWindow fix).</summary>
    private HwndSource? _sink;

    private void ShowMenu()
    {
        if (_menu is { IsOpen: true }) { _menu.IsOpen = false; return; }
        try
        {
            if (_sink is null)
            {
                _sink = new HwndSource(new HwndSourceParameters("ClaudeLauncherTraySink") { Width = 0, Height = 0, WindowStyle = unchecked((int)0x80000000) });
                _sink.AddHook(SinkHook);
            }
            Native.BringToForeground(_sink.Handle);
            var cursor = Native.CursorPos();
            var scale = Native.ScaleAt(cursor);
            var menu = Build();
            menu.PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) { menu.IsOpen = false; e.Handled = true; } };
            menu.Placement = PlacementMode.AbsolutePoint;
            menu.HorizontalOffset = cursor.X / scale;
            menu.VerticalOffset = cursor.Y / scale;
            menu.Opened += (_, _) => { Log.Write("tray menu opened"); OnOpened(menu, cursor); };
            menu.Closed += (_, _) => { Log.Write("tray menu closed"); if (ReferenceEquals(_menu, menu)) _menu = null; };
            _menu = menu;
            menu.IsOpen = true;
        }
        catch (Exception ex) { Log.Write($"tray menu failed: {ex.GetType().Name}"); }
    }

    /// <summary>Esc while the hidden sink (not the menu) has keyboard focus still closes the menu.</summary>
    private nint SinkHook(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        const int WM_KEYDOWN = 0x0100, VK_ESCAPE = 0x1B;
        if (msg == WM_KEYDOWN && wParam == VK_ESCAPE && _menu is { IsOpen: true }) { _menu.IsOpen = false; handled = true; }
        return 0;
    }

    /// <summary>Places the menu like a native tray menu (bottom-left corner at the cursor, flipped to stay inside the
    /// work area) in physical pixels — independent of which monitor's DPI WPF used for the offsets — and takes the
    /// foreground so a click anywhere else closes it (the classic SetForegroundWindow tray-menu fix).</summary>
    private static void OnOpened(ContextMenu menu, Native.POINT cursor)
    {
        if (PresentationSource.FromVisual(menu) is not HwndSource src) return;
        var hwnd = src.Handle;
        if (Native.WindowRect(hwnd) is { } r && Native.WorkAreaAt(cursor) is { } wa)
        {
            double x = cursor.X, y = cursor.Y - r.Height;
            if (x + r.Width > wa.Right) x = cursor.X - r.Width;
            if (y < wa.Top) y = cursor.Y;
            x = Math.Max(wa.Left, Math.Min(x, wa.Right - r.Width));
            y = Math.Max(wa.Top, Math.Min(y, wa.Bottom - r.Height));
            Native.MoveWindow(hwnd, (int)x, (int)y);
        }
        // No SetForegroundWindow on the popup itself: it takes capture away from the open ContextMenu, which then
        // closes immediately (the menu flashed and vanished). The hidden sink already holds the foreground.
        // keyboard: arrows move from the first enabled item, Enter runs it, Esc closes
        if (menu.Items.OfType<MenuItem>().FirstOrDefault(i => i.IsEnabled) is { } first) first.Focus();
        else menu.Focus();
    }

    private ContextMenu Build()
    {
        var app = System.Windows.Application.Current;
        var menu = new ContextMenu { Style = (Style)app.FindResource("TrayMenu") };

        var open = Item("Mở launcher", _window.ShowFromTray);
        open.FontWeight = FontWeights.SemiBold;
        menu.Items.Add(open);
        menu.Items.Add(Separator());
        foreach (var row in _window.Rows.ToList())
        {
            // MenuLabel carries the email only through IdentityMask (spec 7.3c).
            var item = Item(row.MenuLabel, () => _window.Launch(row));
            item.ToolTip = !_window.CanLaunch ? "Đang đồng bộ" : row.IsRunning ? $"Chuyển tới {row.Name}" : $"Mở {row.Name}";
            item.IsEnabled = _window.CanLaunch; // never start Claude during a sync
            menu.Items.Add(item);
        }
        if (_window.Rows.Count > 0) menu.Items.Add(Separator());
        menu.Items.Add(Item("Đồng bộ…", () => _ = _window.OpenSyncAsync()));
        menu.Items.Add(Separator());
        menu.Items.Add(Item("Thoát", _window.ExitApp));
        return menu;
    }

    private static MenuItem Item(string text, Action action)
    {
        var app = System.Windows.Application.Current;
        // Header as a TextBlock so underscores in names are not taken as access keys.
        var mi = new MenuItem { Header = new TextBlock { Text = text }, Style = (Style)app.FindResource("TrayMenuItem") };
        // Run after the menu has closed (e.g. "Thoát" disposes this tray icon).
        mi.Click += (_, _) => app.Dispatcher.BeginInvoke(action);
        return mi;
    }

    private static Separator Separator() =>
        new() { Style = (Style)System.Windows.Application.Current.FindResource("TrayMenuSeparator") };

    // ───────────────────────── icon ─────────────────────────

    /// <summary>Re-picks the icon frame from the multi-size .ico for the current DPI (spec 7.6b).</summary>
    public void RefreshIcon()
    {
        try
        {
            var size = Native.TrayIconSize();
            if (size == _iconSize) return;
            _iconSize = size;
            var old = _icon.Icon;
            _icon.Icon = LoadIcon(size);
            if (!ReferenceEquals(old, System.Drawing.SystemIcons.Application)) old?.Dispose();
            Log.Write($"tray icon: {size}px");
        }
        catch (Exception ex) { Log.Write($"tray icon refresh failed: {ex.GetType().Name}"); }
    }

    public void ShowHint(string text)
    {
        try { _icon.ShowBalloonTip(4000, "Claude Launcher", text, Forms.ToolTipIcon.None); }
        catch { }
    }

    private static System.Drawing.Icon LoadIcon(int size)
    {
        try
        {
            var res = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/launcher.ico"));
            if (res is not null)
                using (var s = res.Stream)
                    return new System.Drawing.Icon(s, size, size);
        }
        catch (Exception ex) { Log.Write($"tray icon load failed: {ex.GetType().Name}"); }
        return System.Drawing.SystemIcons.Application;
    }

    public void Dispose()
    {
        if (_menu is not null) _menu.IsOpen = false;
        _icon.Visible = false;
        _icon.Dispose();
        _sink?.Dispose();
    }
}
