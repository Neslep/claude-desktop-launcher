using System.Net.Http;
using System.Windows;
using ClaudeLauncher.Core;
using ClaudeLauncher.Core.Fonts;
using ClaudeLauncher.Core.Logging;
using ClaudeLauncher.Core.Profiles;
using ClaudeLauncher.Core.Sync;
using ClaudeLauncher.Core.Usage;
using ClaudeLauncher.Tray;

namespace ClaudeLauncher;

public partial class App : System.Windows.Application
{
    private SingleInstance? _instance;
    private TrayIcon? _tray;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        if (e.Args.Contains("--probe", StringComparer.OrdinalIgnoreCase))
        {
            _ = RunProbeAndExitAsync();
            return;
        }
        StartGui(e.Args);
    }

    /// <summary>Normal start: single instance, theme, main window (created here, never via StartupUri), tray.</summary>
    private void StartGui(string[] args)
    {
        _instance = SingleInstance.TryAcquire();
        if (_instance is null)
        {
            SingleInstance.SignalExisting();
            Shutdown(0);
            return;
        }

        DispatcherUnhandledException += (_, ev) =>
        {
            Log.Write($"unhandled UI exception: {ev.Exception.GetType().Name}: {ev.Exception.Message.Split('\n')[0]}");
            ev.Handled = true;
        };

        var themeIdx = Array.FindIndex(args, a => a.Equals("--theme", StringComparison.OrdinalIgnoreCase));
        ThemeManager.Init(this, themeIdx >= 0 && themeIdx + 1 < args.Length ? args[themeIdx + 1] : null);

        // Claude's own fonts: apply before the window if ready within ~300 ms (cache hit), else swap in later.
        var fontTask = Task.Run(LoadFonts);
        if (fontTask.Wait(FontWaitMs)) ApplyFonts(fontTask.Result);
        else fontTask.ContinueWith(t => Dispatcher.BeginInvoke(() => ApplyFonts(t.Result)),
                                   TaskContinuationOptions.OnlyOnRanToCompletion);

        Log.Write("launcher start");
        var win = new MainWindow();
        MainWindow = win;
        _tray = new TrayIcon(win);
        win.Tray = _tray;
        win.Show();
        _instance.Listen(() => Dispatcher.BeginInvoke(win.ShowFromTray));
    }

    private const int FontWaitMs = 300;
    private const string SansFallback = "Segoe UI Variable Text, Segoe UI";
    private const string SerifFallback = "Georgia";

    private sealed record FontSet(string? SansPath, string? SansFamily, string? SerifPath, string? SerifFamily);

    /// <summary>Unpacks (or reuses the cached) Anthropic Sans/Serif from the installed Claude and reads the family
    /// names WPF resolves them under. Never throws; a missing font stays null (fallback fonts).</summary>
    private static FontSet LoadFonts()
    {
        try
        {
            var (sans, serif) = ClaudeFontProvider.Ensure(ClaudeFontProvider.DefaultCacheDir);
            var set = new FontSet(sans, sans is null ? null : FontInfo.FamilyName(sans),
                                  serif, serif is null ? null : FontInfo.FamilyName(serif));
            if (sans is not null && set.SansFamily is null) Log.Write("fonts: sans file did not resolve in WPF");
            if (serif is not null && set.SerifFamily is null) Log.Write("fonts: serif file did not resolve in WPF");
            return set;
        }
        catch (Exception ex)
        {
            Log.Write($"fonts: load failed: {ex.GetType().Name}");
            return new FontSet(null, null, null, null);
        }
    }

    /// <summary>Overrides the theme's <c>UiFont</c>/<c>SerifFont</c> (the root dictionary beats the merged theme dictionaries).</summary>
    private void ApplyFonts(FontSet f)
    {
        try
        {
            if (f.SansPath is not null && f.SansFamily is not null)
                Resources["UiFont"] = FontInfo.Build(f.SansPath, f.SansFamily, SansFallback);
            if (f.SerifPath is not null && f.SerifFamily is not null)
                Resources["SerifFont"] = FontInfo.Build(f.SerifPath, f.SerifFamily, SerifFallback);
            Log.Write($"fonts: ui={f.SansFamily ?? "fallback"} serif={f.SerifFamily ?? "fallback"}");
        }
        catch (Exception ex)
        {
            Log.Write($"fonts: apply failed: {ex.GetType().Name}");
        }
    }

    /// <summary>Tray "Thoát": tear down and leave.</summary>
    public void ExitApp()
    {
        Log.Write("launcher exit");
        _tray?.Dispose();
        _tray = null;
        ThemeManager.Shutdown();
        _instance?.Dispose();
        _instance = null;
        Shutdown(0);
    }

    /// <summary>Endpoint-protection check: decrypt tokens, call api.anthropic.com, run the sync preview.
    /// No window, no Apply, never touches Claude processes. Exit 0 = ok, 2 = something failed.
    /// Logs carry neither tokens nor email addresses.</summary>
    private async Task RunProbeAndExitAsync()
    {
        var code = 2;
        try
        {
            code = await Task.Run(ProbeAsync).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Write($"probe failed: {ex.GetType().Name}");
        }
        Log.Write($"probe exit {code}");
        Dispatcher.Invoke(() => Shutdown(code));
    }

    private static async Task<int> ProbeAsync()
    {
        Log.Write("probe start");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var profiles = ProfileImporter.ScanDesktop(desktop);
        Log.Write($"probe profiles: {profiles.Count}");

        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }); // token never follows a redirect
        var usage = new UsageService(new UsageClient(http, UsageClient.DetectCliVersion(Paths.CliVersionsDir)));
        var usageOk = 0;
        foreach (var p in profiles)
        {
            try
            {
                var r = await usage.RefreshAsync(p, cts.Token).ConfigureAwait(false);
                if (r.Status == UsageStatus.Fresh) usageOk++;
                var rd = r.Reading;
                Log.Write($"probe usage {p.Name}: {r.Status} email={(string.IsNullOrEmpty(rd?.Email) ? "no" : "yes")} " +
                          $"plan={(string.IsNullOrEmpty(rd?.Plan) ? "-" : rd!.Plan)} pct={(rd is null ? "-" : Math.Round(rd.UsedPct).ToString())}");
            }
            catch (Exception ex)
            {
                Log.Write($"probe usage {p.Name}: error {ex.GetType().Name}");
            }
        }

        var fonts = LoadFonts();
        Log.Write($"probe fonts: sans={(fonts.SansFamily is null ? "fallback" : "ok")} serif={(fonts.SerifFamily is null ? "fallback" : "ok")}");

        var syncOk = false;
        try
        {
            var lines = await new SyncRunner().PreviewAsync(cts.Token).ConfigureAwait(false);
            var plan = SyncOutputParser.ParsePlan(lines);
            syncOk = true;
            Log.Write($"probe sync: {plan.Targets.Count} targets");
        }
        catch (Exception ex)
        {
            Log.Write($"probe sync: error {ex.GetType().Name}");
        }

        return usageOk >= 1 && syncOk ? 0 : 2;
    }
}
