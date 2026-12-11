using System.ComponentModel;
using System.IO;
using ClaudeLauncher.Core.Sync;
using Xunit;

namespace ClaudeLauncher.Core.Tests;

public class SyncErrorsTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "cl-se-" + Guid.NewGuid().ToString("N"));

    public SyncErrorsTests() => Directory.CreateDirectory(_tmp);

    public void Dispose()
    {
        try { Directory.Delete(_tmp, true); } catch { }
    }

    [Fact]
    public void AntivirusHint_Win32Exception_NamesExeAndAntivirus()
    {
        var hint = SyncErrors.AntivirusHint(new Win32Exception(5));
        Assert.NotNull(hint);
        Assert.Contains(Paths.InstalledExe, hint);
        Assert.Contains("Kaspersky", hint);
    }

    [Fact]
    public void AntivirusHint_ScriptFailedWithEmptyOutput()
    {
        Assert.NotNull(SyncErrors.AntivirusHint(new SyncRunException(1, "")));
        Assert.NotNull(SyncErrors.AntivirusHint(new SyncRunException(-1, " \n \r\n")));
        Assert.NotNull(SyncErrors.AntivirusHint(new SyncRunException(1, "\nonly one line\n")));
    }

    [Fact]
    public void AntivirusHint_NormalErrors_NoHint()
    {
        Assert.Null(SyncErrors.AntivirusHint(new SyncRunException(1, "Some error\nAt line:1 char:1\n+ ...")));
        Assert.Null(SyncErrors.AntivirusHint(new InvalidOperationException("x")));
        Assert.Null(SyncErrors.AntivirusHint(new FileNotFoundException("x")));
    }

    [Fact]
    public void WithHint_AppendsOnlyWhenRelevant()
    {
        Assert.Equal("boom", SyncErrors.WithHint("boom", new InvalidOperationException()));
        Assert.StartsWith("boom\n", SyncErrors.WithHint("boom", new Win32Exception(5)));
    }

    [Fact]
    public void Preflight_MissingScript_Refuses()
    {
        var msg = SyncPreflight.Check(Path.Combine(_tmp, "nope.ps1"), null);
        Assert.NotNull(msg);
        Assert.Contains("claude-session-sync", msg);
    }

    [Fact]
    public void Preflight_PackageWithoutClaudeExe_Refuses()
    {
        var script = Path.Combine(_tmp, "s.ps1");
        File.WriteAllText(script, "");
        var root = Path.Combine(_tmp, "Claude_1.0.0.0_x64__h");
        Directory.CreateDirectory(Path.Combine(root, "app"));
        var msg = SyncPreflight.Check(script, root);
        Assert.NotNull(msg);
        Assert.Contains("Claude.exe", msg);

        File.WriteAllText(Path.Combine(root, "app", "Claude.exe"), "");
        Assert.Null(SyncPreflight.Check(script, root));
        Assert.Null(SyncPreflight.Check(script, null));
    }
}
