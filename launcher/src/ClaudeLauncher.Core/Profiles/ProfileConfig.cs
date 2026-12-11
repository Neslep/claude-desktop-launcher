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
        return JsonSerializer.Deserialize<List<ProfileConfig>>(File.ReadAllText(path), Options)
               ?? new List<ProfileConfig>();
    }

    public static void Save(string path, IReadOnlyList<ProfileConfig> profiles)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(path, JsonSerializer.Serialize(profiles, Options));
    }
}
