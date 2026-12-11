using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace ClaudeLauncher.Core.Sync;

public class SyncRunException : Exception
{
    public int ExitCode { get; }
    public string Output { get; }
    public SyncRunException(int exitCode, string output)
        : base($"sync-sessions.ps1 thoát với mã {exitCode}.\n{output}")
    {
        ExitCode = exitCode;
        Output = output;
    }
}

public class SyncRunner
{
    private readonly string _script;

    public SyncRunner() : this(Paths.SyncScript) { }
    public SyncRunner(string scriptPath) { _script = scriptPath; }

    public Task<IReadOnlyList<string>> PreviewAsync(CancellationToken ct) =>
        RunAsync("-AllAccounts -ListLimit 100000", ct);

    // Only call when every Claude Desktop instance is closed (caller's responsibility).
    public Task<IReadOnlyList<string>> ApplyAsync(CancellationToken ct) =>
        RunAsync("-AllAccounts -ListLimit 100000 -Mode Apply -KeepBackups 3", ct);

    private async Task<IReadOnlyList<string>> RunAsync(string scriptArgs, CancellationToken ct)
    {
        if (!File.Exists(_script))
            throw new FileNotFoundException("Không tìm thấy script đồng bộ.", _script);

        // Windows PowerShell 5.1 writes stdout in the console code page; force UTF-8 so Vietnamese survives.
        var quoted = _script.Replace("'", "''");
        var command = "[Console]::OutputEncoding=[Text.Encoding]::UTF8; & '" + quoted + "' " + scriptArgs;
        var psi = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-Command");
        psi.ArgumentList.Add(command);

        using var proc = new Process { StartInfo = psi };
        proc.Start();
        var outTask = ReadLinesAsync(proc.StandardOutput);
        var errTask = ReadLinesAsync(proc.StandardError);
        try
        {
            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            throw;
        }
        var stdout = await outTask.ConfigureAwait(false);
        var stderr = await errTask.ConfigureAwait(false);
        if (proc.ExitCode != 0)
            throw new SyncRunException(proc.ExitCode, string.Join("\n", stdout.Concat(stderr)));
        return stdout;
    }

    private static async Task<List<string>> ReadLinesAsync(StreamReader reader)
    {
        var list = new List<string>();
        string? line;
        while ((line = await reader.ReadLineAsync().ConfigureAwait(false)) != null) list.Add(line);
        return list;
    }

    public static DateTimeOffset? LastSyncedAt(string syncStateFile)
    {
        try
        {
            if (!File.Exists(syncStateFile)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(syncStateFile));
            if (!doc.RootElement.TryGetProperty("syncedAt", out var p)) return null;
            if (DateTime.TryParseExact(p.GetString(), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var dt))
                return new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Local));
        }
        catch { }
        return null;
    }
}
