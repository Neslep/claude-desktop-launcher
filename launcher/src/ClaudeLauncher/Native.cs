using System.Runtime.InteropServices;
using System.Windows;
using ClaudeLauncher.Core.Settings;
using Forms = System.Windows.Forms;

namespace ClaudeLauncher;

/// <summary>Win32 helpers for per-monitor DPI, window corners and the tray menu (spec 7.6b). Every call is
/// best-effort: on failure the caller gets a neutral answer (scale 1, no rect) instead of an exception.</summary>
internal static class Native
{
    private const int MONITOR_DEFAULTTONEAREST = 2;
    private const int MDT_EFFECTIVE_DPI = 0;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWCP_ROUND = 2;
    private const int SM_CXSMICON = 49;
    private const uint SWP_NOSIZE = 0x0001, SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010;

    /// <summary>Every monitor's work area in physical pixels with that monitor's own DPI scale (DPI / 96).</summary>
    public static List<(Rect Px, double Scale, bool Primary)> Monitors()
    {
        var list = new List<(Rect, double, bool)>();
        foreach (var s in Forms.Screen.AllScreens)
        {
            var b = s.Bounds;
            var hmon = MonitorFromPoint(new POINT { X = b.Left + b.Width / 2, Y = b.Top + b.Height / 2 }, MONITOR_DEFAULTTONEAREST);
            var w = s.WorkingArea;
            list.Add((new Rect(w.Left, w.Top, w.Width, w.Height), ScaleOf(hmon), s.Primary));
        }
        return list;
    }

    /// <summary>Work areas in DIPs (each by its own monitor's DPI) and the primary one, for <see cref="ScreenFit"/>.</summary>
    public static (IReadOnlyList<Rect> Areas, Rect Primary) WorkAreasInDips()
    {
        try
        {
            var mons = Monitors();
            var areas = WindowGeometry.WorkAreasToDip(mons.Select(m => (m.Px, m.Scale)));
            var pi = mons.FindIndex(m => m.Primary);
            if (areas.Count > 0) return (areas, areas[pi >= 0 ? pi : 0]);
        }
        catch { }
        return (new[] { SystemParameters.WorkArea }, SystemParameters.WorkArea);
    }

    public static double ScaleOf(nint hmon)
    {
        try
        {
            if (hmon != 0 && GetDpiForMonitor(hmon, MDT_EFFECTIVE_DPI, out var dx, out _) == 0 && dx > 0) return dx / 96.0;
        }
        catch { }
        return 1.0;
    }

    public static double ScaleAt(POINT pt) => ScaleOf(MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST));

    /// <summary>The window rect and its monitor's work area, both in physical pixels.</summary>
    public static (Rect Window, Rect Work)? WindowAndWorkArea(nint hwnd)
    {
        try
        {
            if (hwnd == 0 || !GetWindowRect(hwnd, out var wr)) return null;
            var hmon = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(hmon, ref mi)) return null;
            return (wr.ToRect(), mi.rcWork.ToRect());
        }
        catch { return null; }
    }

    public static Rect? WorkAreaAt(POINT pt)
    {
        try
        {
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            return GetMonitorInfo(MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST), ref mi) ? mi.rcWork.ToRect() : null;
        }
        catch { return null; }
    }

    /// <summary>Windows 11: ask DWM for rounded corners. Returns false where unsupported (Windows 10).</summary>
    public static bool TrySetDwmRoundCorners(nint hwnd)
    {
        try
        {
            var pref = DWMWCP_ROUND;
            return DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int)) == 0;
        }
        catch { return false; }
    }

    /// <summary>Small-icon size (tray) for the DPI of the primary monitor, where the taskbar notification area lives.</summary>
    public static int TrayIconSize()
    {
        try
        {
            var dpi = (uint)Math.Round(ScaleAt(new POINT { X = 0, Y = 0 }) * 96);
            var s = GetSystemMetricsForDpi(SM_CXSMICON, dpi);
            if (s > 0) return s;
        }
        catch { }
        return Forms.SystemInformation.SmallIconSize.Width;
    }

    public static POINT CursorPos() => GetCursorPos(out var p) ? p : default;

    public static Rect? WindowRect(nint hwnd) => hwnd != 0 && GetWindowRect(hwnd, out var r) ? r.ToRect() : null;

    /// <summary>Physical-pixel off-screen fix: the window must show its caption strip on some monitor; otherwise it
    /// is centred on the primary work area. Returns true if the window was moved.</summary>
    public static bool EnsureWindowOnScreen(nint hwnd, double windowScale)
    {
        try
        {
            if (WindowRect(hwnd) is not { } wr) return false;
            var mons = Monitors();
            var fit = ScreenFitPx.EnsureOnScreen(wr, windowScale, mons.Select(m => (m.Px, m.Scale)).ToList(),
                                                 mons.FindIndex(m => m.Primary));
            if (fit == wr) return false;
            SetWindowPos(hwnd, 0, (int)fit.X, (int)fit.Y, (int)fit.Width, (int)fit.Height, SWP_NOZORDER | SWP_NOACTIVATE);
            return true;
        }
        catch { return false; }
    }

    public static void MoveWindow(nint hwnd, int x, int y) =>
        SetWindowPos(hwnd, 0, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);

    public static void BringToForeground(nint hwnd)
    {
        try { SetForegroundWindow(hwnd); } catch { }
    }

    // ───────────────────────── interop ─────────────────────────

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
        public readonly Rect ToRect() => new(Left, Top, Math.Max(0, Right - Left), Math.Max(0, Bottom - Top));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }

    [DllImport("user32.dll")] private static extern nint MonitorFromPoint(POINT pt, int flags);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint hwnd, int flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(nint hmon, ref MONITORINFO mi);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out RECT r);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern int GetSystemMetricsForDpi(int index, uint dpi);
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int cx, int cy, uint flags);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(nint hmon, int type, out uint dpiX, out uint dpiY);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint hwnd, int attr, ref int value, int size);
}
