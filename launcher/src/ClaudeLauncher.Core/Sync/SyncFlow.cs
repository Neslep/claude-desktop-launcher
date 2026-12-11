using ClaudeLauncher.Core.Processes;

namespace ClaudeLauncher.Core.Sync;

/// <summary>The three user-facing steps of a sync (spec 7.4). Implementations may be called from a
/// non-UI thread only if they marshal themselves; <see cref="SyncFlow"/> resumes on the caller's context.</summary>
public interface ISyncUi
{
    Task<bool> ConfirmQuitAsync(IReadOnlyList<string> runningNames);
    Task<bool> ConfirmForceAsync(string name);
    Task<bool> ConfirmApplyAsync(SyncPlan plan);
    void ShowInSync();
    void ShowResult(SyncApplyResult r);
    void ShowError(string message);
    /// <summary>The apply step failed after the script may have started: changes may be partly applied.
    /// <paramref name="output"/> is whatever the script printed (empty if unknown), for "Xem chi tiết".</summary>
    void ShowApplyFailed(string message, IReadOnlyList<string> output);
}

/// <summary>
/// Quit running Claude → preview → confirm → apply. Apply is never reached while a main Claude
/// Desktop process is running: the scan is repeated after quitting and again right before apply.
/// Every exception ends in <see cref="ISyncUi.ShowError"/>.
/// </summary>
public class SyncFlow
{
    public static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(15);

    private readonly Func<IReadOnlyList<ClaudeProc>> _scan;
    private readonly Func<int, TimeSpan, Task<bool>> _tryClose;
    private readonly Action<int> _forceKill;
    private readonly Func<Task<IReadOnlyList<string>>> _preview;
    private readonly Func<Task<IReadOnlyList<string>>> _apply;
    private readonly Func<string, string> _nameOf;
    private readonly ISyncUi _ui;

    public SyncFlow(Func<IReadOnlyList<ClaudeProc>> scan, Func<int, TimeSpan, Task<bool>> tryClose,
        Action<int> forceKill, Func<Task<IReadOnlyList<string>>> preview, Func<Task<IReadOnlyList<string>>> apply,
        Func<string, string> nameOf, ISyncUi ui)
    {
        _scan = scan;
        _tryClose = tryClose;
        _forceKill = forceKill;
        _preview = preview;
        _apply = apply;
        _nameOf = nameOf;
        _ui = ui;
    }

    // No ConfigureAwait(false): ISyncUi callbacks must come back on the caller's (UI) context.
    public async Task RunAsync()
    {
        try
        {
            var running = await ScanAsync();
            if (running.Count > 0)
            {
                if (!await _ui.ConfirmQuitAsync(Names(running))) return;

                foreach (var p in running)
                {
                    if (await _tryClose(p.Pid, CloseTimeout)) continue;
                    var name = _nameOf(p.LaunchDir);
                    if (!await _ui.ConfirmForceAsync(name))
                    {
                        _ui.ShowError($"{name} vẫn đang mở nên chưa đồng bộ. Không có gì bị thay đổi.");
                        return;
                    }
                    await Task.Run(() => _forceKill(p.Pid));
                }

                var still = await ScanAsync();
                if (still.Count > 0)
                {
                    _ui.ShowError($"{string.Join(", ", Names(still))} vẫn đang chạy nên chưa đồng bộ. Không có gì bị thay đổi.");
                    return;
                }
            }

            var plan = SyncOutputParser.ParsePlan(await _preview());
            if (plan.IsInSync)
            {
                _ui.ShowInSync();
                return;
            }
            if (!await _ui.ConfirmApplyAsync(plan)) return;

            var reopened = await ScanAsync();
            if (reopened.Count > 0)
            {
                _ui.ShowError($"{string.Join(", ", Names(reopened))} vừa được mở lại nên chưa áp dụng. Không có gì bị thay đổi.");
                return;
            }

            IReadOnlyList<string> applied;
            try
            {
                applied = await _apply();
            }
            catch (Exception ex) when (ex is not (SyncNotStartedException or ClaudeScanException))
            {
                // The script may have run part-way: never say "nothing changed" here.
                var output = ex is SyncRunException sre
                    ? sre.Output.Replace("\r", "").Split('\n')
                    : Array.Empty<string>();
                _ui.ShowApplyFailed(SyncErrors.WithHint(
                    $"Lỗi khi áp dụng: {FirstLine(ex.Message)}\n\n" +
                    "Đồng bộ có thể đã được áp dụng một phần. Xem chi tiết, và nếu cần thì khôi phục từ bản sao lưu trong:\n" +
                    Paths.SyncBackupsDir, ex), output);
                return;
            }
            _ui.ShowResult(SyncOutputParser.ParseApply(applied));
        }
        catch (Exception ex)
        {
            _ui.ShowError(SyncErrors.WithHint(ex.Message, ex));
        }
    }

    private static string FirstLine(string s) => s.Split('\n')[0].Trim();

    private Task<IReadOnlyList<ClaudeProc>> ScanAsync() => Task.Run(_scan);

    private List<string> Names(IEnumerable<ClaudeProc> procs) =>
        procs.Select(p => _nameOf(p.LaunchDir)).Distinct().ToList();
}
