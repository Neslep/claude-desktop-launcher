using System.IO;
namespace ClaudeLauncher.Core.Profiles;

public static class DataDirResolver
{
    public static string? Resolve(ProfileConfig p, string appData, string localAppData)
    {
        if (!string.IsNullOrEmpty(p.DataDir)) return p.DataDir;
        if (HasData(p.LaunchDir)) return p.LaunchDir;

        var defaultDir = Path.Combine(appData, "Claude");
        if (string.Equals(Normalize(p.LaunchDir), Normalize(defaultDir), StringComparison.OrdinalIgnoreCase))
        {
            var root = Path.Combine(localAppData, "Claude-Data");
            if (Directory.Exists(root))
            {
                foreach (var d in Directory.GetDirectories(root, "claude_*").OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                    if (HasData(d)) return d;
            }
        }
        return null;
    }

    private static bool HasData(string dir) =>
        !string.IsNullOrEmpty(dir) && Directory.Exists(dir)
        && File.Exists(Path.Combine(dir, "config.json"))
        && File.Exists(Path.Combine(dir, "Local State"));

    private static string Normalize(string p) =>
        p.Replace('/', '\\').TrimEnd('\\');
}
