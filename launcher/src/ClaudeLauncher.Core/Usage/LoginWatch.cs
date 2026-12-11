using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ClaudeLauncher.Core.Usage;

/// <summary>Cheap, read-only view of a profile's login state from its <c>config.json</c>, used to notice sign-in,
/// sign-out and account switches without polling the API. Never decrypts anything; the fingerprint holds only a short
/// hash of the (already encrypted) token blob, kept in memory.</summary>
public static class LoginWatch
{
    /// <summary>"<lastKnownAccountUuid>|<hash of oauth:tokenCacheV2 or none>"; null when config.json is missing or
    /// unreadable (e.g. mid-write) so callers can skip that round.</summary>
    public static string? Fingerprint(string dataDir)
    {
        try
        {
            using var cfg = JsonDocument.Parse(File.ReadAllText(Path.Combine(dataDir, "config.json")));
            var root = cfg.RootElement;
            var last = root.TryGetProperty("lastKnownAccountUuid", out var l) && l.ValueKind == JsonValueKind.String
                ? l.GetString() : "";
            var blob = Blob(root);
            var tok = blob is null ? "none" : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(blob)), 0, 8);
            return $"{last}|{tok}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    /// <summary>True when config.json holds a token cache (signed in, possibly expired); false when there is none
    /// (signed out or never signed in). Throws like File.ReadAllText when config.json cannot be read.</summary>
    public static bool HasTokenCache(string dataDir)
    {
        using var cfg = JsonDocument.Parse(File.ReadAllText(Path.Combine(dataDir, "config.json")));
        return Blob(cfg.RootElement) is not null;
    }

    private static string? Blob(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty("oauth:tokenCacheV2", out var b)
        && b.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(b.GetString()) ? b.GetString() : null;
}
