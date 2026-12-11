using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClaudeLauncher.Core.Usage;

/// <summary>usage-cache.json: readings keyed by LaunchDir (case-insensitive). Never contains tokens.</summary>
public static class UsageCache
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Missing or unreadable file → empty dictionary.</summary>
    public static Dictionary<string, UsageReading> Load(string path)
    {
        var result = new Dictionary<string, UsageReading>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!File.Exists(path)) return result;
            var raw = JsonSerializer.Deserialize<Dictionary<string, UsageReading>>(File.ReadAllText(path), Options);
            if (raw is not null)
                foreach (var (k, v) in raw)
                    if (v is not null && !string.IsNullOrEmpty(v.AccountUuid)) result[k] = v;
        }
        catch { /* corrupt cache is treated as empty */ }
        return result;
    }

    /// <summary>Writes atomically (temp file + move).</summary>
    public static void Save(string path, IReadOnlyDictionary<string, UsageReading> byLaunchDir)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(byLaunchDir, Options));
        File.Move(tmp, path, overwrite: true);
    }
}
