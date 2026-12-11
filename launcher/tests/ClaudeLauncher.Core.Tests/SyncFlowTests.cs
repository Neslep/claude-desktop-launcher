using ClaudeLauncher.Core.Processes;
using ClaudeLauncher.Core.Sync;
using Xunit;

namespace ClaudeLauncher.Core.Tests;

public class SyncFlowTests
{
    private static readonly string[] InSyncPreview =
    {
        "=== PLAN for A\\x : add 0, update 0, delete 0, conflicts 0 ===",
        "REPORT ONLY - nothing was changed.",
    };

    private static readonly string[] ChangesPreview =
    {
        "=== PLAN for A\\x : add 1, update 0, delete 1, conflicts 0 ===",
        "  ADD    Phiên mới  [scratch -> This computer]",
        "  DELETE Phiên cũ",
        "REPORT ONLY - nothing was changed.",
    };

    private static readonly string[] ApplyOutput =
    {
        "Applied.",
        "INTEGRITY OK",
        "  Backups: C:\\backups\\2026-12-11",
    };

    private sealed class FakeUi : ISyncUi
    {
        public bool QuitAnswer = true;
        public bool ForceAnswer = true;
        public bool ApplyAnswer = true;
        public readonly List<string> Calls = new();
        public IReadOnlyList<string>? QuitNames;
        public SyncPlan? ShownPlan;
        public SyncApplyResult? Result;
        public string? Error;
        public Action? OnConfirmApply;

        public Task<bool> ConfirmQuitAsync(IReadOnlyList<string> runningNames)
        {
            Calls.Add("ConfirmQuit"); QuitNames = runningNames; return Task.FromResult(QuitAnswer);
        }
        public Task<bool> ConfirmForceAsync(string name) { Calls.Add("ConfirmForce:" + name); return Task.FromResult(ForceAnswer); }
        public Task<bool> ConfirmApplyAsync(SyncPlan plan) { Calls.Add("ConfirmApply"); ShownPlan = plan; OnConfirmApply?.Invoke(); return Task.FromResult(ApplyAnswer); }
        public void ShowInSync() => Calls.Add("InSync");
        public void ShowResult(SyncApplyResult r) { Calls.Add("Result"); Result = r; }
        public void ShowError(string message) { Calls.Add("Error"); Error = message; }
        public IReadOnlyList<string>? FailedOutput;
        public void ShowApplyFailed(string message, IReadOnlyList<string> output)
        {
            Calls.Add("ApplyFailed"); Error = message; FailedOutput = output;
        }
    }

    private sealed class Harness
    {
        public readonly FakeUi Ui = new();
        public List<ClaudeProc> Running = new();
        public bool CloseSucceeds = true;
        public bool KillSucceeds = true;
        public string[] Preview = ChangesPreview;
        public int ApplyCalls;
        public Func<IReadOnlyList<string>>? ApplyFunc;
        public int PreviewCalls;
        public readonly List<int> Closed = new();
        public readonly List<int> Killed = new();

        public SyncFlow Build() => new(
            scan: () => Running.ToList(),
            tryClose: (pid, timeout) =>
            {
                Assert.Equal(TimeSpan.FromSeconds(15), timeout);
                Closed.Add(pid);
                if (CloseSucceeds) Running.RemoveAll(p => p.Pid == pid);
                return Task.FromResult(CloseSucceeds);
            },
            forceKill: pid =>
            {
                Killed.Add(pid);
                if (KillSucceeds) Running.RemoveAll(p => p.Pid == pid);
            },
            preview: () => { PreviewCalls++; return Task.FromResult<IReadOnlyList<string>>(Preview); },
            apply: () =>
            {
                ApplyCalls++;
                return ApplyFunc is null
                    ? Task.FromResult<IReadOnlyList<string>>(ApplyOutput)
                    : Task.Run(() => ApplyFunc());
            },
            nameOf: dir => dir.EndsWith("Acc4") ? "Claude 4" : "Claude 1",
            ui: Ui);
    }

    [Fact]
    public async Task SyncFlow_ClaudeStillRunning_DoesNotApply()
    {
        var h = new Harness { CloseSucceeds = false };
        h.Ui.ForceAnswer = false;
        h.Running.Add(new ClaudeProc(42, @"C:\x\Acc4"));

        await h.Build().RunAsync();

        Assert.Equal(new[] { 42 }, h.Closed);
        Assert.Contains("ConfirmForce:Claude 4", h.Ui.Calls);
        Assert.Empty(h.Killed);
        Assert.Equal(0, h.PreviewCalls);
        Assert.Equal(0, h.ApplyCalls);
        Assert.Equal("Error", h.Ui.Calls[^1]);
    }

    [Fact]
    public async Task SyncFlow_ForceKillLeavesProcess_ShowsErrorAndDoesNotApply()
    {
        var h = new Harness { CloseSucceeds = false, KillSucceeds = false };
        h.Running.Add(new ClaudeProc(42, @"C:\x\Acc4"));

        await h.Build().RunAsync();

        Assert.Equal(new[] { 42 }, h.Killed);
        Assert.Equal(0, h.ApplyCalls);
        Assert.Equal("Error", h.Ui.Calls[^1]);
    }

