using ClaudeLauncher.Core.Processes;
using Xunit;

namespace ClaudeLauncher.Core.Tests;

public class ProcessTests
{
    private const string Exe =
        @"C:\Program Files\WindowsApps\Claude_18.1.0_x64__pzs8sxrjxfjjc\app\Claude.exe";
    private const string AppData = @"C:\U\AppData\Roaming";

    [Fact]
    public void ParseMain_ProfileProcess()
    {
        var p = ClaudeProcessScanner.ParseMain(1234, Exe,
            "\"" + Exe + "\" --user-data-dir=\"C:\\U\\AppData\\Roaming\\Acc3\"", AppData);
        Assert.NotNull(p);
        Assert.Equal(1234, p!.Pid);
        Assert.Equal(@"C:\U\AppData\Roaming\Acc3", p.LaunchDir);
    }

    [Fact]
    public void ParseMain_StartedThroughAlias_IsMain()
    {
        // Process.Start(alias) → WMI reports the alias as ExecutablePath (seen 2026-12-11).
        const string alias = @"C:\U\AppData\Local\Microsoft\WindowsApps\claude-desktop.exe";
        var p = ClaudeProcessScanner.ParseMain(5, alias,
            "\"" + alias + "\" --user-data-dir=\"C:\\U\\AppData\\Roaming\\Personal\"", AppData);
        Assert.NotNull(p);
        Assert.Equal(@"C:\U\AppData\Roaming\Personal", p!.LaunchDir);

        Assert.Null(ClaudeProcessScanner.ParseMain(6, alias, "\"" + alias + "\" --type=gpu-process", AppData));
    }

    private static readonly string CliExe = @"C:\U\AppData\Roaming\Acc4\claude-code\2.1.345\x\claude.exe";

    [Fact]
    public void Classify_Strict_UnreadableEntry_Throws()
    {
        var rows = new[]
        {
            new ProcRow(1, Exe, "\"" + Exe + "\" --user-data-dir=\"C:\\U\\AppData\\Roaming\\Acc3\""),
            new ProcRow(2, null, null), // e.g. elevated Claude: cannot tell → must block
        };
        var ex = Assert.Throws<ClaudeScanException>(() => ClaudeProcessScanner.Classify(rows, AppData, strict: true));
        Assert.Contains("2", ex.Message);
        Assert.Throws<ClaudeScanException>(() =>
            ClaudeProcessScanner.Classify(new[] { new ProcRow(3, Exe, null) }, AppData, strict: true));
        Assert.Throws<ClaudeScanException>(() =>
            ClaudeProcessScanner.Classify(new[] { new ProcRow(4, null, "x") }, AppData, strict: true));
    }

    [Fact]
    public void Classify_Lenient_UnreadableEntry_Skipped()
    {
        var rows = new[] { new ProcRow(2, null, null), new ProcRow(1, Exe, "\"" + Exe + "\"") };
        var r = ClaudeProcessScanner.Classify(rows, AppData, strict: false);
        Assert.Equal(new[] { 1 }, r.Select(p => p.Pid));
    }

    [Fact]
    public void Classify_Strict_ReadableCliAndChildren_Ignored()
    {
        var rows = new[]
        {
            new ProcRow(5, CliExe, "\"" + CliExe + "\" --output-format stream-json"),
            new ProcRow(6, Exe, "\"" + Exe + "\" --type=renderer --user-data-dir=\"C:\\U\\AppData\\Roaming\\Acc4\""),
            new ProcRow(7, Exe, "\"" + Exe + "\" --user-data-dir=\"C:\\U\\AppData\\Roaming\\Acc4\""),
        };
        var r = ClaudeProcessScanner.Classify(rows, AppData, strict: true);
        Assert.Equal(new[] { 7 }, r.Select(p => p.Pid));
    }

    [Fact]
    public void ParseMain_Renderer_IsNull()
    {
        var p = ClaudeProcessScanner.ParseMain(1, Exe,
            "\"" + Exe + "\" --type=renderer --user-data-dir=\"C:\\U\\AppData\\Roaming\\Acc3\"", AppData);
        Assert.Null(p);
    }

    [Fact]
    public void ParseMain_NoFlag_IsDefaultClaude()
    {
        var p = ClaudeProcessScanner.ParseMain(2, Exe, "\"" + Exe + "\"", AppData);
        Assert.NotNull(p);
        Assert.Equal(@"C:\U\AppData\Roaming\Claude", p!.LaunchDir);
    }

    [Fact]
    public void ParseMain_ClaudeCodeCli_IsNull()
    {
        const string cli = @"C:\U\AppData\Roaming\Personal\claude-code\2.1.335\x\claude.exe";
        var p = ClaudeProcessScanner.ParseMain(3, cli, "\"" + cli + "\" --output-format stream-json", AppData);
        Assert.Null(p);
    }

    [Fact]
    public void LaunchDirOf_NonClaudeOrMissingPid_IsNull()
    {
        Assert.Null(ClaudeProcessScanner.LaunchDirOf(Environment.ProcessId, AppData));
        Assert.Null(ClaudeProcessScanner.LaunchDirOf(int.MaxValue - 1, AppData));
    }

    [Fact]
    public void ParseMain_NullExeOrCmd_IsNull()
    {
        Assert.Null(ClaudeProcessScanner.ParseMain(4, null, "x", AppData));
        Assert.Null(ClaudeProcessScanner.ParseMain(4, Exe, null, AppData));
    }
}
