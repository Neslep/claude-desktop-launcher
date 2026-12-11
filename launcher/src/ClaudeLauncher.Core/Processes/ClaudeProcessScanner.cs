using System.IO;
using System.Management;
using ClaudeLauncher.Core.Profiles;

namespace ClaudeLauncher.Core.Processes;

/// <summary>A running Claude Desktop main (browser) process and the profile dir it was launched with.</summary>
public record ClaudeProc(int Pid, string LaunchDir);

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

    /// <summary>Lists every running Claude Desktop main process (one per open profile).</summary>
    public static IReadOnlyList<ClaudeProc> Scan(string appData)
    {
        var result = new List<ClaudeProc>();
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT ProcessId, ExecutablePath, CommandLine FROM Win32_Process WHERE Name='Claude.exe'");
            using var items = searcher.Get();
            foreach (ManagementObject mo in items)
            {
                using (mo)
                {
                    var pid = Convert.ToInt32(mo["ProcessId"]);
                    var p = ParseMain(pid, mo["ExecutablePath"] as string, mo["CommandLine"] as string, appData);
                    if (p is not null) result.Add(p);
                }
            }
        }
        catch (Exception) { /* WMI unavailable: report nothing running */ }
        return result;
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
