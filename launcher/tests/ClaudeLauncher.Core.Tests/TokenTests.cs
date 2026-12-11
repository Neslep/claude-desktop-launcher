using System.Security.Cryptography;
using System.Text;
using ClaudeLauncher.Core.Usage;
using Xunit;

namespace ClaudeLauncher.Core.Tests;

public class TokenTests
{
    private const string A = "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa";
    private const string B = "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb";
    private const long Now = 1_800_000_000_000;

    private static string Entry(string acct, string scopes, string? token, long exp) =>
        $"\"acct:{acct}|c:o:https://api.anthropic.com:{scopes}\":{{\"token\":{(token is null ? "null" : $"\"{token}\"")},\"expiresAt\":{exp}}}";

    [Fact]
    public void DecryptV10_RoundTrip()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var nonce = Enumerable.Range(1, 12).Select(i => (byte)i).ToArray();
        var plain = Encoding.UTF8.GetBytes("{\"hello\":\"world\"}");
        var blob = ChromiumDecryptor.EncryptV10ForTest(key, plain, nonce);
        Assert.Equal((byte)'v', blob[0]);
        Assert.Equal(3 + 12 + plain.Length + 16, blob.Length);
        Assert.Equal(plain, ChromiumDecryptor.DecryptV10(key, blob));
    }

    [Fact]
    public void DecryptV10_BadPrefix_Throws()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var blob = ChromiumDecryptor.EncryptV10ForTest(key, new byte[] { 1, 2, 3 }, new byte[12]);
        blob[1] = (byte)'2';
        Assert.Throws<FormatException>(() => ChromiumDecryptor.DecryptV10(key, blob));
        Assert.Throws<FormatException>(() => ChromiumDecryptor.DecryptV10(key, new byte[30]));
    }

    [Fact]
    public void Pick_PrefersLastKnownAccount()
    {
        var json = "{" + Entry(A, "user:profile user:inference", "tokA", Now + 3_600_000) + "," +
                   Entry(B, "user:profile user:inference", "tokB", Now + 18_000_000) + "}";
        var e = TokenCacheParser.Pick(json, A, Now);
        Assert.NotNull(e);
        Assert.Equal(A, e!.AccountUuid);
        Assert.Equal("tokA", e.AccessToken);
        Assert.Equal(Now + 3_600_000, e.ExpiresAtMs);
    }

    [Fact]
    public void Pick_SkipsExpiredAndNoProfileScope()
    {
        var json = "{" + Entry(A, "user:profile", "tokA", Now + 60_000) + "," +   // within 120s margin
                   Entry(B, "user:inference", "tokB", Now + 18_000_000) + "}";
        Assert.Null(TokenCacheParser.Pick(json, null, Now));
    }

    [Fact]
    public void Pick_NoLastKnown_TakesLatestExpiry()
    {
        var json = "{" + Entry(A, "user:profile", "tokA", Now + 3_600_000) + "," +
                   Entry(B, "user:profile", "tokB", Now + 18_000_000) + "}";
        Assert.Equal(B, TokenCacheParser.Pick(json, null, Now)!.AccountUuid);
        // lastKnown that is not valid falls back to latest expiry
        Assert.Equal(B, TokenCacheParser.Pick(json, "cccccccc-cccc-cccc-cccc-cccccccccccc", Now)!.AccountUuid);
    }

    [Fact]
    public void ReadFromDataDir_MissingCache_ReturnsNull()
    {
        var dir = Path.Combine(Path.GetTempPath(), "cl-tok-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "config.json"), "{\"lastKnownAccountUuid\":\"x\"}");
            Assert.Null(TokenCacheParser.ReadFromDataDir(dir, Now));
        }
        finally { Directory.Delete(dir, true); }
    }
}
