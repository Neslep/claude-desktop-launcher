using System.Windows;
using ClaudeLauncher.Core.Settings;
using Xunit;

namespace ClaudeLauncher.Core.Tests;

public class WindowFitPxTests
{
    // 150% primary laptop (2880x1800, taskbar 60 px) + 100% external 1920x1080 to its right.
    private static readonly (Rect, double)[] Mixed =
    {
        (new Rect(0, 0, 2880, 1740), 1.5),
        (new Rect(2880, 0, 1920, 1040), 1.0),
    };

    [Fact]
    public void WindowOnExternal_Stays()
    {
        var w = new Rect(3200, 200, 640, 520);
        Assert.Equal(w, ScreenFitPx.EnsureOnScreen(w, 1.0, Mixed, 0));
    }

    [Fact]
    public void WindowOnPrimary_Stays()
    {
        var w = new Rect(300, 300, 960, 780);
        Assert.Equal(w, ScreenFitPx.EnsureOnScreen(w, 1.5, Mixed, 0));
    }

    [Fact]
    public void WindowPastRightEdge_MovesToPrimaryCentred_AtPrimaryScale()
    {
        // Saved on the external (100%), now past its right edge: 640x520 DIP → 960x780 px at 150%.
        var r = ScreenFitPx.EnsureOnScreen(new Rect(4900, 200, 640, 520), 1.0, Mixed, 0);
        Assert.Equal(new Rect((2880 - 960) / 2, (1740 - 780) / 2, 960, 780), r);
    }

    [Fact]
    public void CaptionInHoleBetweenMonitors_Moves()
    {
        // External is shorter: y=1200 is below it, and x=3000 is right of the primary → hole.
        var r = ScreenFitPx.EnsureOnScreen(new Rect(3000, 1200, 640, 520), 1.0, Mixed, 0);
        Assert.NotEqual(3000, r.Left);
        Assert.True(new Rect(0, 0, 2880, 1740).Contains(r));
    }

    [Fact]
    public void BarelyVisibleCaption_UsesThatMonitorsScale()
    {
        // 120 px of caption on the 150% primary: less than 100 DIP (150 px) → not enough.
        var r = ScreenFitPx.EnsureOnScreen(new Rect(-520, 100, 640, 520), 1.5, Mixed, 0);
        Assert.NotEqual(-520, r.Left);
        // 160 px visible → enough.
        var ok = new Rect(-480, 100, 640, 520);
        Assert.Equal(ok, ScreenFitPx.EnsureOnScreen(ok, 1.5, Mixed, 0));
    }

    [Fact]
    public void TooBigForPrimary_ShrinksToFit()
    {
        var r = ScreenFitPx.EnsureOnScreen(new Rect(9000, 0, 2000, 1500), 1.0, Mixed, 0);
        Assert.Equal(new Rect(0, 0, 2880, 1740), r);
    }
}
