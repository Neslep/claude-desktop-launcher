using System.Net.Http;
using System.Windows;
using ClaudeLauncher.Core;
using ClaudeLauncher.Core.Logging;
using ClaudeLauncher.Core.Profiles;
using ClaudeLauncher.Core.Sync;
using ClaudeLauncher.Core.Usage;

namespace ClaudeLauncher;

public partial class App : System.Windows.Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Contains("--probe", StringComparer.OrdinalIgnoreCase))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = RunProbeAndExitAsync();
        }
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

        using var http = new HttpClient();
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