    [Fact]
    public async Task SyncFlow_UserDeclinesQuit_DoesNotApply()
    {
        var h = new Harness();
        h.Ui.QuitAnswer = false;
        h.Running.Add(new ClaudeProc(1, @"C:\x\Claude"));
        h.Running.Add(new ClaudeProc(4, @"C:\x\Acc4"));

        await h.Build().RunAsync();

        Assert.Equal(new[] { "Claude 1", "Claude 4" }, h.Ui.QuitNames);
        Assert.Empty(h.Closed);
        Assert.Empty(h.Killed);
        Assert.Equal(0, h.PreviewCalls);
        Assert.Equal(0, h.ApplyCalls);
        Assert.Equal(new[] { "ConfirmQuit" }, h.Ui.Calls);
    }

    [Fact]
    public async Task SyncFlow_InSync_DoesNotAskApply()
    {
        var h = new Harness { Preview = InSyncPreview };

        await h.Build().RunAsync();

        Assert.Equal(new[] { "InSync" }, h.Ui.Calls);
        Assert.Equal(0, h.ApplyCalls);
    }

    [Fact]
    public async Task SyncFlow_HappyPath_AppliesAndShowsResult()
    {
        var h = new Harness();
        h.Running.Add(new ClaudeProc(4, @"C:\x\Acc4"));

        await h.Build().RunAsync();

        Assert.Equal(new[] { 4 }, h.Closed);
        Assert.Equal(new[] { "ConfirmQuit", "ConfirmApply", "Result" }, h.Ui.Calls);
        Assert.Equal(2, h.Ui.ShownPlan!.TotalChanges);
        Assert.Equal(new[] { "Phiên cũ" }, h.Ui.ShownPlan.DeletedTitles);
        Assert.Equal(1, h.ApplyCalls);
        Assert.True(h.Ui.Result!.IntegrityOk);
        Assert.Equal(@"C:\backups\2026-12-11", h.Ui.Result.BackupPath);
    }

    [Fact]
    public async Task SyncFlow_UserDeclinesApply_DoesNotApply()
    {
        var h = new Harness();
        h.Ui.ApplyAnswer = false;

        await h.Build().RunAsync();

        Assert.Equal(new[] { "ConfirmApply" }, h.Ui.Calls);
        Assert.Equal(0, h.ApplyCalls);
    }

    [Fact]
    public async Task SyncFlow_ClaudeReopenedBeforeApply_DoesNotApply()
    {
        var h = new Harness();
        h.Ui.OnConfirmApply = () => h.Running.Add(new ClaudeProc(7, @"C:\x\Claude"));

        await h.Build().RunAsync();

        Assert.Equal(0, h.ApplyCalls);
        Assert.Equal("Error", h.Ui.Calls[^1]);
        Assert.Contains("Claude 1", h.Ui.Error);
    }

    [Fact]
    public async Task SyncFlow_PreviewParseError_ShowsError()
    {
        var h = new Harness { Preview = new[] { "garbage", "no plan here" } };

        await h.Build().RunAsync();

        Assert.Equal(new[] { "Error" }, h.Ui.Calls);
        Assert.False(string.IsNullOrWhiteSpace(h.Ui.Error));
        Assert.Equal(0, h.ApplyCalls);
    }

    [Fact]
    public async Task SyncFlow_ScanThrows_ShowsErrorAndDoesNotApply()
    {
        // Strict scan failing (e.g. WMI down) must fail closed: no close, no preview, no apply.
        var h = new Harness();
        var closed = 0;
        var flow = new SyncFlow(
            scan: () => throw new System.Runtime.InteropServices.COMException("WMI unavailable"),
            tryClose: (_, _) => { closed++; return Task.FromResult(true); },
            forceKill: _ => closed++,
            preview: () => { h.PreviewCalls++; return Task.FromResult<IReadOnlyList<string>>(ChangesPreview); },
            apply: () => { h.ApplyCalls++; return Task.FromResult<IReadOnlyList<string>>(ApplyOutput); },
            nameOf: d => d,
            ui: h.Ui);

        await flow.RunAsync();

        Assert.Equal(new[] { "Error" }, h.Ui.Calls);
        Assert.Equal(0, closed);
        Assert.Equal(0, h.PreviewCalls);
        Assert.Equal(0, h.ApplyCalls);
    }

    [Fact]
    public async Task SyncFlow_ScanFailsBeforeApply_DoesNotApply()
    {
        var h = new Harness();
        var calls = 0;
        var flow = new SyncFlow(
            scan: () => ++calls == 1 ? Array.Empty<ClaudeProc>() : throw new System.Runtime.InteropServices.COMException("WMI"),
            tryClose: (_, _) => Task.FromResult(true),
            forceKill: _ => { },
            preview: () => Task.FromResult<IReadOnlyList<string>>(ChangesPreview),
            apply: () => { h.ApplyCalls++; return Task.FromResult<IReadOnlyList<string>>(ApplyOutput); },
            nameOf: d => d,
            ui: h.Ui);

        await flow.RunAsync();

        Assert.Equal(new[] { "ConfirmApply", "Error" }, h.Ui.Calls);
        Assert.Equal(0, h.ApplyCalls);
    }

