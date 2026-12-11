using System.IO;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("ClaudeLauncher.Core.Tests")]

namespace ClaudeLauncher.Core;

public static class Paths
{
    public static string LocalAppData =>
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    public static string AppData =>
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    public static string UserProfile =>
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public static string AliasExe =>
        Path.Combine(LocalAppData, "Microsoft", "WindowsApps", "claude-desktop.exe");
    public static string LauncherDataDir => Path.Combine(LocalAppData, "ClaudeLauncher");
    public static string SyncScript =>
        Path.Combine(UserProfile, ".claude", "skills", "claude-session-sync", "scripts", "sync-sessions.ps1");
    /// <summary>Where sync-sessions.ps1 keeps its backups (and sync-state.json).</summary>
    public static string SyncBackupsDir => Path.Combine(UserProfile, "claude-sessions-backups");
    public static string SyncStateFile => Path.Combine(SyncBackupsDir, "sync-state.json");
    /// <summary>The installed launcher exe (Install-Launcher.ps1).</summary>
    public static string InstalledExe =>
        Path.Combine(UserProfile, "ClaudeProfiles", "bin", "ClaudeLauncher.exe");
    public static string CliVersionsDir =>
        Path.Combine(UserProfile, ".local", "share", "claude", "versions");
}
