using ClaudeLauncher.Core.Sync;
using System.IO;
using Xunit;

namespace ClaudeLauncher.Core.Tests;

public class SyncParserTests
{
    private static readonly string[] RealOutput =
    {
        "=== PLAN for 11111111-1111-4111-8111-111111111111\\21111111-1111-4111-8111-111111111111 : add 3, update 4, delete 0, conflicts 0, scratch->This computer 3 ===",
        "  ADD    Ghi chú họp tuần  [scratch -> This computer]",
        "  UPDATE Dự án mẫu · L2  [activity 09/12 16:29 -> 10/12 16:39]",
        "",
        "=== PLAN for Acc4:44444444-4444-4444-8444-444444444444\\54444444-4444-4444-8444-444444444444 : add 1, update 0, delete 0, conflicts 0, scratch->This computer 1 ===",
        "  ADD    Thử skill mới trên tài khoản  [scratch -> This computer]",
        "",
        "REPORT ONLY - nothing was changed.",
        "=== FOLDERS ===",
    };

    [Fact]
    public void ParsePlan_RealOutput()
    {
        var plan = SyncOutputParser.ParsePlan(RealOutput);
        Assert.Equal(2, plan.Targets.Count);
        var t = plan.Targets[1];
        Assert.Equal("Acc4:44444444-4444-4444-8444-444444444444\\54444444-4444-4444-8444-444444444444", t.Key);
        Assert.Equal(1, t.Add); Assert.Equal(0, t.Update); Assert.Equal(0, t.Delete); Assert.Equal(0, t.Conflicts);
        Assert.Equal(3, plan.Targets[0].Add);
        Assert.Equal(4, plan.Targets[0].Update);
        Assert.Equal(8, plan.TotalChanges);
        Assert.False(plan.IsInSync);
        Assert.Empty(plan.DeletedTitles);
        Assert.Empty(plan.ConflictTitles);
    }

    [Fact]
    public void ParsePlan_AllZero_IsInSync()
    {
        var plan = SyncOutputParser.ParsePlan(new[]
        {
            "=== PLAN for A:x\\y : add 0, update 0, delete 0, conflicts 0 ===",
            "REPORT ONLY - nothing was changed.",
        });
        Assert.Single(plan.Targets);
        Assert.Equal(0, plan.TotalChanges);
        Assert.True(plan.IsInSync);
    }

    [Fact]
    public void ParsePlan_DeleteAndConflict()
    {
        var plan = SyncOutputParser.ParsePlan(new[]
        {
            "=== PLAN for A:x\\y : add 0, update 1, delete 1, conflicts 1 ===",
            "  DELETE Old chat  [deleted in X at 2026-12-01 10:00, no activity after]",
            "  UPDATE Foo  [CONFLICT: changed in both accounts, keeping newer]",
            "=== PLAN for B:x\\y : add 0, update 1, delete 1, conflicts 1 ===",
            "  DELETE Old chat  [deleted in X at 2026-12-01 10:00, no activity after]",
            "  UPDATE Foo  [CONFLICT: changed in both accounts, keeping newer]",
        });
        Assert.Equal(new[] { "Old chat" }, plan.DeletedTitles);
        Assert.Equal(new[] { "Foo" }, plan.ConflictTitles);
        Assert.Equal(4, plan.TotalChanges);
    }

    [Fact]
    public void ParsePlan_NoPlanLines_IsError()
    {
        Assert.Throws<SyncParseException>(() =>
            SyncOutputParser.ParsePlan(new[] { "No session folders found." }));
    }

    [Fact]
    public void ParseApply_Ok()
    {
        var r = SyncOutputParser.ParseApply(new[]
        {
            "INTEGRITY OK Acc4:abc\\def: every planned change is in place; nothing else changed",
            "Backups: C:\\Users\\x\\claude-sessions-backups\\20261211-103218",
        });
        Assert.True(r.IntegrityOk);
        Assert.Empty(r.Warnings);
        Assert.Equal("C:\\Users\\x\\claude-sessions-backups\\20261211-103218", r.BackupPath);
    }

    [Fact]
    public void ParseApply_Warning()
    {
        var r = SyncOutputParser.ParseApply(new[]
        {
            "INTEGRITY WARNING Acc4:abc\\def:",
            "  missing session A",
            "    unexpected change B",
            "Done.",
        });
        Assert.False(r.IntegrityOk);
        Assert.Equal(2, r.Warnings.Count);
        Assert.Equal("missing session A", r.Warnings[0]);
        Assert.Null(r.BackupPath);
    }

    [Fact]
    public void ParseApply_NoIntegrityLine_IsUnknown()
    {
        var r = SyncOutputParser.ParseApply(new[]
        {
            "Applied.",
            "Backups: C:\\b\\1",
        });
        Assert.Null(r.IntegrityOk);
        Assert.Equal("C:\\b\\1", r.BackupPath);
    }

    [Fact]
    public void ParseApply_NoSessionFolders_IsUnknown()
    {
        var r = SyncOutputParser.ParseApply(new[] { "No session folders found." });
        Assert.Null(r.IntegrityOk);
        Assert.Null(r.BackupPath);
    }

    [Fact]
    public void ParseApply_OkAndWarning_IsFalse()
    {
        var r = SyncOutputParser.ParseApply(new[]
        {
            "INTEGRITY OK A:x\\y: every planned change is in place; nothing else changed",
            "INTEGRITY WARNING B:x\\y:",
            "  missing session A",
        });
        Assert.False(r.IntegrityOk);
        Assert.Single(r.Warnings);
    }

    [Fact]
    public void LastSyncedAt_ParsesStateFile()
    {
        var f = Path.Combine(Path.GetTempPath(), "sync-state-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(f, "{\"syncedAt\":\"2026-12-11 10:33:26\"}");
            var d = SyncRunner.LastSyncedAt(f);
            Assert.NotNull(d);
            Assert.Equal(new DateTime(2026, 12, 11, 10, 33, 26), d!.Value.LocalDateTime);
            Assert.Null(SyncRunner.LastSyncedAt(f + ".missing"));
        }
        finally { File.Delete(f); }
    }
}
