using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ClaudeLauncher.Core.Usage;

public record TokenEntry(string AccessToken, string AccountUuid, long ExpiresAtMs)
{
    /// <summary>Redacts the access token so it never leaks via logs/debug output.</summary>
    public override string ToString() =>
        $"TokenEntry {{ AccountUuid = {AccountUuid}, ExpiresAtMs = {ExpiresAtMs}, AccessToken = *** }}";
}

/// <summary>Parses Claude Desktop's decrypted oauth:tokenCacheV2. Read-only; never logs or persists tokens.</summary>
public static class TokenCacheParser
{
    private const string Host = ":https://api.anthropic.com:";
    private const long MarginMs = 120_000;
    private static readonly Regex KeyRx = new(@"^acct:([0-9a-f-]{36})\|", RegexOptions.Compiled);

    public static TokenEntry? Pick(string decryptedJson, string? lastKnownAccountUuid, long nowMs)
    {
        using var doc = JsonDocument.Parse(decryptedJson);
        if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
        TokenEntry? best = null, preferred = null;
        foreach (var p in doc.RootElement.EnumerateObject())
        {
            var m = KeyRx.Match(p.Name);
            if (!m.Success || p.Value.ValueKind != JsonValueKind.Object) continue;
            var idx = p.Name.IndexOf(Host, StringComparison.Ordinal);
            if (idx < 0) continue;
            var scopes = p.Name[(idx + Host.Length)..].Split(' ');
            if (!scopes.Contains("user:profile")) continue;
            if (!p.Value.TryGetProperty("token", out var t) || t.ValueKind != JsonValueKind.String
                || string.IsNullOrEmpty(t.GetString())) continue;
            if (!p.Value.TryGetProperty("expiresAt", out var e) || !e.TryGetInt64(out var exp)) continue;
            if (exp <= nowMs + MarginMs) continue;
            var entry = new TokenEntry(t.GetString()!, m.Groups[1].Value, exp);
            if (best is null || exp > best.ExpiresAtMs) best = entry;
            if (lastKnownAccountUuid is not null &&
                string.Equals(entry.AccountUuid, lastKnownAccountUuid, StringComparison.OrdinalIgnoreCase)
                && (preferred is null || exp > preferred.ExpiresAtMs)) preferred = entry;
        }
        return preferred ?? best;
    }

    /// <summary>Returns null when no tokenCacheV2 exists; throws on read/decrypt/parse failure.</summary>
    public static TokenEntry? ReadFromDataDir(string dataDir, long nowMs)
    {
        using var cfg = JsonDocument.Parse(File.ReadAllText(Path.Combine(dataDir, "config.json")));
        if (!cfg.RootElement.TryGetProperty("oauth:tokenCacheV2", out var blobEl)
            || blobEl.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(blobEl.GetString()))
            return null;
        string? last = cfg.RootElement.TryGetProperty("lastKnownAccountUuid", out var l) && l.ValueKind == JsonValueKind.String
            ? l.GetString() : null;
        var key = ChromiumDecryptor.ReadKey(Path.Combine(dataDir, "Local State"));
        try
        {
            var json = Encoding.UTF8.GetString(ChromiumDecryptor.DecryptV10(key, Convert.FromBase64String(blobEl.GetString()!)));
            return Pick(json, last, nowMs);
        }
        finally { Array.Clear(key); }
    }
}
