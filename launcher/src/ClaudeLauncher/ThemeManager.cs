using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;

namespace ClaudeLauncher;

/// <summary>Light/dark resource swap following Windows' AppsUseLightTheme (spec 7.1).
/// An explicit <c>--theme light|dark</c> argument pins the theme (used for screenshots/testing).</summary>
public static class ThemeManager
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private static readonly Uri SharedUri = new("pack://application:,,,/Themes/Shared.xaml");
    private static readonly Uri LightUri = new("pack://application:,,,/Themes/Light.xaml");
    private static readonly Uri DarkUri = new("pack://application:,,,/Themes/Dark.xaml");

    private static System.Windows.Application? _app;
    private static ResourceDictionary? _palette;
    private static bool? _pinnedDark;

    public static bool IsDark { get; private set; }
    public static event Action? Changed;

    public static void Init(System.Windows.Application app, string? pinned)
    {
        _app = app;
        _pinnedDark = pinned?.ToLowerInvariant() switch { "dark" => true, "light" => false, _ => null };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = SharedUri });
        Apply(_pinnedDark ?? !SystemUsesLight());
        if (_pinnedDark is null) SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
    }

    public static void Shutdown() => SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;

    private static void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category != UserPreferenceCategory.General) return;
        var dark = !SystemUsesLight();
        _app?.Dispatcher.BeginInvoke(() => { if (dark != IsDark) Apply(dark); });
    }

    private static bool SystemUsesLight()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
            return k?.GetValue("AppsUseLightTheme") is not int v || v != 0;
        }
        catch { return true; }
    }

    private static void Apply(bool dark)
    {
        if (_app is null) return;
        var next = new ResourceDictionary { Source = dark ? DarkUri : LightUri };
        var dicts = _app.Resources.MergedDictionaries;
        if (_palette is not null) dicts.Remove(_palette);
        dicts.Add(next);
        _palette = next;
        IsDark = dark;
        foreach (Window w in _app.Windows) ApplyTitleBar(w);
        Changed?.Invoke();
    }

    /// <summary>Dark/light native title bar (Windows 10 20H1+ / 11); silently ignored elsewhere.</summary>
    public static void ApplyTitleBar(Window w)
    {
        try
        {
            var hwnd = new WindowInteropHelper(w).Handle;
            if (hwnd == 0) return;
            int on = IsDark ? 1 : 0;
            if (DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int)) != 0)
                DwmSetWindowAttribute(hwnd, 19, ref on, sizeof(int));
        }
        catch { }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attr, ref int value, int size);
}
