using System.IO;
using System.Text.RegularExpressions;

namespace ClaudeLauncher.Core.Profiles;

public static class ProfileImporter
{
    private static readonly string[] Palette = { "#C96442", "#6A8CAF", "#7A9A6B", "#9A7BB0" };
    // --user-data-dir="C:\x"  |  --user-data-dir=C:\x  |  "--user-data-dir=C:\a b" (ArgumentList quoting)
    private static readonly Regex DirRx =
        new("(?:\"--user-data-dir=([^\"]*)\")|(?:--user-data-dir=(?:\"([^\"]*)\"|(\\S+)))", RegexOptions.Compiled);
    private static readonly Regex QuotedRx = new("\"([^\"]*)\"", RegexOptions.Compiled);

    public static string? ParseUserDataDir(string arguments)
    {
        if (string.IsNullOrEmpty(arguments)) return null;
        var m = DirRx.Match(arguments);
        if (!m.Success) return null;
        for (var g = 1; g <= 3; g++)
            if (m.Groups[g].Success) return m.Groups[g].Value;
        return null;
    }

    /// <summary>
    /// Data dir of a legacy scripts\Setup.ps1 shortcut: <c>wscript.exe "&lt;...\launch.vbs&gt;" "&lt;dataDir&gt;"</c>.
    /// Null when the shortcut is not that shape, or carries a 3rd (config dir) argument — ConfigDir
    /// profiles are not supported by the launcher (spec 7.2).
    /// </summary>
    public static string? ParseLegacyVbs(string target, string arguments)
    {
        if (!target.EndsWith("wscript.exe", StringComparison.OrdinalIgnoreCase)) return null;
        var args = QuotedRx.Matches(arguments ?? "").Select(m => m.Groups[1].Value).ToList();
        if (args.Count != 2) return null;
        if (!args[0].EndsWith("launch.vbs", StringComparison.OrdinalIgnoreCase)) return null;
        return string.IsNullOrWhiteSpace(args[1]) ? null : args[1];
    }

    public static List<ProfileConfig> FromShortcuts(
        IEnumerable<(string Name, string Target, string Arguments)> lnks)
    {
        var found = new List<(string Name, string Dir, bool Alias)>();
        foreach (var (name, target, args) in lnks)
        {
            if (string.IsNullOrEmpty(target)) continue;
            if (target.EndsWith("claude-desktop.exe", StringComparison.OrdinalIgnoreCase))
            {
                var dir = ParseUserDataDir(args ?? "");
                if (dir is not null) found.Add((name, dir, true));
            }
            else if (ParseLegacyVbs(target, args ?? "") is { } legacy)
            {
                found.Add((name, legacy, false));
            }
        }
        // One row per data dir: an old wscript shortcut and a new alias shortcut may both point at it.
        return found
            .GroupBy(f => Normalize(f.Dir), StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(f => f.Alias).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase).First())
            .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .Select((f, i) => new ProfileConfig(f.Name, f.Dir, Palette[i % Palette.Length]))
            .ToList();
    }

    private static string Normalize(string p) => p.Replace('/', '\\').TrimEnd('\\');

    public static List<ProfileConfig> ScanDesktop(string desktopDir)
    {
        var list = new List<(string, string, string)>();
        if (!Directory.Exists(desktopDir)) return FromShortcuts(list);
        var type = Type.GetTypeFromProgID("WScript.Shell");
        if (type is null) return FromShortcuts(list);
        dynamic shell = Activator.CreateInstance(type)!;
        foreach (var file in Directory.GetFiles(desktopDir, "*.lnk"))
        {
            try
            {
                dynamic lnk = shell.CreateShortcut(file);
                list.Add((Path.GetFileNameWithoutExtension(file),
                          (string)(lnk.TargetPath ?? ""), (string)(lnk.Arguments ?? "")));
            }
            catch { /* unreadable shortcut: skip */ }
        }
        return FromShortcuts(list);
    }
}
