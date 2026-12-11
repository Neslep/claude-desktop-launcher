using System.Diagnostics;
using System.IO;
using ClaudeLauncher.Core.Logging;

namespace ClaudeLauncher.Core.Fonts;

/// <summary>Unpacks Anthropic Sans / Anthropic Serif from the locally installed Claude Desktop into a per-user
/// cache (<c>%LOCALAPPDATA%\ClaudeLauncher\fonts</c>). The fonts are never shipped with the launcher.
/// Any failure is logged and yields null for that font (the UI then uses its fallback fonts).</summary>
public static class ClaudeFontProvider
{
    public const string SansPattern = @"^AnthropicSans-Roman-Variable-.*\.woff2$";
    public const string SerifPattern = @"^AnthropicSerif-Roman-Variable-.*\.woff2$";

    public static string DefaultCacheDir => Path.Combine(Paths.LauncherDataDir, "fonts");

    public static (string? SansPath, string? SerifPath) Ensure(string cacheDir) =>
        Ensure(cacheDir, ClaudePackage.RootFolder());

    internal static (string? SansPath, string? SerifPath) Ensure(string cacheDir, string? rootFolder)
    {
        var sw = Stopwatch.StartNew();
        if (rootFolder is null)
        {
            Log.Write("fonts: Claude package not found, using fallback fonts");
            return (null, null);
        }
        var asar = ClaudePackage.AsarPath(rootFolder);
        var ver = ClaudePackage.VersionOf(rootFolder) ?? SafeStamp(asar);
        var sans = EnsureOne(cacheDir, asar, ver, "AnthropicSans", SansPattern);
        var serif = EnsureOne(cacheDir, asar, ver, "AnthropicSerif", SerifPattern);
        Log.Write($"fonts: ensure done in {sw.ElapsedMilliseconds} ms (sans={(sans is null ? "fallback" : "ok")} serif={(serif is null ? "fallback" : "ok")})");
        return (sans, serif);
    }

    private static string? EnsureOne(string cacheDir, string asar, string ver, string baseName, string pattern)
    {
        var target = Path.Combine(cacheDir, $"{baseName}-{ver}.ttf");
        try
        {
            if (File.Exists(target) && new FileInfo(target).Length > 0) return target;
            if (!File.Exists(asar))
            {
                Log.Write($"fonts: {baseName}: app.asar not found");
                return null;
            }
            var names = AsarReader.List(asar, pattern);
            if (names.Count == 0)
            {
                Log.Write($"fonts: {baseName}: no matching woff2 in app.asar");
                return null;
            }
            var ttf = Woff2Unpacker.ToOpenType(AsarReader.Read(asar, names[0]));
            Directory.CreateDirectory(cacheDir);
            var tmp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllBytes(tmp, ttf);
            File.Move(tmp, target, overwrite: true);
            Log.Write($"fonts: {baseName}: unpacked {ttf.Length} bytes");
            CleanupOld(cacheDir, baseName, target);
            return target;
        }
        catch (Exception ex)
        {
            Log.Write($"fonts: {baseName}: {ex.GetType().Name}: {ex.Message.Split('\n')[0]}");
            return null;
        }
    }

    /// <summary>Removes caches from older Claude versions (best effort; a file still in use stays).</summary>
    private static void CleanupOld(string cacheDir, string baseName, string keep)
    {
        foreach (var f in Directory.EnumerateFiles(cacheDir, baseName + "-*"))
        {
            if (string.Equals(f, keep, StringComparison.OrdinalIgnoreCase)) continue;
            try { File.Delete(f); } catch { }
        }
    }

    private static string SafeStamp(string asar)
    {
        try { return File.GetLastWriteTimeUtc(asar).Ticks.ToString(); } catch { return "0"; }
    }
}
