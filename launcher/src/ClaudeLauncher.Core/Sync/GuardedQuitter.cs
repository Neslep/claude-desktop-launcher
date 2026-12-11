using ClaudeLauncher.Core.Logging;
using ClaudeLauncher.Core.Processes;

namespace ClaudeLauncher.Core.Sync;

/// <summary>
/// Verify-then-act around <see cref="ClaudeQuitter"/>: a pid is only signalled when its live launch dir
/// (re-read right before acting) still equals the one the user was shown by the last <see cref="Remember"/>ed
/// scan. Otherwise the action is skipped and the pid is treated as already gone; the caller's re-scan
/// decides whether anything is still running.
/// </summary>
public class GuardedQuitter
{
    private readonly Func<int, string?> _launchDirOf;
    private readonly Func<int, TimeSpan, Task<bool>> _tryClose;
    private readonly Action<int> _forceKill;
    private readonly object _gate = new();
    private readonly Dictionary<int, string> _shown = new();

    public GuardedQuitter(Func<int, string?> launchDirOf, Func<int, TimeSpan, Task<bool>> tryClose, Action<int> forceKill)
    {
        _launchDirOf = launchDirOf;
        _tryClose = tryClose;
        _forceKill = forceKill;
    }

    /// <summary>Records what a scan showed (pid → launch dir) and returns the scan unchanged.</summary>
    public IReadOnlyList<ClaudeProc> Remember(IReadOnlyList<ClaudeProc> procs)
    {
        lock (_gate)
        {
            _shown.Clear();
            foreach (var p in procs) _shown[p.Pid] = p.LaunchDir;
        }
        return procs;
    }

    public Task<bool> TryCloseAsync(int pid, TimeSpan timeout) =>
        Verified(pid, "close") ? _tryClose(pid, timeout) : Task.FromResult(true);

    public void ForceKill(int pid)
    {
        if (Verified(pid, "kill")) _forceKill(pid);
    }

    private bool Verified(int pid, string action)
    {
        string? shown;
        lock (_gate) shown = _shown.TryGetValue(pid, out var d) ? d : null;
        var live = _launchDirOf(pid);
        if (shown is not null && live is not null && SameDir(shown, live)) return true;
        Log.Write($"quit guard: skipped {action} of pid {pid} (shown={(shown is null ? "no" : "yes")}, live={(live is null ? "gone" : "other")})");
        return false;
    }

    public static bool SameDir(string a, string b) =>
        string.Equals(Norm(a), Norm(b), StringComparison.OrdinalIgnoreCase);

    private static string Norm(string p) => p.Replace('/', '\\').TrimEnd('\\');
}