    [Fact]
    public async Task SyncFlow_PreviewThrows_ShowsError()
    {
        var h = new Harness();
        var flow = new SyncFlow(
            scan: () => Array.Empty<ClaudeProc>(),
            tryClose: (_, _) => Task.FromResult(true),
            forceKill: _ => { },
            preview: () => throw new InvalidOperationException("boom"),
            apply: () => { h.ApplyCalls++; return Task.FromResult<IReadOnlyList<string>>(ApplyOutput); },
            nameOf: d => d,
            ui: h.Ui);

        await flow.RunAsync();

        Assert.Equal(new[] { "Error" }, h.Ui.Calls);
        Assert.Contains("boom", h.Ui.Error);
        Assert.Equal(0, h.ApplyCalls);
    }

    [Fact]
    public async Task SyncFlow_ApplyScriptFails_SaysMaybePartialAndKeepsOutput()
    {
        var h = new Harness { ApplyFunc = () => throw new SyncRunException(1, "step 1 done\nboom") };

        await h.Build().RunAsync();

        Assert.Equal(1, h.ApplyCalls);
        Assert.Equal("ApplyFailed", h.Ui.Calls[^1]);
        Assert.Contains("một phần", h.Ui.Error);
        Assert.Contains("claude-sessions-backups", h.Ui.Error);
        Assert.DoesNotContain("Không có gì bị thay đổi", h.Ui.Error);
        Assert.Equal(new[] { "step 1 done", "boom" }, h.Ui.FailedOutput);
    }

    [Fact]
    public async Task SyncFlow_ApplyRefusedBeforeStart_SaysNothingChanged()
    {
        var h = new Harness
        {
            ApplyFunc = () => throw new SyncNotStartedException("Claude 1 đang mở nên không áp dụng. Không có gì bị thay đổi."),
        };

        await h.Build().RunAsync();

        Assert.Equal("Error", h.Ui.Calls[^1]);
        Assert.Contains("Không có gì bị thay đổi", h.Ui.Error);
        Assert.DoesNotContain("một phần", h.Ui.Error);
    }

    [Fact]
    public async Task SyncFlow_ApplyGuardScanFails_SaysNothingChanged()
    {
        var h = new Harness { ApplyFunc = () => throw new ClaudeScanException("WMI lỗi") };

        await h.Build().RunAsync();

        Assert.Equal("Error", h.Ui.Calls[^1]);
        Assert.DoesNotContain("một phần", h.Ui.Error);
    }

    [Fact]
    public async Task SyncFlow_DialogClosedDuringQuit_SignalsNothingMore()
    {
        // Mirrors MainWindow's delegates: once the dialog is closed, tryClose returns false without signalling,
        // forceKill is a no-op, and the closed dialog answers "no" — the remaining queued Claudes are untouched.
        var h = new Harness();
        var closed = false;
        var signalled = new List<int>();
        var killed = new List<int>();
        h.Ui.ForceAnswer = false;
        var running = new List<ClaudeProc> { new(1, @"C:\x\Claude"), new(2, @"C:\x\Acc2"), new(3, @"C:\x\Acc3") };
        var flow = new SyncFlow(
            scan: () => running.ToList(),
            tryClose: (pid, _) =>
            {
                if (closed) return Task.FromResult(false);
                signalled.Add(pid);
                running.RemoveAll(p => p.Pid == pid);
                closed = true; // user closes the dialog right after the first Claude quit
                return Task.FromResult(true);
            },
            forceKill: pid => { if (!closed) killed.Add(pid); },
            preview: () => { h.PreviewCalls++; return Task.FromResult<IReadOnlyList<string>>(ChangesPreview); },
            apply: () => { h.ApplyCalls++; return Task.FromResult<IReadOnlyList<string>>(ApplyOutput); },
            nameOf: d => d,
            ui: h.Ui);

        await flow.RunAsync();

        Assert.Equal(new[] { 1 }, signalled);
        Assert.Empty(killed);
        Assert.Equal(0, h.PreviewCalls);
        Assert.Equal(0, h.ApplyCalls);
        Assert.Equal("Error", h.Ui.Calls[^1]);
    }

    [Fact]
    public async Task SyncFlow_PreviewBlockedByAntivirus_ShowsHint()
    {
        var h = new Harness();
        var flow = new SyncFlow(
            scan: () => Array.Empty<ClaudeProc>(),
            tryClose: (_, _) => Task.FromResult(true),
            forceKill: _ => { },
            preview: () => throw new System.ComponentModel.Win32Exception(5, "Access is denied"),
            apply: () => { h.ApplyCalls++; return Task.FromResult<IReadOnlyList<string>>(ApplyOutput); },
            nameOf: d => d,
            ui: h.Ui);

        await flow.RunAsync();

        Assert.Equal(new[] { "Error" }, h.Ui.Calls);
        Assert.Contains("Kaspersky", h.Ui.Error);
        Assert.Contains("ClaudeLauncher.exe", h.Ui.Error);
    }
}
