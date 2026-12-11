using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ClaudeLauncher.Core.Usage;

public record UsageReading(string AccountUuid, string? Email, double UsedPct, DateTimeOffset? ResetsAt,
                           DateTimeOffset ReadAt, string? Plan = null, bool SignedOut = false);

public record AccountProfile(string? Email, string? Plan);

/// <summary>Reads weekly usage + account profile from api.anthropic.com. The token is only sent there
/// and never stored or logged.</summary>
public class UsageClient
{
    public const string DefaultCliVersion = "2.1.337";
    private const string UsageUrl = "https://api.anthropic.com/api/oauth/usage?cedar_ember=1&skip_spend=1";
    private const string ProfileUrl = "https://api.anthropic.com/api/oauth/profile";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private static readonly Regex VersionRx = new(@"^\d+\.\d+\.\d+$", RegexOptions.Compiled);

    private readonly HttpClient _http;
    private readonly string _userAgent;

    public UsageClient(HttpClient http, string cliVersion)
    {
        _http = http;
        _userAgent = $"claude-cli/{cliVersion} (external, cli)";
    }

    /// <summary>Throws on usage failure; profile failure only yields null email/plan.</summary>
    public async Task<UsageReading> ReadAsync(TokenEntry t, CancellationToken ct)
    {
        string usageJson;
        try { usageJson = await GetAsync(UsageUrl, t.AccessToken, ct).ConfigureAwait(false); }
        catch (HttpRequestException e) when (e.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
        {
            // The usage endpoint rate-limits (also for revoked tokens), which would hide a sign-out forever.
            // The profile endpoint tells: 401 there = signed out; anything else = really just rate-limited.
            try { await GetAsync(ProfileUrl, t.AccessToken, ct).ConfigureAwait(false); }
            catch (HttpRequestException p) when (p.StatusCode == System.Net.HttpStatusCode.Unauthorized) { throw p; }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { /* keep the 429 */ }
            throw;
        }
        var (pct, resetsAt) = ParseUsage(usageJson);

        AccountProfile profile = new(null, null);
        try
        {
            profile = ParseProfile(await GetAsync(ProfileUrl, t.AccessToken, ct).ConfigureAwait(false), t.AccountUuid);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { /* email/plan are optional */ }

        return new UsageReading(t.AccountUuid, profile.Email, pct, resetsAt, DateTimeOffset.Now, profile.Plan);
    }

    private async Task<string> GetAsync(string url, string token, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(Timeout);
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        req.Headers.TryAddWithoutValidation("anthropic-beta", "oauth-2025-04-20");
        req.Headers.TryAddWithoutValidation("User-Agent", _userAgent);
        using var resp = await _http.SendAsync(req, cts.Token).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"HTTP {(int)resp.StatusCode} from {new Uri(url).AbsolutePath}", null, resp.StatusCode);
        return await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
    }

    public static (double pct, DateTimeOffset? resetsAt) ParseUsage(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object
            || !doc.RootElement.TryGetProperty("seven_day", out var week) || week.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("usage response has no seven_day");
        double pct;
        if (week.TryGetProperty("utilization_precise", out var p) && p.ValueKind == JsonValueKind.Number) pct = p.GetDouble();
        else if (week.TryGetProperty("utilization", out var u) && u.ValueKind == JsonValueKind.Number) pct = u.GetDouble();
        else throw new InvalidDataException("seven_day has no utilization");
        DateTimeOffset? resets = null;
        if (week.TryGetProperty("resets_at", out var r) && r.ValueKind == JsonValueKind.String
            && DateTimeOffset.TryParse(r.GetString(), System.Globalization.CultureInfo.InvariantCulture,
                                       System.Globalization.DateTimeStyles.None, out var d))
            resets = d;
        return (pct, resets);
    }

    /// <summary>Email only when account.uuid matches; plan from plan_display_label (minus " plan"),
    /// else organization_type. subscription_status is deliberately ignored.</summary>
    public static AccountProfile ParseProfile(string json, string accountUuid)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        string? email = null, plan = null;
        if (root.ValueKind != JsonValueKind.Object) return new AccountProfile(null, null);

        if (root.TryGetProperty("account", out var acct) && acct.ValueKind == JsonValueKind.Object
            && Str(acct, "uuid") is { } uuid && string.Equals(uuid, accountUuid, StringComparison.OrdinalIgnoreCase))
            email = Str(acct, "email") is { Length: > 0 } e ? e : null;

        if (root.TryGetProperty("organization", out var org) && org.ValueKind == JsonValueKind.Object)
        {
            var label = Str(org, "plan_display_label")?.Trim();
            if (!string.IsNullOrEmpty(label))
            {
                if (label.EndsWith(" plan", StringComparison.OrdinalIgnoreCase)) label = label[..^5].Trim();
                plan = label.Length > 0 ? label : null;
            }
            else
            {
                plan = Str(org, "organization_type") switch
                {
                    "claude_pro" => "Pro",
                    "claude_max" => "Max",
                    _ => null,
                };
            }
        }
        return new AccountProfile(email, plan);
    }

    public static string DetectCliVersion(string versionsDir)
    {
        try
        {
            if (!Directory.Exists(versionsDir)) return DefaultCliVersion;
            var best = Directory.GetDirectories(versionsDir)
                .Select(Path.GetFileName)
                .Where(n => n is not null && VersionRx.IsMatch(n) && Version.TryParse(n, out _))
                .Select(n => Version.Parse(n!))
                .OrderByDescending(v => v)
                .FirstOrDefault();
            return best?.ToString() ?? DefaultCliVersion;
        }
        catch { return DefaultCliVersion; }
    }

    private static string? Str(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
