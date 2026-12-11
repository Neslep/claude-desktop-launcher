using System.ComponentModel;
using System.IO;

namespace ClaudeLauncher.Core.Sync;

/// <summary>The apply step was refused before the script started: nothing was changed.</summary>
public class SyncNotStartedException : Exception
{
    public SyncNotStartedException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>User-facing error wording shared by launching and syncing (spec 7.8).</summary>
public static class SyncErrors
{
    /// <summary>
    /// A short Vietnamese hint that endpoint protection may be blocking the launcher, or null when the
    /// error does not look like that. Rule: <see cref="Win32Exception"/> (Process.Start refused), or the
    /// sync script exited non-zero with empty/truncated output (at most one non-blank line).
    /// </summary>
    public static string? AntivirusHint(Exception ex)
    {
        var suspicious = ex switch
        {
            Win32Exception => true,
            SyncRunException sre => sre.ExitCode != 0 &&
                                    sre.Output.Split('\n').Count(l => !string.IsNullOrWhiteSpace(l)) <= 1,
            _ => false,
        };
        if (!suspicious) return null;
        return "Có thể phần mềm diệt virus đã chặn launcher chạy chương trình khác. " +
               $"Hãy thêm ngoại lệ cho {Paths.InstalledExe} trong phần mềm diệt virus (ví dụ Kaspersky) rồi thử lại.";
    }

    /// <summary><paramref name="message"/>, plus the antivirus hint on a new line when it applies.</summary>
    public static string WithHint(string message, Exception ex) =>
        AntivirusHint(ex) is { } hint ? message + "\n\n" + hint : message;
}

/// <summary>Checks that must pass before a sync touches any Claude process (fail closed).</summary>
public static class SyncPreflight
{
    /// <summary>
    /// Null when the sync may start; otherwise the reason (Vietnamese) it must not.
    /// <paramref name="packageRoot"/> is the Claude MSIX root (null = unknown, not checked): if it is known but
    /// <c>app\Claude.exe</c> is gone, the app was renamed and the running-Claude scan can no longer see it.
    /// </summary>
    public static string? Check(string scriptPath, string? packageRoot)
    {
        if (!File.Exists(scriptPath))
            return "Không tìm thấy script đồng bộ (skill claude-session-sync):\n" + scriptPath +
                   "\n\nCài skill claude-session-sync rồi thử lại. Không có gì bị thay đổi và không Claude nào bị đóng.";
        if (!string.IsNullOrEmpty(packageRoot) && !File.Exists(Path.Combine(packageRoot, "app", "Claude.exe")))
            return "Không thấy " + Path.Combine(packageRoot, "app", "Claude.exe") +
                   " — có thể bản Claude Desktop mới đã đổi tên chương trình, nên launcher không kiểm tra chắc chắn được Claude nào đang chạy. " +
                   "Chưa đồng bộ để an toàn; hãy cập nhật Claude Launcher. Không có gì bị thay đổi.";
        return null;
    }
}
