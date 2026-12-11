using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClaudeLauncher.Core.Profiles;

public record ProfileConfig(string Name, string LaunchDir, string Color, string? DataDir = null);

public static class ProfileStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static List<ProfileConfig> Load(string path)
    {
        if (!File.Exists(path)) return new List<ProfileConfig>();
        var list = JsonSerializer.Deserialize<List<ProfileConfig>>(File.ReadAllText(path), Options)
                   ?? new List<ProfileConfig>();
        // Hand-edited paths may use %APPDATA% etc.; expand once here so every consumer (launch, scan match,
        // DataDirResolver) sees the same absolute path. DataDir stays null when it is null.
        return list.Select(p => p with
        {
            LaunchDir = Expand(p.LaunchDir),
            DataDir = p.DataDir is null ? null : Expand(p.DataDir),
        }).ToList();
    }

    private static string Expand(string s) =>
        string.IsNullOrEmpty(s) ? s : Environment.ExpandEnvironmentVariables(s);

    public static void Save(string path, IReadOnlyList<ProfileConfig> profiles)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(path, JsonSerializer.Serialize(profiles, Options));
    }
}
