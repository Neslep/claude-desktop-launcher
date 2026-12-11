// Graceful-close spike, 2026-12-11. Claude Desktop 19.9903.1.0 (Electron), test profile %APPDATA%\Acc3,
// launched through the claude-desktop.exe alias; protected host profile %APPDATA%\Acc4 was never signalled.
// Criterion: the main process exits within 15 s and the profile reopens without an error.
//   (a) Process.CloseMainWindow()        -> returned true, but the app only hid to the tray. Still alive after 15 s.
//   (b) WM_CLOSE to every top-level window of the pid (sent after (a)) -> hidden windows destroyed, process
//       still alive after 15 s. Electron keeps running in the tray.
//   (c) WM_QUERYENDSESSION + WM_ENDSESSION (lParam = ENDSESSION_CLOSEAPP) to the pid's top-level windows
//       -> main process exited in ~0.1 s, both after (a)+(b) and on its own on a fresh instance.
//       A relaunch right after stayed up 10 s+ with only the normal "Claude" window (no error dialog).
// Chosen: (c). TryCloseAsync uses it; ForceKillTree is the fallback the UI offers when it returns false.
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ClaudeLauncher.Core.Processes;

public static class ClaudeQuitter
{
    private const uint WM_QUERYENDSESSION = 0x0011;
    private const uint WM_ENDSESSION = 0x0016;
    private const nint ENDSESSION_CLOSEAPP = 0x1;
    private const uint SMTO_ABORTIFHUNG = 0x0002;
    private const uint SendTimeoutMs = 2000;

    /// <summary>
    /// Asks the Claude Desktop main process <paramref name="pid"/> to quit the way Windows does at
    /// log-off (WM_QUERYENDSESSION/WM_ENDSESSION to its own top-level windows only). Returns true when
    /// the process has exited within <paramref name="timeout"/> (or was already gone).
    /// </summary>
    public static async Task<bool> TryCloseAsync(int pid, TimeSpan timeout)
    {
        Process proc;
        try { proc = Process.GetProcessById(pid); }
        catch (ArgumentException) { return true; }

        using (proc)
        {
            // One deadline covers both the send phase and the wait for exit.
            var deadline = Stopwatch.StartNew();
            uint RemainingMs() =>
                (uint)Math.Max(0, (timeout - deadline.Elapsed).TotalMilliseconds);
            try
            {
                if (proc.HasExited) return true;

                // Sends block (up to SendTimeoutMs each), so keep them off the caller's (UI) thread.
                await Task.Run(() =>
                {
                    foreach (var hwnd in TopLevelWindows(pid))
                    {
                        if (proc.HasExited || RemainingMs() == 0) break;
                        if (OwnerPid(hwnd) != pid) continue;
                        SendMessageTimeout(hwnd, WM_QUERYENDSESSION, 0, ENDSESSION_CLOSEAPP,
                            SMTO_ABORTIFHUNG, Math.Min(SendTimeoutMs, Math.Max(1, RemainingMs())), out _);
                        // WM_ENDSESSION is sent whatever QUERYENDSESSION answered: the spike showed Claude
                        // quits on ENDSESSION(wParam=1), and a veto/timeout on the query must not stop that.
                        SendMessageTimeout(hwnd, WM_ENDSESSION, 1, ENDSESSION_CLOSEAPP,
                            SMTO_ABORTIFHUNG, Math.Min(SendTimeoutMs, Math.Max(1, RemainingMs())), out _);
                    }
                }).ConfigureAwait(false);

                if (proc.HasExited) return true;
                var left = timeout - deadline.Elapsed;
                if (left <= TimeSpan.Zero) return false;
                using var cts = new CancellationTokenSource(left);
                await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
                return true;
            }
            catch (OperationCanceledException) { return false; }
            catch (InvalidOperationException) { return true; } // exited / handle gone meanwhile
        }
    }

    /// <summary>Kills <paramref name="pid"/> and all its child processes. No-op if it is already gone.</summary>
    public static void ForceKillTree(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            p.Kill(entireProcessTree: true);
            // Kill is asynchronous: wait so the strict re-scan right after does not still see it.
            try { p.WaitForExit(5000); } catch (Exception) { /* gone / access lost: the re-scan decides */ }
        }
        catch (ArgumentException) { /* already gone */ }
        catch (InvalidOperationException) { /* exited meanwhile */ }
        catch (System.ComponentModel.Win32Exception) { /* exiting / access lost meanwhile */ }
        catch (AggregateException) { /* a child in the tree could not be killed (already exiting) */ }
    }

    private static List<nint> TopLevelWindows(int pid)
    {
        var list = new List<nint>();
        EnumWindows((h, _) => { if (OwnerPid(h) == pid) list.Add(h); return true; }, 0);
        return list;
    }

    private static int OwnerPid(nint hwnd)
    {
        GetWindowThreadProcessId(hwnd, out uint p);
        return (int)p;
    }

    private delegate bool EnumWindowsProc(nint hwnd, nint lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc cb, nint lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);

    [DllImport("user32.dll")]
    private static extern nint SendMessageTimeout(nint hwnd, uint msg, nint wParam, nint lParam,
        uint flags, uint timeoutMs, out nint result);
}
