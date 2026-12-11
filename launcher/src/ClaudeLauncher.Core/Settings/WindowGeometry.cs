using System.Windows;

namespace ClaudeLauncher.Core.Settings;

/// <summary>Pure DPI / frame math for the main window (spec 7.6, 7.6b). No Win32 calls here.</summary>
public static class WindowGeometry
{
    /// <summary>Visual corner radius of windows / dialog panels (global constraints).</summary>
    public const double CornerRadiusDip = 12;

    /// <summary>First Windows build whose DWM rounds window corners (Windows 11).</summary>
    public const int DwmRoundedCornersBuild = 22000;

    /// <summary>Converts a rectangle in physical pixels to DIPs at the given scale (DPI / 96).</summary>
    public static Rect ToDip(Rect px, double scale)
    {
        if (!(scale > 0) || !double.IsFinite(scale)) scale = 1.0;
        return new Rect(px.X / scale, px.Y / scale, px.Width / scale, px.Height / scale);
    }

    /// <summary>Monitor work areas (pixels + that monitor's own DPI scale) → DIPs. A per-monitor-aware WPF window
    /// expresses Left/Top/Width/Height in the DIPs of the monitor it is on, so each area uses its own scale.</summary>
    public static IReadOnlyList<Rect> WorkAreasToDip(IEnumerable<(Rect Px, double Scale)> monitors) =>
        monitors.Select(m => ToDip(m.Px, m.Scale)).ToList();

    /// <summary>How far a maximized frame hangs past the work area on each side, in DIPs (never negative).
    /// A WindowChrome window keeps its resize frame, so maximizing pushes ~8 px off every edge.</summary>
    public static Thickness MaximizedOverhang(Rect windowPx, Rect workAreaPx, double scale)
    {
        if (!(scale > 0) || !double.IsFinite(scale)) scale = 1.0;
        static double Pos(double v) => v > 0 ? v : 0;
        return new Thickness(
            Pos(workAreaPx.Left - windowPx.Left) / scale,
            Pos(workAreaPx.Top - windowPx.Top) / scale,
            Pos(windowPx.Right - workAreaPx.Right) / scale,
            Pos(windowPx.Bottom - workAreaPx.Bottom) / scale);
    }

    /// <summary>Windows 11+ rounds via DWM (DWMWA_WINDOW_CORNER_PREFERENCE); older builds need a window region.</summary>
    public static bool UseDwmCorners(int osBuild) => osBuild >= DwmRoundedCornersBuild;

    /// <summary>Value for <c>WindowChrome.CornerRadius</c> that yields <paramref name="visualRadius"/>: WPF passes it
    /// to <c>CreateRoundRectRgn</c> as the ellipse width/height, i.e. a diameter, so the visible radius is half.</summary>
    public static double ChromeRegionRadius(double visualRadius) => visualRadius * 2;
}

/// <summary>What to persist about the window's bounds and maximized state (spec 7.6).</summary>
public static class WindowStateCapture
{
    /// <summary>
    /// Normal → the live bounds; maximized/minimized → <paramref name="restoreBounds"/> (the normal-state rect).
    /// A minimized window remembers whether it was maximized before (<paramref name="maximizedBeforeMinimize"/>).
    /// Unusable bounds (empty, NaN, non-positive size) keep the previously saved ones.
    /// </summary>
    public static WindowSettings Capture(WindowSettings s, WindowState state, Rect normalBounds, Rect restoreBounds,
                                         bool maximizedBeforeMinimize)
    {
        var b = state == WindowState.Normal ? normalBounds : restoreBounds;
        if (Usable(b))
            s = s with { Left = b.Left, Top = b.Top, Width = b.Width, Height = b.Height };
        var max = state == WindowState.Maximized || (state == WindowState.Minimized && maximizedBeforeMinimize);
        return s with { Maximized = max };
    }

    private static bool Usable(Rect r) =>
        !r.IsEmpty && double.IsFinite(r.Left) && double.IsFinite(r.Top)
        && double.IsFinite(r.Width) && double.IsFinite(r.Height) && r.Width > 0 && r.Height > 0;
}

public static class ZoomText
{
    /// <summary>"75%" — the toast shown after a zoom change.</summary>
    public static string Percent(double zoom) => $"{Math.Round(ZoomSteps.Clamp(zoom) * 100):0}%";
}
