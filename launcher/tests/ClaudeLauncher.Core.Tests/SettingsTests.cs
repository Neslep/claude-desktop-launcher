using System.Windows;
using ClaudeLauncher.Core.Settings;
using Xunit;

namespace ClaudeLauncher.Core.Tests;

public class SettingsTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "cl-test-" + Guid.NewGuid().ToString("N"));

    public SettingsTests() => Directory.CreateDirectory(_tmp);

    public void Dispose()
    {
        try { Directory.Delete(_tmp, true); } catch { }
    }

    [Fact]
    public void Zoom_NextPrev()
    {
        Assert.Equal(1.1, ZoomSteps.Next(1.0));
        Assert.Equal(0.9, ZoomSteps.Prev(1.0));
        Assert.Equal(0.8, ZoomSteps.Next(0.75));
        Assert.Equal(0.67, ZoomSteps.Prev(0.75));
    }

    [Fact]
    public void Zoom_Bounds()
    {
        Assert.Equal(2.0, ZoomSteps.Next(2.0));
        Assert.Equal(0.5, ZoomSteps.Prev(0.5));
        Assert.Equal(2.0, ZoomSteps.Clamp(5));
        Assert.Equal(0.5, ZoomSteps.Clamp(0.1));
        Assert.Equal(1.0, ZoomSteps.Clamp(double.NaN));
    }

    [Fact]
    public void Zoom_OddValue()
    {
        Assert.Equal(0.8, ZoomSteps.Next(0.77));
        Assert.Equal(0.75, ZoomSteps.Prev(0.77));
    }

    private static readonly Rect Primary = new(0, 0, 1920, 1040);

    [Fact]
    public void EnsureOnScreen_Visible_Unchanged()
    {
        var w = new Rect(100, 100, 640, 520);
        Assert.Equal(w, ScreenFit.EnsureOnScreen(w, new[] { Primary }, Primary));
    }

    [Fact]
    public void EnsureOnScreen_OffscreenRect_MovedToPrimary()
    {
        var w = new Rect(3000, 100, 640, 520);
        var r = ScreenFit.EnsureOnScreen(w, new[] { Primary }, Primary);
        Assert.True(Primary.Contains(r));
        Assert.Equal(640, r.Width);
        Assert.Equal(520, r.Height);
    }

    [Fact]
    public void EnsureOnScreen_TooBig_Shrunk()
    {
        var w = new Rect(5000, 5000, 4000, 3000);
        var r = ScreenFit.EnsureOnScreen(w, new[] { Primary }, Primary);
        Assert.True(Primary.Contains(r));
        Assert.Equal(1920, r.Width);
        Assert.Equal(1040, r.Height);
    }

    [Fact]
    public void EnsureOnScreen_PartlyOffButTitleBarReachable_Unchanged()
    {
        var w = new Rect(1800, 100, 640, 520); // 120 DIP of title bar visible
        Assert.Equal(w, ScreenFit.EnsureOnScreen(w, new[] { Primary }, Primary));
    }

    [Fact]
    public void Store_Corrupt_ReturnsDefaults()
    {
        var p = Path.Combine(_tmp, "settings.json");
        File.WriteAllText(p, "{ not json !!");
        Assert.Equal(new WindowSettings(), SettingsStore.Load(p));
        Assert.Equal(new WindowSettings(), SettingsStore.Load(Path.Combine(_tmp, "missing.json")));
    }

    [Fact]
    public void Store_RoundTrip_AndSanitizes()
    {
        var p = Path.Combine(_tmp, "sub", "settings.json");
        var s = new WindowSettings(1.25, 10, 20, 700, 500, true, true);
        SettingsStore.Save(p, s);
        Assert.Equal(s, SettingsStore.Load(p));

        File.WriteAllText(p, "{\"zoom\":9,\"width\":-5,\"height\":0}");
        var l = SettingsStore.Load(p);
        Assert.Equal(2.0, l.Zoom);
        Assert.Equal(640, l.Width);
        Assert.Equal(520, l.Height);
    }

    [Fact]
    public void Mask_HidesEmail() => Assert.Equal("••••••••@•••••", IdentityMask.Email("a@b.com", true));

    [Fact]
    public void Mask_Off_ReturnsOriginal()
    {
        Assert.Equal("a@b.com", IdentityMask.Email("a@b.com", false));
        Assert.Equal("", IdentityMask.Email(null, false));
    }
}
