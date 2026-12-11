using System.IO;
using System.Management;
using ClaudeLauncher.Core.Profiles;

namespace ClaudeLauncher.Core.Processes;

/// <summary>A running Claude Desktop main (browser) process and the profile dir it was launched with.</summary>
public record ClaudeProc(int Pid, string LaunchDir);

/// <summary>One raw WMI Win32_Process row (path / command line are null when unreadable).</summary>
public record ProcRow(int Pid, string? ExePath, string? CmdLine);

/// <summary>The scan could not tell whether Claude is running (strict mode only).</summary>
public class ClaudeScanException : Exception
{
    public ClaudeScanException(string message, Exception? inner = null) : base(message, inner) { }
}

public static class ClaudeProcessScanner
{
    /// <summary>
    /// Returns the main Claude Desktop process described by the given WMI fields, or null when the
    /// process is a child (renderer/gpu/utility: has <c>--type=</c>), the embedded Claude Code CLI
    /// (also named claude.exe but not under <c>\WindowsApps\Claude_</c>), or unreadable.
    /// </summary>
    public static ClaudeProc? ParseMain(int pid, string? exePath, string? cmdLine, string appData)
    {
        if (string.IsNullOrEmpty(exePath) || cmdLine is null) return null;
        // Started from a shortcut → the versioned package exe; started by Process.Start on the
        // execution alias (the launcher's Mở) → WMI reports the alias path itself.
        var packaged = exePath.IndexOf(@"\WindowsApps\Claude_", StringComparison.OrdinalIgnoreCase) >= 0
                       && exePath.EndsWith(@"\Claude.exe", StringComparison.OrdinalIgnoreCase);
        var viaAlias = exePath.EndsWith(@"\Microsoft\WindowsApps\claude-desktop.exe", StringComparison.OrdinalIgnoreCase);
        if (!packaged && !viaAlias) return null;
        if (cmdLine.Contains("--type=", StringComparison.OrdinalIgnoreCase)) return null;

        var dir = ProfileImporter.ParseUserDataDir(cmdLine) ?? Path.Combine(appData, "Claude");
        return new ClaudeProc(pid, dir);
    }

    /// <summary>
    /// Turns raw <c>Claude.exe</c>/<c>claude-desktop.exe</c> rows into main Claude Desktop processes.
    /// Strict (safety gates): a row whose path or command line is unreadable (e.g. an elevated Claude)
    /// cannot be classified, so it throws — "cannot tell" must block, never count as "not running".
    /// Readable non-main rows (renderers, the embedded Claude Code CLI) are ignored in both modes.
    /// </summary>
    public static IReadOnlyList<ClaudeProc> Classify(IEnumerable<ProcRow> rows, string appData, bool strict)
    {
        var result = new List<ClaudeProc>();
        foreach (var r in rows)
        {
            if (string.IsNullOrEmpty(r.ExePath) || r.CmdLine is null)
            {
                if (strict)
                    throw new ClaudeScanException(
                        $"Không đọc được thông tin một tiến trình Claude (pid {r.Pid}), nên chưa đồng bộ. " +
                        "Có thể Claude Desktop hoặc Claude Code CLI (claude.exe) đang chạy với quyền Administrator, " +
                        "hoặc do một người dùng Windows khác mở. " +
                        "Hãy tự thoát mọi cửa sổ Claude (kể cả ở khay hệ thống và trong cửa sổ dòng lệnh) rồi đồng bộ lại.");
                continue;
            }
            var p = ParseMain(r.Pid, r.ExePath, r.CmdLine, appData);
            if (p is not null) result.Add(p);
        }
        return result;
    }

    /// <summary>Lists every running Claude Desktop main process (one per open profile).
    /// Lenient: WMI failures and unreadable rows are skipped — fine for display, never for safety gates.</summary>
    public static IReadOnlyList<ClaudeProc> Scan(string appData)
    {
        try { return Classify(QueryRows(), appData, strict: false); }
        catch (Exception) { return Array.Empty<ClaudeProc>(); } // WMI unavailable: report nothing running
    }

    /// <summary>Strict variant for safety gates (sync): a WMI failure or an unreadable Claude row throws
    /// <see cref="ClaudeScanException"/>, so "could not tell" is never mistaken for "nothing running".</summary>
    public static IReadOnlyList<ClaudeProc> ScanStrict(string appData)
    {
        List<ProcRow> rows;
        try { rows = QueryRows(); }
        catch (Exception ex)
        {
            throw new ClaudeScanException("Không kiểm tra được Claude nào đang chạy (WMI lỗi), nên chưa đồng bộ. Thử lại sau.", ex);
        }
        return Classify(rows, appData, strict: true);
    }

    private static List<ProcRow> QueryRows()
    {
        var rows = new List<ProcRow>();
        using var searcher = new ManagementObjectSearcher(
            "SELECT ProcessId, ExecutablePath, CommandLine FROM Win32_Process WHERE Name='Claude.exe' OR Name='claude-desktop.exe'");
        using var items = searcher.Get();
        foreach (ManagementObject mo in items)
            using (mo)
                rows.Add(new ProcRow(Convert.ToInt32(mo["ProcessId"]), mo["ExecutablePath"] as string, mo["CommandLine"] as string));
        return rows;
    }

    /// <summary>
    /// Re-reads the live exe path and command line of <paramref name="pid"/> and returns its launch dir,
    /// or null if the process is gone, unreadable, or not a main Claude Desktop process.
    /// Call it right before <see cref="ClaudeQuitter.TryCloseAsync"/> / <see cref="ClaudeQuitter.ForceKillTree"/>
    /// to verify the pid still belongs to the intended profile.
    /// </summary>
    public static string? LaunchDirOf(int pid, string appData)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                $"SELECT ProcessId, ExecutablePath, CommandLine FROM Win32_Process WHERE ProcessId={pid}");
            using var items = searcher.Get();
            foreach (ManagementObject mo in items)
                using (mo)
                    return ParseMain(pid, mo["ExecutablePath"] as string, mo["CommandLine"] as string, appData)?.LaunchDir;
        }
        catch (Exception) { }
        return null;
    }
}
