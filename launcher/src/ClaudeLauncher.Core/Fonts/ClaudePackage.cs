using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ClaudeLauncher.Core.Fonts;

/// <summary>Finds the installed Claude Desktop MSIX package folder from the per-user AppModel repository
/// (fast registry read; no <c>Get-AppxPackage</c>).</summary>
public static class ClaudePackage
{
    private const string PackagesKey =
        @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";
    private static readonly Regex NameRx = new(@"^Claude_(\d+(?:\.\d+){3})_[^_]+__", RegexOptions.CultureInvariant);

    /// <summary><c>PackageRootFolder</c> of the newest <c>Claude_*</c> package whose app.asar exists; null if none.</summary>
    public static string? RootFolder()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PackagesKey);
            if (key is null) return null;
            var candidates = new List<(Version Ver, string Root)>();
            foreach (var name in key.GetSubKeyNames())
            {
                var m = NameRx.Match(name);
                if (!m.Success || !Version.TryParse(m.Groups[1].Value, out var ver)) continue;
                using var sub = key.OpenSubKey(name);
                if (sub?.GetValue("PackageRootFolder") is string root && !string.IsNullOrWhiteSpace(root))
                    candidates.Add((ver, root));
            }
            foreach (var c in candidates.OrderByDescending(c => c.Ver))
                if (File.Exists(AsarPath(c.Root))) return c.Root;
            return null;
        }
        catch { return null; }
    }

    public static string AsarPath(string root) => Path.Combine(root, "app", "resources", "app.asar");

    /// <summary>"19.9903.1.0" from "...\Claude_19.9903.1.0_x64__hash"; null if the name doesn't match.</summary>
    public static string? VersionOf(string rootFolder)
    {
        var m = NameRx.Match(Path.GetFileName(rootFolder.TrimEnd('\\', '/')));
        return m.Success ? m.Groups[1].Value : null;
    }
}
