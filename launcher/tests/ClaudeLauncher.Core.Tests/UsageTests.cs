using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ClaudeLauncher.Core.Logging;
using ClaudeLauncher.Core.Profiles;
using ClaudeLauncher.Core.Usage;
using Xunit;

namespace ClaudeLauncher.Core.Tests;

public class UsageTests : IDisposable
{
    private const string Acct = "44444444-0000-4000-8000-000000000001";
    private readonly string _tmp;

    public UsageTests()
    {
        _tmp = Path.Combine(Path.GetTempPath(), "cl-usage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tmp);
        Log.FilePath = Path.Combine(_tmp, "launcher.log");
    }

    public void Dispose()
    {
        try { Directory.Delete(_tmp, true); } catch { }
    }

    // ---------- ParseUsage ----------

    [Fact]
    public void ParseUsage_Precise()
    {
        var (pct, resets) = UsageClient.ParseUsage(
            "{\"seven_day\":{\"utilization\":26,\"utilization_precise\":26.8,\"resets_at\":\"2026-12-13T16:59:59.6+00:00\"}}");
        Assert.Equal(26.8, pct);
        Assert.Equal(DateTimeOffset.Parse("2026-12-13T16:59:59.6+00:00"), resets);
    }

    [Fact]
    public void ParseUsage_Fallback()
    {
        var (pct, resets) = UsageClient.ParseUsage("{\"seven_day\":{\"utilization\":64}}");
        Assert.Equal(64, pct);
        Assert.Null(resets);
    }

    [Fact]
    public void ParseUsage_Missing_Throws()
    {
        Assert.Throws<InvalidDataException>(() => UsageClient.ParseUsage("{\"five_hour\":{\"utilization\":1}}"));
        Assert.Throws<InvalidDataException>(() => UsageClient.ParseUsage("{\"seven_day\":null}"));
    }

    // ---------- ParseProfile ----------

    [Fact]
    public void ParseProfile_Ultra()
    {
        var p = UsageClient.ParseProfile(
            "{\"account\":{\"uuid\":\"" + Acct + "\",\"email\":\"claude4@example.com\"},\"organization\":{\"organization_type\":\"claude_max\",\"plan_display_label\":\"Ultra plan\",\"subscription_status\":\"active\"}}",
            Acct);
        Assert.Equal("claude4@example.com", p.Email);
        Assert.Equal("Ultra", p.Plan);
    }

    [Fact]
    public void ParseProfile_ProNoLabel()
    {
        var p = UsageClient.ParseProfile(
            "{\"account\":{\"uuid\":\"" + Acct + "\",\"email\":\"x@y.z\"},\"organization\":{\"organization_type\":\"claude_pro\",\"subscription_status\":\"canceled\"}}",
            Acct);
        Assert.Equal("Pro", p.Plan);
        Assert.Equal("x@y.z", p.Email);
    }

    [Fact]
    public void ParseProfile_MaxNoLabel()
    {
        var p = UsageClient.ParseProfile("{\"organization\":{\"organization_type\":\"claude_max\"}}", Acct);
        Assert.Equal("Max", p.Plan);
        Assert.Null(p.Email);
    }

    [Fact]
    public void ParseProfile_OtherUuid_EmailNull()
    {
        var p = UsageClient.ParseProfile(
            "{\"account\":{\"uuid\":\"bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb\",\"email\":\"other@x.y\"},\"organization\":{\"organization_type\":\"claude_max\",\"plan_display_label\":\"ULTRA PLAN\"}}",
            Acct);
        Assert.Null(p.Email);
        Assert.Equal("ULTRA", p.Plan);
    }

    [Fact]
    public void ParseProfile_UnknownType_PlanNull()
    {
        var p = UsageClient.ParseProfile(
            "{\"account\":{\"uuid\":\"" + Acct + "\",\"email\":\"x@y.z\"},\"organization\":{\"organization_type\":\"team\"}}",
            Acct);
        Assert.Null(p.Plan);
    }

    // ---------- DetectCliVersion ----------

    [Fact]
    public void DetectCliVersion_PicksHighest()
    {
        var v = Path.Combine(_tmp, "versions");
        foreach (var n in new[] { "2.1.341", "2.1.345", "junk", "2.1.99" }) Directory.CreateDirectory(Path.Combine(v, n));
        Assert.Equal("2.1.345", UsageClient.DetectCliVersion(v));
    }

    [Fact]
    public void DetectCliVersion_Empty_Default()
    {
        var v = Path.Combine(_tmp, "empty");
        Directory.CreateDirectory(v);
        Assert.Equal("2.1.337", UsageClient.DetectCliVersion(v));
        Assert.Equal("2.1.337", UsageClient.DetectCliVersion(Path.Combine(_tmp, "missing")));
    }

    // ---------- Cache ----------

    [Fact]
    public void Cache_RoundTrip_HasNoTokenField()
    {
        var path = Path.Combine(_tmp, "usage-cache.json");
        var r = new UsageReading(Acct, "a@b.c", 42.5, DateTimeOffset.Parse("2026-12-13T16:59:59+00:00"),
                                 DateTimeOffset.Parse("2026-12-11T10:00:00+07:00"), "Ultra");
        UsageCache.Save(path, new Dictionary<string, UsageReading> { [@"C:\Users\u\AppData\Roaming\Acc4"] = r });
        var text = File.ReadAllText(path);
        Assert.DoesNotContain("token", text, StringComparison.OrdinalIgnoreCase);
        var back = UsageCache.Load(path);
        Assert.Equal(r, back[@"c:\users\u\appdata\roaming\ACC4"]);   // case-insensitive key
    }

    [Fact]
    public void Cache_MissingOrCorrupt_Empty()
    {
        Assert.Empty(UsageCache.Load(Path.Combine(_tmp, "nope.json")));
        var bad = Path.Combine(_tmp, "bad.json");
        File.WriteAllText(bad, "{not json");
        Assert.Empty(UsageCache.Load(bad));
    }

    [Fact]
    public void TokenEntry_ToString_RedactsToken()
    {
        var s = new TokenEntry("sk-ant-oat01-SECRET", Acct, 1).ToString();
        Assert.DoesNotContain("SECRET", s);
        Assert.Contains(Acct, s);
    }

    // ---------- Service ----------

    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _f;
        public readonly List<HttpRequestMessage> Requests = new();
        public FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> f) => _f = f;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Requests.Add(r);
            return Task.FromResult(_f(r));
        }
    }

    private static HttpResponseMessage Json(string s) =>
        new(HttpStatusCode.OK) { Content = new StringContent(s, Encoding.UTF8, "application/json") };

    /// <summary>Creates a fake Claude data dir whose token cache decrypts with a DPAPI-protected key.</summary>
    private string MakeDataDir(string name, string token)
    {
        var dir = Path.Combine(_tmp, name);
        Directory.CreateDirectory(dir);
        var key = RandomNumberGenerator.GetBytes(32);
        var wrapped = Encoding.ASCII.GetBytes("DPAPI").Concat(
            ProtectedData.Protect(key, null, DataProtectionScope.CurrentUser)).ToArray();
        File.WriteAllText(Path.Combine(dir, "Local State"),
            JsonSerializer.Serialize(new { os_crypt = new { encrypted_key = Convert.ToBase64String(wrapped) } }));
        var exp = DateTimeOffset.UtcNow.AddDays(30).ToUnixTimeMilliseconds();
        var cache = "{\"acct:" + Acct + "|c:o:https://api.anthropic.com:user:profile user:inference\":{\"token\":\"" + token + "\",\"expiresAt\":" + exp + "}}";
        var blob = ChromiumDecryptor.EncryptV10ForTest(key, Encoding.UTF8.GetBytes(cache), RandomNumberGenerator.GetBytes(12));
        File.WriteAllText(Path.Combine(dir, "config.json"),
            JsonSerializer.Serialize(new Dictionary<string, string>
            {
                ["oauth:tokenCacheV2"] = Convert.ToBase64String(blob),
                ["lastKnownAccountUuid"] = Acct,
            }));
        return dir;
    }

    private UsageService Service(FakeHandler h, string cachePath) =>
        new(new UsageClient(new HttpClient(h), "2.1.345"), cachePath, Path.Combine(_tmp, "appdata"), Path.Combine(_tmp, "local"));

    [Fact]
    public async Task Refresh_ApiFails_ReturnsStaleFromCache()
    {
        var dir = MakeDataDir("Acc1", "tok-SECRET-1");
        var cachePath = Path.Combine(_tmp, "usage-cache.json");
        var cached = new UsageReading(Acct, "a@b.c", 33, null, DateTimeOffset.Parse("2026-12-10T08:00:00+00:00"), "Pro");
        UsageCache.Save(cachePath, new Dictionary<string, UsageReading> { [dir] = cached });
        var h = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));

        var r = await Service(h, cachePath).RefreshAsync(new ProfileConfig("Claude 1", dir, "#C96442"), CancellationToken.None);

        Assert.Equal(UsageStatus.Stale, r.Status);
        Assert.Equal(cached, r.Reading);
        Assert.False(string.IsNullOrEmpty(r.Reason));
        Assert.NotEmpty(h.Requests);
        Assert.DoesNotContain("SECRET", File.ReadAllText(Log.FilePath));
    }

    [Fact]
    public async Task Refresh_Api401_ReturnsSignedOut_KeepsCachedIdentity()
    {
        var dir = MakeDataDir("Acc1", "tok-SECRET-1");
        var cachePath = Path.Combine(_tmp, "usage-cache.json");
        var cached = new UsageReading(Acct, "a@b.c", 33, null, DateTimeOffset.Parse("2026-12-10T08:00:00+00:00"), "Pro");
        UsageCache.Save(cachePath, new Dictionary<string, UsageReading> { [dir] = cached });
        var h = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));

        var r = await Service(h, cachePath).RefreshAsync(new ProfileConfig("Claude 1", dir, "#C96442"), CancellationToken.None);

        Assert.Equal(UsageStatus.SignedOut, r.Status);
        Assert.Equal(cached with { SignedOut = true, Email = null, Plan = null }, r.Reading); // old account forgotten
        Assert.True(UsageCache.Load(cachePath)[dir].SignedOut);       // remembered across restarts
    }

    [Fact]
    public async Task Refresh_Usage429_Profile401_IsSignedOut()
    {
        var dir = MakeDataDir("Acc1", "tok-SECRET-1");
        var h = new FakeHandler(req => new HttpResponseMessage(req.RequestUri!.AbsolutePath == "/api/oauth/usage"
            ? HttpStatusCode.TooManyRequests : HttpStatusCode.Unauthorized));

        var r = await Service(h, Path.Combine(_tmp, "usage-cache.json")).RefreshAsync(new ProfileConfig("Claude 1", dir, "#C96442"), CancellationToken.None);

        Assert.Equal(UsageStatus.SignedOut, r.Status);
    }

    [Fact]
    public async Task Refresh_Usage429_ProfileOk_IsJustRateLimited()
    {
        var dir = MakeDataDir("Acc1", "tok-SECRET-1");
        var h = new FakeHandler(req => req.RequestUri!.AbsolutePath == "/api/oauth/usage"
            ? new HttpResponseMessage(HttpStatusCode.TooManyRequests) : Json("{}"));

        var r = await Service(h, Path.Combine(_tmp, "usage-cache.json")).RefreshAsync(new ProfileConfig("Claude 1", dir, "#C96442"), CancellationToken.None);

        Assert.Equal(UsageStatus.Unavailable, r.Status);
        Assert.Contains("429", r.Reason);
    }

    [Fact]
    public async Task Refresh_AfterSignOut_TransientError_StaysSignedOut()
    {
        var dir = MakeDataDir("Acc1", "tok-SECRET-1");
        var cachePath = Path.Combine(_tmp, "usage-cache.json");
        var cached = new UsageReading(Acct, "a@b.c", 33, null, DateTimeOffset.Parse("2026-12-10T08:00:00+00:00"), "Pro", SignedOut: true);
        UsageCache.Save(cachePath, new Dictionary<string, UsageReading> { [dir] = cached });
        var h = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.TooManyRequests));

        var r = await Service(h, cachePath).RefreshAsync(new ProfileConfig("Claude 1", dir, "#C96442"), CancellationToken.None);

        Assert.Equal(UsageStatus.SignedOut, r.Status);
    }

    [Fact]
    public async Task Refresh_AfterSignOut_SuccessClearsIt()
    {
        var dir = MakeDataDir("Acc1", "tok-SECRET-1");
        var cachePath = Path.Combine(_tmp, "usage-cache.json");
        var cached = new UsageReading(Acct, "a@b.c", 33, null, DateTimeOffset.Parse("2026-12-10T08:00:00+00:00"), "Pro", SignedOut: true);
        UsageCache.Save(cachePath, new Dictionary<string, UsageReading> { [dir] = cached });
        var h = new FakeHandler(req => req.RequestUri!.AbsolutePath == "/api/oauth/usage"
            ? Json("{\"seven_day\":{\"utilization\":50}}")
            : new HttpResponseMessage(HttpStatusCode.InternalServerError));

        var r = await Service(h, cachePath).RefreshAsync(new ProfileConfig("Claude 1", dir, "#C96442"), CancellationToken.None);

        Assert.Equal(UsageStatus.Fresh, r.Status);
        Assert.False(r.Reading!.SignedOut);
        Assert.False(UsageCache.Load(cachePath)[dir].SignedOut);
    }

    [Fact]
    public async Task Refresh_NoTokenCache_IsSignedOut_NoHttp()
    {
        var dir = MakeDataDir("Acc1", "tok-SECRET-1");
        File.WriteAllText(Path.Combine(dir, "config.json"), "{\"lastKnownAccountUuid\":\"" + Acct + "\"}");
        var h = new FakeHandler(_ => throw new InvalidOperationException("should not be called"));

        var r = await Service(h, Path.Combine(_tmp, "usage-cache.json")).RefreshAsync(new ProfileConfig("Claude 1", dir, "#C96442"), CancellationToken.None);

        Assert.Equal(UsageStatus.SignedOut, r.Status);
        Assert.Empty(h.Requests);
    }

    [Fact]
    public void LoginWatch_Fingerprint_ChangesOnSignInOutAndSwitch()
    {
        var dir = MakeDataDir("Acc1", "tok-SECRET-1");
        var cfg = Path.Combine(dir, "config.json");
        var signedIn = LoginWatch.Fingerprint(dir);
        Assert.NotNull(signedIn);
        Assert.DoesNotContain("SECRET", signedIn);

        File.WriteAllText(cfg, "{\"lastKnownAccountUuid\":\"" + Acct + "\",\"windowSize\":1}");
        var signedOut = LoginWatch.Fingerprint(dir);
        Assert.NotEqual(signedIn, signedOut);
        Assert.False(LoginWatch.HasTokenCache(dir));

        File.WriteAllText(cfg, "{\"lastKnownAccountUuid\":\"" + Acct + "\",\"windowSize\":2}");
        Assert.Equal(signedOut, LoginWatch.Fingerprint(dir)); // unrelated settings don't count

        File.WriteAllText(cfg, "{\"lastKnownAccountUuid\":\"other\"}");
        Assert.NotEqual(signedOut, LoginWatch.Fingerprint(dir)); // account switch

        File.WriteAllText(cfg, "{ half-written");
        Assert.Null(LoginWatch.Fingerprint(dir));
    }

    [Fact]
    public async Task Refresh_Api401_NoCache_StillSignedOut()
    {
        var dir = MakeDataDir("Acc1", "tok-SECRET-1");
        var h = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));

        var r = await Service(h, Path.Combine(_tmp, "usage-cache.json")).RefreshAsync(new ProfileConfig("Claude 1", dir, "#C96442"), CancellationToken.None);

        Assert.Equal(UsageStatus.SignedOut, r.Status);
        Assert.Null(r.Reading);
    }

    [Fact]
    public async Task Refresh_NoCache_ReturnsUnavailable()
    {
        var dir = MakeDataDir("Acc2", "tok-SECRET-2");
        var h = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));

        var r = await Service(h, Path.Combine(_tmp, "usage-cache.json"))
            .RefreshAsync(new ProfileConfig("Claude 2", dir, "#C96442"), CancellationToken.None);

        Assert.Equal(UsageStatus.Unavailable, r.Status);
        Assert.Null(r.Reading);
        Assert.False(string.IsNullOrEmpty(r.Reason));
    }

    [Fact]
    public async Task Refresh_NoDataDir_ReturnsUnavailable_NoHttp()
    {
        var h = new FakeHandler(_ => throw new InvalidOperationException("should not be called"));
        var r = await Service(h, Path.Combine(_tmp, "usage-cache.json"))
            .RefreshAsync(new ProfileConfig("Claude X", Path.Combine(_tmp, "missing"), "#C96442"), CancellationToken.None);
        Assert.Equal(UsageStatus.Unavailable, r.Status);
        Assert.Empty(h.Requests);
    }

    [Fact]
    public async Task Refresh_Success_FreshAndCached()
    {
        var dir = MakeDataDir("Acc3", "tok-SECRET-3");
        var cachePath = Path.Combine(_tmp, "usage-cache.json");
        var h = new FakeHandler(req => req.RequestUri!.AbsolutePath switch
        {
            "/api/oauth/usage" => Json("{\"seven_day\":{\"utilization\":26,\"utilization_precise\":26.8,\"resets_at\":\"2026-12-13T16:59:59.6+00:00\"}}"),
            "/api/oauth/profile" => Json("{\"account\":{\"uuid\":\"" + Acct + "\",\"email\":\"claude4@example.com\"},\"organization\":{\"organization_type\":\"claude_max\",\"plan_display_label\":\"Ultra plan\"}}"),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        });

        var r = await Service(h, cachePath).RefreshAsync(new ProfileConfig("Claude 3", dir, "#C96442"), CancellationToken.None);

        Assert.Equal(UsageStatus.Fresh, r.Status);
        Assert.Equal(26.8, r.Reading!.UsedPct);
        Assert.Equal("claude4@example.com", r.Reading.Email);
        Assert.Equal("Ultra", r.Reading.Plan);
        Assert.Equal(Acct, r.Reading.AccountUuid);

        var usageReq = h.Requests.First(q => q.RequestUri!.AbsolutePath == "/api/oauth/usage");
        Assert.Equal("https://api.anthropic.com/api/oauth/usage?cedar_ember=1&skip_spend=1", usageReq.RequestUri!.ToString());
        Assert.Equal("Bearer", usageReq.Headers.Authorization!.Scheme);
        Assert.Equal("tok-SECRET-3", usageReq.Headers.Authorization.Parameter);
        Assert.Equal("oauth-2025-04-20", usageReq.Headers.GetValues("anthropic-beta").Single());
        Assert.Equal("claude-cli/2.1.345 (external, cli)", string.Join(" ", usageReq.Headers.GetValues("User-Agent")));
        Assert.All(h.Requests, q => Assert.Equal("api.anthropic.com", q.RequestUri!.Host));

        var saved = File.ReadAllText(cachePath);
        Assert.DoesNotContain("SECRET", saved);
        Assert.Equal(26.8, UsageCache.Load(cachePath)[dir].UsedPct);
    }

    [Fact]
    public async Task Refresh_ProfileFails_KeepsCachedEmailAndPlan()
    {
        var dir = MakeDataDir("Acc4", "tok-SECRET-4");
        var cachePath = Path.Combine(_tmp, "usage-cache.json");
        UsageCache.Save(cachePath, new Dictionary<string, UsageReading>
        {
            [dir] = new UsageReading(Acct, "old@x.y", 10, null, DateTimeOffset.UtcNow.AddDays(-1), "Ultra"),
        });
        var h = new FakeHandler(req => req.RequestUri!.AbsolutePath == "/api/oauth/usage"
            ? Json("{\"seven_day\":{\"utilization\":50}}")
            : new HttpResponseMessage(HttpStatusCode.InternalServerError));

        var r = await Service(h, cachePath).RefreshAsync(new ProfileConfig("Claude 4", dir, "#C96442"), CancellationToken.None);

        Assert.Equal(UsageStatus.Fresh, r.Status);
        Assert.Equal(50, r.Reading!.UsedPct);
        Assert.Equal("old@x.y", r.Reading.Email);
        Assert.Equal("Ultra", r.Reading.Plan);
    }

    [Fact]
    public async Task Refresh_CallerCancelled_Throws()
    {
        var dir = MakeDataDir("Acc5", "tok-SECRET-5");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var h = new FakeHandler(_ => Json("{\"seven_day\":{\"utilization\":1}}"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Service(h, Path.Combine(_tmp, "c.json")).RefreshAsync(new ProfileConfig("C", dir, "#C96442"), cts.Token));
    }

    [Fact]
    public void Log_TrimsAbove200KB()
    {
        var line = new string('x', 1000);
        for (int i = 0; i < 300; i++) Log.Write(line);
        Assert.True(new FileInfo(Log.FilePath).Length <= 200 * 1024);
    }
}
