using System.IO;
using System.Net.Http;
using ClaudeLauncher.Core.Logging;
using ClaudeLauncher.Core.Profiles;

namespace ClaudeLauncher.Core.Usage;

/// <summary>SignedOut = the API rejected the profile's token (HTTP 401): the account was logged out or the session
/// revoked. Old numbers must not be shown as if current; cached email/plan may still identify the row.</summary>
public enum UsageStatus { Fresh, Stale, Unavailable, SignedOut }

public record ProfileUsage(UsageStatus Status, UsageReading? Reading, string? Reason);

/// <summary>Per-profile usage refresh with cache fallback. Never throws to callers except
/// OperationCanceledException when the caller's token is cancelled.</summary>
public class UsageService
{
    private readonly UsageClient _client;
    private readonly string _cachePath;
    private readonly string _appData;
    private readonly string _localAppData;
    private readonly object _gate = new();
    private Dictionary<string, UsageReading>? _cache;

    public UsageService(UsageClient client, string cachePath, string appData, string localAppData)
    {
        _client = client;
        _cachePath = cachePath;
        _appData = appData;
        _localAppData = localAppData;
    }

    public UsageService(UsageClient client)
        : this(client, Path.Combine(Paths.LauncherDataDir, "usage-cache.json"), Paths.AppData, Paths.LocalAppData) { }

    /// <summary>Last cached reading for a profile, if any (no network).</summary>
    public UsageReading? GetCached(ProfileConfig p)
    {
        lock (_gate) return Cache().TryGetValue(p.LaunchDir, out var r) ? r : null;
    }

    public async Task<ProfileUsage> RefreshAsync(ProfileConfig p, CancellationToken ct)
    {
        string reason;
        try
        {
            ct.ThrowIfCancellationRequested();
            var dataDir = DataDirResolver.Resolve(p, _appData, _localAppData);
            if (dataDir is null)
                reason = "không tìm thấy thư mục dữ liệu";
            else if (!await Task.Run(() => LoginWatch.HasTokenCache(dataDir), ct).ConfigureAwait(false))
                return SignedOut(p, "chưa đăng nhập");
            else
            {
                var token = await Task.Run(() => TokenCacheParser.ReadFromDataDir(dataDir, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()), ct)
                                      .ConfigureAwait(false);
                if (token is null)
                    reason = "không có token (chưa đăng nhập hoặc token hết hạn)";
                else
                {
                    var reading = await _client.ReadAsync(token, ct).ConfigureAwait(false);
                    token = null;
                    reading = MergeWithCache(p.LaunchDir, reading);
                    Store(p.LaunchDir, reading);
                    return new ProfileUsage(UsageStatus.Fresh, reading, null);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (HttpRequestException h) when (h.StatusCode == System.Net.HttpStatusCode.Unauthorized)
        {
            return SignedOut(p, "đã đăng xuất (HTTP 401)");
        }
        catch (Exception ex)
        {
            reason = ex switch
            {
                HttpRequestException h => $"lỗi API: {h.Message}",
                OperationCanceledException => "hết thời gian chờ API",
                FileNotFoundException or DirectoryNotFoundException => "thiếu file dữ liệu Claude",
                _ => $"lỗi {ex.GetType().Name}",
            };
        }

        Log.Write($"usage [{p.Name}]: {reason}");
        var cached = GetCached(p);
        // A transient error (429, timeout…) must not hide a sign-out we already saw: keep saying "đã đăng xuất"
        // until a successful read clears it.
        if (cached is { SignedOut: true }) return new ProfileUsage(UsageStatus.SignedOut, cached, reason);
        return cached is not null
            ? new ProfileUsage(UsageStatus.Stale, cached, reason)
            : new ProfileUsage(UsageStatus.Unavailable, null, reason);
    }

    /// <summary>Remembers the sign-out on the cached reading (survives restarts) and reports it.</summary>
    private ProfileUsage SignedOut(ProfileConfig p, string reason)
    {
        Log.Write($"usage [{p.Name}]: {reason}");
        var cached = GetCached(p);
        // Forget who was signed in: the row goes blank until the next sign-in is read.
        if (cached is not null && (!cached.SignedOut || cached.Email is not null || cached.Plan is not null))
            Store(p.LaunchDir, cached = cached with { SignedOut = true, Email = null, Plan = null });
        return new ProfileUsage(UsageStatus.SignedOut, cached, reason);
    }

    /// <summary>Profile call failed → keep cached email/plan for the same account (spec 7.3b).</summary>
    private UsageReading MergeWithCache(string launchDir, UsageReading r)
    {
        var old = GetCached(new ProfileConfig("", launchDir, ""));
        if (old is null || !string.Equals(old.AccountUuid, r.AccountUuid, StringComparison.OrdinalIgnoreCase)) return r;
        return r with { Email = r.Email ?? old.Email, Plan = r.Plan ?? old.Plan };
    }

    private void Store(string launchDir, UsageReading r)
    {
        lock (_gate)
        {
            Cache()[launchDir] = r;
            try { UsageCache.Save(_cachePath, _cache!); }
            catch (Exception ex) { Log.Write($"usage cache save failed: {ex.GetType().Name}"); }
        }
    }

    private Dictionary<string, UsageReading> Cache() => _cache ??= UsageCache.Load(_cachePath);
}
