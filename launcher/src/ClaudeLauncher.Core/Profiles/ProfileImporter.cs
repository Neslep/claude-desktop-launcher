using System.IO;
using System.Text.RegularExpressions;

namespace ClaudeLauncher.Core.Profiles;

public static class ProfileImporter
{
    private static readonly string[] Palette = { "#C96442", "#6A8CAF", "#7A9A6B", "#9A7BB0" };
    private static readonly Regex DirRx =
        new("--user-data-dir=(?:\"([^\"]*)\"|(\\S+))", RegexOptions.Compiled);

    public static string? ParseUserDataDir(string arguments)
    {
        if (string.IsNullOrEmpty(arguments)) return null;
        var m = DirRx.Match(arguments);
        if (!m.Success) return null;
        return m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
    }

    public static List<ProfileConfig> FromShortcuts(
        IEnumerable<(string Name, string Target, string Arguments)> lnks)
    {
        var found = new List<(string Name, string Dir)>();
        foreach (var (name, target, args) in lnks)
        {
            if (target is null || !target.EndsWith("claude-desktop.exe", StringComparison.OrdinalIgnoreCase))
                continue;
            var dir = ParseUserDataDir(args ?? "");
            if (dir is null) continue;
            found.Add((name, dir));
        }
        return found
            .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .Select((f, i) => new ProfileConfig(f.Name, f.Dir, Palette[i % Palette.Length]))
            .ToList();
    }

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
