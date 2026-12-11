using ClaudeLauncher.Core.Logging;
using ClaudeLauncher.Core.Profiles;
using ClaudeLauncher.Core.Usage;
using Xunit;
using Xunit.Abstractions;

namespace ClaudeLauncher.Core.Tests;

/// <summary>Skipped unless CLAUDE_LAUNCHER_MANUAL=1 (run: dotnet test --filter Category=Manual).</summary>
public sealed class ManualFactAttribute : FactAttribute
{
    public ManualFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("CLAUDE_LAUNCHER_MANUAL") != "1")
            Skip = "Manual check: set CLAUDE_LAUNCHER_MANUAL=1";
    }
}

public class UsageManualCheck
{
    private readonly ITestOutputHelper _out;
    public UsageManualCheck(ITestOutputHelper output) => _out = output;

    /// <summary>Read-only check against the real desktop profiles. Prints no token and no email text.</summary>
    [ManualFact, Trait("Category", "Manual")]
    public async Task UsageManualCheck_RealProfiles()
    {
        var tmp = Path.Combine(Path.GetTempPath(), "cl-manual-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        try
        {
            Log.FilePath = Path.Combine(tmp, "launcher.log");
            var profiles = ProfileImporter.ScanDesktop(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
            Assert.NotEmpty(profiles);
            using var http = new HttpClient();
            var svc = new UsageService(new UsageClient(http, UsageClient.DetectCliVersion(Paths.CliVersionsDir)),
                                       Path.Combine(tmp, "usage-cache.json"), Paths.AppData, Paths.LocalAppData);
            var results = await Task.WhenAll(profiles.Select(p => svc.RefreshAsync(p, CancellationToken.None)));
            for (int i = 0; i < profiles.Count; i++)
            {
                var r = results[i];
                _out.WriteLine($"{profiles[i].Name}: Status={r.Status} Plan={r.Reading?.Plan ?? "-"} " +
                               $"UsedPct={(r.Reading is null ? "-" : r.Reading.UsedPct.ToString("0.#"))} " +
                               $"EmailFound={!string.IsNullOrEmpty(r.Reading?.Email)}");
            }
        }
        finally { try { Directory.Delete(tmp, true); } catch { } }
    }
}
