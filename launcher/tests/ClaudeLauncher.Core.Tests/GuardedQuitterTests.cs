using ClaudeLauncher.Core.Processes;
using ClaudeLauncher.Core.Sync;
using ClaudeLauncher.Core.Usage;
using Xunit;

namespace ClaudeLauncher.Core.Tests;

public class GuardedQuitterTests
{
    private readonly List<int> _closed = new();
    private readonly List<int> _killed = new();
    private readonly Dictionary<int, string?> _live = new();

    private GuardedQuitter Make() => new(
        launchDirOf: pid => _live.TryGetValue(pid, out var d) ? d : null,
        tryClose: (pid, _) => { _closed.Add(pid); return Task.FromResult(false); },
        forceKill: pid => _killed.Add(pid));

    [Fact]
    public async Task SameLaunchDir_ClosesAndKills()
    {
        var q = Make();
        q.Remember(new[] { new ClaudeProc(10, @"C:\Users\u\AppData\Roaming\Acc3") });
        _live[10] = @"c:\users\u\appdata\roaming\acc3\"; // case + trailing slash differ

        Assert.False(await q.TryCloseAsync(10, TimeSpan.FromSeconds(1)));
        q.ForceKill(10);

        Assert.Equal(new[] { 10 }, _closed);
        Assert.Equal(new[] { 10 }, _killed);
    }

    [Fact]
    public async Task PidNowBelongsToAnotherProfile_Skips()
    {
        var q = Make();
        q.Remember(new[] { new ClaudeProc(10, @"C:\x\Acc3") });
        _live[10] = @"C:\x\Acc4";

        Assert.True(await q.TryCloseAsync(10, TimeSpan.FromSeconds(1)));
        q.ForceKill(10);

        Assert.Empty(_closed);
        Assert.Empty(_killed);
    }

    [Fact]
    public async Task PidGone_OrNeverShown_Skips()
    {
        var q = Make();
        q.Remember(new[] { new ClaudeProc(10, @"C:\x\Acc3") });
        _live[11] = @"C:\x\Acc3";

        Assert.True(await q.TryCloseAsync(10, TimeSpan.FromSeconds(1))); // gone
        Assert.True(await q.TryCloseAsync(11, TimeSpan.FromSeconds(1))); // never shown to the user
        q.ForceKill(11);

        Assert.Empty(_closed);
        Assert.Empty(_killed);
    }
}

public class UsageFormatTests
{
    [Theory]
    [InlineData(64.0, "64%")]
    [InlineData(26.8, "26,8%")]
    [InlineData(97.64, "97,6%")]
    [InlineData(0.0, "0%")]
    public void Pct_VietnameseDecimal(double v, string expected) => Assert.Equal(expected, UsageFormat.Pct(v));

    [Fact]
    public void Reset_WeekdayAndDate()
    {
        var mon = new DateTimeOffset(2026, 12, 14, 9, 0, 0, TimeSpan.FromHours(7));
        var sun = new DateTimeOffset(2026, 12, 13, 9, 0, 0, TimeSpan.FromHours(7));
        Assert.Equal("T2 14/12", UsageFormat.Reset(mon, TimeZoneInfo.FindSystemTimeZoneById("SE Asia Standard Time")));
        Assert.Equal("CN 13/12", UsageFormat.Reset(sun, TimeZoneInfo.FindSystemTimeZoneById("SE Asia Standard Time")));
        Assert.Equal("", UsageFormat.Reset(null, TimeZoneInfo.Local));
    }

    [Theory]
    [InlineData(49.9, UsageLevel.Low)]
    [InlineData(50, UsageLevel.Mid)]
    [InlineData(85, UsageLevel.Mid)]
    [InlineData(85.1, UsageLevel.High)]
    public void Level_Thresholds(double v, UsageLevel expected) => Assert.Equal(expected, UsageFormat.Level(v));

    [Theory]
    [InlineData("Claude 4", "4")]
    [InlineData("Claude 12", "12")]
    [InlineData("work", "W")]
    [InlineData("", "?")]
    public void Initial_TrailingNumberOrFirstLetter(string name, string expected) =>
        Assert.Equal(expected, UsageFormat.Initial(name));
}
