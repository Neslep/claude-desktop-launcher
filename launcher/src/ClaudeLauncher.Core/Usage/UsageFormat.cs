using System.Globalization;
using System.Text.RegularExpressions;

namespace ClaudeLauncher.Core.Usage;

public enum UsageLevel { Low, Mid, High }

/// <summary>Display helpers for a profile row (spec 7.1).</summary>
public static class UsageFormat
{
    private static readonly CultureInfo Vi = CultureInfo.GetCultureInfo("vi-VN");
    private static readonly string[] Weekdays = { "CN", "T2", "T3", "T4", "T5", "T6", "T7" };
    private static readonly Regex TrailingNumber = new(@"(\d+)\s*$", RegexOptions.Compiled);

    /// <summary>64 → "64%", 26.8 → "26,8%" (one decimal, Vietnamese separator).</summary>
    public static string Pct(double v) => Math.Round(v, 1).ToString("0.#", Vi) + "%";

    /// <summary>Reset time as "T2 14/12" in <paramref name="tz"/>; empty when unknown.</summary>
    public static string Reset(DateTimeOffset? at, TimeZoneInfo tz)
    {
        if (at is null) return "";
        var local = TimeZoneInfo.ConvertTime(at.Value, tz);
        return $"{Weekdays[(int)local.DayOfWeek]} {local:dd/MM}";
    }

    /// <summary>&lt; 50 low (green), 50–85 mid (accent), &gt; 85 high (amber).</summary>
    public static UsageLevel Level(double v) => v < 50 ? UsageLevel.Low : v <= 85 ? UsageLevel.Mid : UsageLevel.High;

    /// <summary>Avatar text: trailing number of the name, else its first letter.</summary>
    public static string Initial(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "?";
        var m = TrailingNumber.Match(name);
        return m.Success ? m.Groups[1].Value : name.Trim()[..1].ToUpper(Vi);
    }
}
