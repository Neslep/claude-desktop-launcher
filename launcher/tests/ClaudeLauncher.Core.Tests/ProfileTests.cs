using ClaudeLauncher.Core.Profiles;
using Xunit;

namespace ClaudeLauncher.Core.Tests;

public class ProfileTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "cl-test-" + Guid.NewGuid().ToString("N"));

    public ProfileTests() => Directory.CreateDirectory(_tmp);

    public void Dispose()
    {
        try { Directory.Delete(_tmp, true); } catch { }
    }

    [Fact]
    public void ParseUserDataDir_Quoted()
    {
        Assert.Equal(@"C:\U\AppData\Roaming\Acc4",
            ProfileImporter.ParseUserDataDir("--user-data-dir=\"C:\\U\\AppData\\Roaming\\Acc4\""));
        Assert.Equal(@"C:\x", ProfileImporter.ParseUserDataDir(@"--user-data-dir=C:\x"));
        Assert.Null(ProfileImporter.ParseUserDataDir("--foo"));
    }

    [Fact]
    public void FromShortcuts_FiltersAndOrders()
    {
        var lnks = new (string, string, string)[]
        {
            ("Claude 2", @"C:\L\WindowsApps\claude-desktop.exe", "--user-data-dir=\"C:\\R\\Personal\""),
            ("Claude 1", @"C:\L\WindowsApps\claude-desktop.exe", "--user-data-dir=\"C:\\R\\Claude\""),
            ("Sync Claude sessions", @"C:\Windows\powershell.exe", "-File x.ps1"),
        };
        var r = ProfileImporter.FromShortcuts(lnks);
        Assert.Equal(2, r.Count);
        Assert.Equal("Claude 1", r[0].Name);
        Assert.Equal("Claude 2", r[1].Name);
        Assert.Equal("#C96442", r[0].Color);
        Assert.Equal("#6A8CAF", r[1].Color);
        Assert.Equal(@"C:\R\Claude", r[0].LaunchDir);
    }

    [Fact]
    public void ParseUserDataDir_WholeTokenQuoted()
    {
        // ProcessStartInfo.ArgumentList quotes the whole token when the path has a space.
        Assert.Equal(@"C:\a b\Acc 2", ProfileImporter.ParseUserDataDir("\"--user-data-dir=C:\\a b\\Acc 2\""));
        Assert.Equal(@"C:\a b", ProfileImporter.ParseUserDataDir("x.exe \"--user-data-dir=C:\\a b\" --foo"));
    }

    [Fact]
    public void FromShortcuts_LegacyWscriptShortcuts()
    {
        // Shapes written by scripts/Setup.ps1 on develop.
        var lnks = new (string, string, string)[]
        {
            ("Claude (Work)", @"C:\Windows\System32\wscript.exe",
                "\"C:\\U\\ClaudeProfiles\\bin\\launch.vbs\" \"C:\\U\\AppData\\Roaming\\Work\""),
            ("Claude (Personal)", @"C:\Windows\System32\WScript.exe",
                "\"C:\\U\\ClaudeProfiles\\bin\\launch.vbs\" \"C:\\U\\AppData\\Roaming\\Personal\" \"C:\\U\\cfg\\Personal\""),
            ("Other script", @"C:\Windows\System32\wscript.exe", "\"C:\\x\\other.vbs\" \"C:\\y\""),
        };
        var r = ProfileImporter.FromShortcuts(lnks);
        var p = Assert.Single(r);
        Assert.Equal("Claude (Work)", p.Name);
        Assert.Equal(@"C:\U\AppData\Roaming\Work", p.LaunchDir);
        Assert.Null(p.DataDir);
    }

    [Fact]
    public void FromShortcuts_SameDirFromAliasAndWscript_OneRow()
    {
        var lnks = new (string, string, string)[]
        {
            ("Claude (Work)", @"C:\Windows\System32\wscript.exe",
                "\"C:\\U\\bin\\launch.vbs\" \"C:\\R\\Work\""),
            ("Work", @"C:\L\WindowsApps\claude-desktop.exe", "--user-data-dir=\"C:\\R\\Work\\\""),
        };
        var r = ProfileImporter.FromShortcuts(lnks);
        var p = Assert.Single(r);
        Assert.Equal("Work", p.Name); // the alias shortcut wins
    }

    [Fact]
    public void Store_Load_ExpandsEnvironmentVariables()
    {
        Environment.SetEnvironmentVariable("CL_TEST_ROOT", @"C:\envroot");
        var f = Path.Combine(_tmp, "env.json");
        File.WriteAllText(f, "[{\"name\":\"A\",\"launchDir\":\"%CL_TEST_ROOT%\\\\Acc\",\"color\":\"#C96442\"}," +
                             "{\"name\":\"B\",\"launchDir\":\"C:\\\\b\",\"color\":\"#C96442\",\"dataDir\":\"%CL_TEST_ROOT%\\\\d\"}]");
        var r = ProfileStore.Load(f);
        Assert.Equal(@"C:\envroot\Acc", r[0].LaunchDir);
        Assert.Null(r[0].DataDir);
        Assert.Equal(@"C:\envroot\d", r[1].DataDir);
    }

    private static void Touch(string dir, params string[] files)
    {
        Directory.CreateDirectory(dir);
        foreach (var f in files) File.WriteAllText(Path.Combine(dir, f), "{}");
    }

    [Fact]
    public void Resolve_ProfileDirWithFiles_ReturnsLaunchDir()
    {
        var d = Path.Combine(_tmp, "p");
        Touch(d, "config.json", "Local State");
        var p = new ProfileConfig("A", d, "#C96442");
        Assert.Equal(d, DataDirResolver.Resolve(p, Path.Combine(_tmp, "ad"), Path.Combine(_tmp, "lad")));
    }

    [Fact]
    public void Resolve_DefaultProfile_FallsBackToClaudeData()
    {
        var appData = Path.Combine(_tmp, "ad");
        var local = Path.Combine(_tmp, "lad");
        Directory.CreateDirectory(appData);
        var real = Path.Combine(local, "Claude-Data", "claude_abc");
        Touch(real, "config.json", "Local State");
        var p = new ProfileConfig("Claude 1", Path.Combine(appData, "claude"), "#C96442");
        Assert.Equal(real, DataDirResolver.Resolve(p, appData, local));
    }

    [Fact]
    public void Resolve_MissingEverything_ReturnsNull()
    {
        var p = new ProfileConfig("X", Path.Combine(_tmp, "nope"), "#C96442");
        Assert.Null(DataDirResolver.Resolve(p, Path.Combine(_tmp, "ad"), Path.Combine(_tmp, "lad")));
    }

    [Fact]
    public void Resolve_ExplicitDataDir_Wins()
    {
        var p = new ProfileConfig("X", Path.Combine(_tmp, "nope"), "#C96442", @"D:\data");
        Assert.Equal(@"D:\data", DataDirResolver.Resolve(p, _tmp, _tmp));
    }

    [Fact]
    public void Store_RoundTrip()
    {
        var f = Path.Combine(_tmp, "sub", "profiles.json");
        var list = new List<ProfileConfig>
        {
            new("A", @"C:\a", "#C96442"),
            new("B", @"C:\b", "#6A8CAF", @"C:\data"),
        };
        ProfileStore.Save(f, list);
        Assert.DoesNotContain("\"dataDir\": null", File.ReadAllText(f));
        Assert.Contains("\"launchDir\"", File.ReadAllText(f));
        Assert.Equal(list, ProfileStore.Load(f));
    }

    [Fact]
    public void Store_MissingFile_ReturnsEmpty()
        => Assert.Empty(ProfileStore.Load(Path.Combine(_tmp, "none.json")));
}
