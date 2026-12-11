using System.Text.RegularExpressions;

namespace ClaudeLauncher.Core.Sync;

public record SyncTarget(string Key, int Add, int Update, int Delete, int Conflicts);

public record SyncPlan(
    IReadOnlyList<SyncTarget> Targets,
    IReadOnlyList<string> DeletedTitles,
    IReadOnlyList<string> ConflictTitles)
{
    public int TotalChanges => Targets.Sum(t => t.Add + t.Update + t.Delete);
    public bool IsInSync => TotalChanges == 0;
}

/// <summary><see cref="IntegrityOk"/>: true = at least one "INTEGRITY OK" and no warning; false = an "INTEGRITY WARNING";
/// null = the output confirms neither (unknown — the user must check the details and the backups).</summary>
public record SyncApplyResult(bool? IntegrityOk, IReadOnlyList<string> Warnings, string? BackupPath);

public class SyncParseException : Exception
{
    public SyncParseException(string message) : base(message) { }
}

public static class SyncOutputParser
{
    private static readonly Regex Header = new(
        @"^=== PLAN for (.+?) : add (\d+), update (\d+), delete (\d+), conflicts (\d+)(, scratch->This computer \d+)? ===$",
        RegexOptions.Compiled);
    private static readonly Regex Item = new(
        @"^  (ADD|UPDATE|REHOME|DELETE)\s+(.+?)(  \[(.*)\])?$", RegexOptions.Compiled);
    private static readonly Regex Backups = new(@"^\s*Backups:\s*(.+?)\s*$", RegexOptions.Compiled);

    public static SyncPlan ParsePlan(IReadOnlyList<string> lines)
    {
        var targets = new List<SyncTarget>();
        var deleted = new List<string>();
        var conflicts = new List<string>();
        var inPlan = false;
        foreach (var raw in lines)
        {
            var line = raw.TrimEnd('\r', '\n');
            var h = Header.Match(line);
            if (h.Success)
            {
                targets.Add(new SyncTarget(h.Groups[1].Value,
                    int.Parse(h.Groups[2].Value), int.Parse(h.Groups[3].Value),
                    int.Parse(h.Groups[4].Value), int.Parse(h.Groups[5].Value)));
                inPlan = true;
                continue;
            }
            if (line.StartsWith("===")) { inPlan = false; continue; } // e.g. FOLDERS block
            if (!inPlan) continue;
            var m = Item.Match(line);
            if (!m.Success) continue;
            var title = m.Groups[2].Value;
            var note = m.Groups[4].Success ? m.Groups[4].Value : "";
            if (m.Groups[1].Value == "DELETE" && !deleted.Contains(title)) deleted.Add(title);
            if (note.StartsWith("CONFLICT") && !conflicts.Contains(title)) conflicts.Add(title);
        }
        if (targets.Count == 0)
            throw new SyncParseException("Không tìm thấy dòng '=== PLAN for ...' trong output của script đồng bộ.");
        return new SyncPlan(targets, deleted, conflicts);
    }

    public static SyncApplyResult ParseApply(IReadOnlyList<string> lines)
    {
        var warnings = new List<string>();
        var sawOk = false;
        var sawWarning = false;
        string? backup = null;
        var collecting = false;
        foreach (var raw in lines)
        {
            var line = raw.TrimEnd('\r', '\n');
            if (line.Contains("INTEGRITY WARNING"))
            {
                sawWarning = true;
                collecting = true;
                continue;
            }
            if (collecting)
            {
                if (line.Length > 0 && char.IsWhiteSpace(line[0])) { warnings.Add(line.Trim()); continue; }
                collecting = false;
            }
            if (line.Contains("INTEGRITY OK")) sawOk = true;
            var b = Backups.Match(line);
            if (b.Success) backup = b.Groups[1].Value;
        }
        bool? ok = sawWarning ? false : sawOk ? true : null;
        return new SyncApplyResult(ok, warnings, backup);
    }
}
