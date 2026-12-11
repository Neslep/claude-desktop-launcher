using System.IO;
using System.Text;

namespace ClaudeLauncher.Core.Logging;

/// <summary>Append-only launcher log (launcher.log), kept at most 200 KB. Never throws.
/// Callers must never pass tokens or email addresses.</summary>
public static class Log
{
    private const long MaxBytes = 200 * 1024;
    private const int KeepBytes = 100 * 1024;
    private static readonly object Gate = new();

    /// <summary>Overridable for tests.</summary>
    internal static string FilePath { get; set; } = Path.Combine(Paths.LauncherDataDir, "launcher.log");

    public static void Write(string message)
    {
        try
        {
            lock (Gate)
            {
                var path = FilePath;
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                var line = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz} {message}{Environment.NewLine}";
                var lineBytes = Encoding.UTF8.GetByteCount(line);
                var fi = new FileInfo(path);
                if (fi.Exists && fi.Length + lineBytes > MaxBytes) Trim(path);
                File.AppendAllText(path, line, Encoding.UTF8);
            }
        }
        catch { /* logging must never break the caller */ }
    }

    /// <summary>Keeps roughly the last 100 KB, starting at a line boundary.</summary>
    private static void Trim(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var start = Math.Max(0, bytes.Length - KeepBytes);
        while (start < bytes.Length && start > 0 && bytes[start - 1] != (byte)'\n') start++;
        File.WriteAllBytes(path, bytes[start..]);
    }
}
