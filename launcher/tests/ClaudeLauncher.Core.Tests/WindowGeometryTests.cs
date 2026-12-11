using System.Windows;
using ClaudeLauncher.Core.Settings;
using Xunit;

namespace ClaudeLauncher.Core.Tests;

public class WindowGeometryTests
{
    [Fact]
    public void ToDip_DividesByScale()
    {
        var r = WindowGeometry.ToDip(new Rect(1920, 0, 2880, 1680), 1.5);
        Assert.Equal(new Rect(1280, 0, 1920, 1120), r);
    }

    [Fact]
    public void ToDip_BadScaleTreatedAsOne()
    {
        var px = new Rect(10, 20, 30, 40);
        Assert.Equal(px, WindowGeometry.ToDip(px, 0));
        Assert.Equal(px, WindowGeometry.ToDip(px, double.NaN));
    }

    [Fact]
    public void WorkAreasToDip_EachMonitorUsesItsOwnScale()
    {
        var list = WindowGeometry.WorkAreasToDip(new[]
        {
            (new Rect(0, 0, 3840, 2080), 2.0),   // 200% laptop panel
            (new Rect(3840, 0, 1920, 1040), 1.0), // 100% external
        });
        Assert.Equal(new Rect(0, 0, 1920, 1040), list[0]);
        Assert.Equal(new Rect(3840, 0, 1920, 1040), list[1]);
    }

    [Fact]
    public void WorkAreasToDip_FeedsEnsureOnScreen_RetinaRdp()
    {
        // Mac Retina over RDP: 2880x1800 at 200% → 1440x(1800-80)/2 DIP work area.
        var areas = WindowGeometry.WorkAreasToDip(new[] { (new Rect(0, 0, 2880, 1720), 2.0) });
        var win = new Rect(1500, 200, 640, 520); // saved on a wider screen: now off to the right
        var r = ScreenFit.EnsureOnScreen(win, areas, areas[0]);
        Assert.Equal(new Rect((1440 - 640) / 2.0, (860 - 520) / 2.0, 640, 520), r);
    }

    [Fact]
    public void MaximizedOverhang_At100And150Percent()
    {
        var work = new Rect(0, 0, 1920, 1040);
        Assert.Equal(new Thickness(8, 8, 8, 8),
            WindowGeometry.MaximizedOverhang(new Rect(-8, -8, 1936, 1056), work, 1.0));
        Assert.Equal(new Thickness(8, 8, 8, 8),
            WindowGeometry.MaximizedOverhang(new Rect(-12, -12, 1944, 1064), work, 1.5));
    }

    [Fact]
    public void MaximizedOverhang_NeverNegative()
    {
        var t = WindowGeometry.MaximizedOverhang(new Rect(10, 10, 100, 100), new Rect(0, 0, 1920, 1040), 1.0);
        Assert.Equal(new Thickness(0), t);
    }

    [Fact]
    public void Corners_DwmOnlyOnWindows11()
    {
        Assert.False(WindowGeometry.UseDwmCorners(19045)); // Windows 10 22H2 (this machine)
        Assert.True(WindowGeometry.UseDwmCorners(22000));
        Assert.True(WindowGeometry.UseDwmCorners(26100));
    }

    [Fact]
    public void ChromeRegionRadius_IsDiameter()
    {
        Assert.Equal(24, WindowGeometry.ChromeRegionRadius(12));
    }

    private static readonly WindowSettings Saved = new(Zoom: 0.75, Left: 100, Top: 50, Width: 700, Height: 500);

    [Fact]
    public void Capture_Normal_UsesLiveBounds()
    {
        var s = WindowStateCapture.Capture(Saved, WindowState.Normal, new Rect(10, 20, 800, 600),
                                           new Rect(1, 2, 3, 4), maximizedBeforeMinimize: true);
        Assert.Equal((10.0, 20.0, 800.0, 600.0, false), (s.Left!.Value, s.Top!.Value, s.Width, s.Height, s.Maximized));
        Assert.Equal(0.75, s.Zoom);
    }

    [Fact]
    public void Capture_Maximized_UsesRestoreBounds()
    {
        var s = WindowStateCapture.Capture(Saved, WindowState.Maximized, new Rect(-8, -8, 1936, 1056),
                                           new Rect(300, 200, 640, 520), maximizedBeforeMinimize: false);
        Assert.Equal((300.0, 200.0, 640.0, 520.0, true), (s.Left!.Value, s.Top!.Value, s.Width, s.Height, s.Maximized));
    }

    [Fact]
    public void Capture_MinimizedFromMaximized_StaysMaximized()
    {
        var s = WindowStateCapture.Capture(Saved, WindowState.Minimized, new Rect(-32000, -32000, 160, 28),
                                           new Rect(300, 200, 640, 520), maximizedBeforeMinimize: true);
        Assert.True(s.Maximized);
        Assert.Equal(300, s.Left);
    }

    [Fact]
    public void Capture_MinimizedFromNormal_NotMaximized()
    {
        var s = WindowStateCapture.Capture(Saved, WindowState.Minimized, Rect.Empty,
                                           new Rect(300, 200, 640, 520), maximizedBeforeMinimize: false);
        Assert.False(s.Maximized);
    }

    [Fact]
    public void Capture_UnusableBounds_KeepsSaved()
    {
        var s = WindowStateCapture.Capture(Saved, WindowState.Maximized, Rect.Empty, Rect.Empty, false);
        Assert.Equal((100.0, 50.0, 700.0, 500.0), (s.Left!.Value, s.Top!.Value, s.Width, s.Height));
        s = WindowStateCapture.Capture(Saved, WindowState.Normal, new Rect(double.NaN, 0, 10, 10), Rect.Empty, false);
        Assert.Equal(100, s.Left);
    }

    [Theory]
    [InlineData(0.75, "75%")]
    [InlineData(0.67, "67%")]
    [InlineData(1.0, "100%")]
    [InlineData(1.75, "175%")]
    [InlineData(9.0, "200%")]
    public void ZoomText_Percent(double z, string expected) => Assert.Equal(expected, ZoomText.Percent(z));
}
