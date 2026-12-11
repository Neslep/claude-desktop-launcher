using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;

namespace ClaudeLauncher.Core.Settings;

/// <summary>Persisted window state. Units are DIPs.</summary>
public record WindowSettings(
    double Zoom = 1.0,
    double? Left = null,
    double? Top = null,
    double Width = 640,
    double Height = 520,
    bool Maximized = false,
    bool HideIdentity = false);

public static class IdentityMask
{
    public const string Masked = "••••••••@•••••";

    public static string Email(string? email, bool hide) => hide ? Masked : email ?? "";
}

public static class ZoomSteps
{
    private static readonly double[] Steps = { 0.5, 0.67, 0.75, 0.8, 0.9, 1.0, 1.1, 1.25, 1.5, 1.75, 2.0 };
    private const double Eps = 1e-9;

    public static IReadOnlyList<double> All => Steps;

    /// <summary>Smallest step strictly above z; stays at the maximum.</summary>
    public static double Next(double z)
    {
        if (double.IsNaN(z)) return 1.0;
        foreach (var s in Steps) if (s > z + Eps) return s;
        return Steps[^1];
    }

    /// <summary>Largest step strictly below z; stays at the minimum.</summary>
    public static double Prev(double z)
    {
        if (double.IsNaN(z)) return 1.0;
        for (var i = Steps.Length - 1; i >= 0; i--) if (Steps[i] < z - Eps) return Steps[i];
        return Steps[0];
    }

    public static double Clamp(double z) =>
        double.IsNaN(z) ? 1.0 : Math.Min(Steps[^1], Math.Max(Steps[0], z));
}

public static class ScreenFit
{
    private const double MinVisibleWidth = 100;
    private const double TitleBarHeight = 40;

    /// <summary>Keeps the window if enough of its title bar is on some work area; otherwise centres it on primary (shrinking if larger).</summary>
    public static Rect EnsureOnScreen(Rect window, IReadOnlyList<Rect> workAreas, Rect primary)
    {
        var title = new Rect(window.Left, window.Top, window.Width, Math.Min(TitleBarHeight, window.Height));
        foreach (var wa in workAreas)
        {
            var i = Rect.Intersect(title, wa);
            if (!i.IsEmpty && i.Width >= Math.Min(MinVisibleWidth, window.Width) - 1e-6
                           && i.Height >= title.Height - 1e-6)
                return window;
        }
        var w = Math.Min(window.Width, primary.Width);
        var h = Math.Min(window.Height, primary.Height);
        return new Rect(primary.Left + (primary.Width - w) / 2, primary.Top + (primary.Height - h) / 2, w, h);
    }
}

public static class SettingsStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Missing, corrupt or out-of-range → defaults / clamped values.</summary>
    public static WindowSettings Load(string path)
    {
        var d = new WindowSettings();
        try
        {
            if (!File.Exists(path)) return d;
            var s = JsonSerializer.Deserialize<WindowSettings>(File.ReadAllText(path), Options);
            if (s is null) return d;
            return s with
            {
                Zoom = ZoomSteps.Clamp(s.Zoom),
                Width = Valid(s.Width) ? s.Width : d.Width,
                Height = Valid(s.Height) ? s.Height : d.Height,
                Left = s.Left is { } l && double.IsFinite(l) ? l : null,
                Top = s.Top is { } t && double.IsFinite(t) ? t : null,
            };
        }
        catch { return d; }
    }

    private static bool Valid(double v) => double.IsFinite(v) && v > 0;

    /// <summary>Writes atomically (unique temp file + move).</summary>
    public static void Save(string path, WindowSettings s)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(s, Options));
            File.Move(tmp, path, overwrite: true);
        }
        finally { if (File.Exists(tmp)) try { File.Delete(tmp); } catch { } }
    }
}
