using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Migrations;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Tests.Task026;
using MSA.Analyzer.Tests.Task032;
using MSA.Analyzer.Tests.Task035;
using MSA.Backup;

namespace MSA.Analyzer.Tests.DevFix053;

/// <summary>
/// DEV-FIX-053 (BUG-053, TASK-026 §8/AC-10): hai bảng <c>ReportRecords</c>, <c>ReportRecordContents</c> chỉ thêm với <b>mọi</b> dạng DML
/// trên SQLite thật — REPLACE, INSERT OR REPLACE (theo Id, rowid, từng chỉ mục UNIQUE), UPSERT, UPDATE (kể cả UPDATE OR REPLACE), DELETE —
/// bị từ chối, dòng cũ giữ nguyên cả rowid, với <c>recursive_triggers</c> và <c>foreign_keys</c> bật/tắt. Phát hành mới của ứng dụng vẫn
/// chạy (PDF/XLSX, hai phát hành cùng lúc cấp số liên tiếp, mã báo cáo trùng vẫn bị từ chối như cũ). Nâng cấp từ CSDL trạng thái
/// <c>5aa540a</c> và CSDL trước TASK-035 đều có trigger mới; MSA.Backup sao lưu/khôi phục giữ trigger.
/// </summary>
[Collection(Task026Collection.Name)]
public sealed class ReportVersionInsertGuardTests
{
    public ReportVersionInsertGuardTests() => MSA.Analyzer.Tests.Reporting.ReportFixtures.EnsurePdfFont();

    private const string Previous = "20261225103000_AuditEventsInsertGuard"; // migration cuối của snapshot 5aa540a

    /// <summary>Ba Study, hai báo cáo đã phát hành (PDF của A, XLSX của B) có tệp và một dòng cũ trước TASK-026 (ReportCode NULL).</summary>
    private static async Task<ReportGuard.Targets> SeedAsync(Func<AnalyzerDbContext> context, SqliteConnection connection, string prefix)
    {
        string pdf, xlsx, legacy = ReportGuard.NewId();
        await using (var db = context())
        {
            var (a, aRun) = await Task026Data.GrrWithRunAsync(db, prefix + "-A");
            var (b, bRun) = await Task026Data.ArrWithRunAsync(db, prefix + "-B");
            var service = Task026Data.Service(db, new DelegateRenderer());
            pdf = (await service.IssueAsync("grr", a, aRun, "pdf", default))!.Id.ToString().ToUpperInvariant();
            xlsx = (await service.IssueAsync("arr", b, bRun, "xlsx", default))!.Id.ToString().ToUpperInvariant();
            await db.ExecuteSqlRawInWriteTransactionAsync("INSERT INTO \"ReportRecords\" (\"Id\", \"StudyId\", \"AnalysisResultVersion\", \"ReportVersion\", \"GeneratedAtUtc\") VALUES ({0}, {1}, 1, 50, {2})",
                legacy, a.ToString().ToUpperInvariant(), new DateTime(2026, 11, 20, 1, 2, 3, DateTimeKind.Utc));
        }
        return await ReportGuard.TargetsAsync(connection, pdf, xlsx, legacy);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AllTamperingDml_IsRejected_BothTablesAndRowidsUnchanged(bool recursiveTriggers, bool foreignKeys)
    {
        await using var database = await Task026Database.CreateAsync();
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        var targets = await SeedAsync(database.Context, connection, "G53");
        await ReportGuard.SetPragmasAsync(connection, recursiveTriggers, foreignKeys);
        Assert.Equal(6, await ReportGuard.TriggerCountAsync(connection, ReportVersionTriggers.AllNames));
        Assert.Equal(3, await Task026Data.ScalarAsync(connection, "SELECT COUNT(*) FROM ReportRecords"));
        Assert.Equal(2, await Task026Data.ScalarAsync(connection, "SELECT COUNT(*) FROM ReportRecordContents"));

        Assert.Equal(51, await ReportGuard.AssertAllTamperingRejectedAsync(connection, targets));

        // Trong giao dịch tường minh: lệnh lỗi không để lại thay đổi khi commit.
        var before = await ReportGuard.SnapshotAsync(connection);
        await using (var transaction = connection.BeginTransaction())
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"REPLACE INTO ReportRecordContents (ReportRecordId, Content) VALUES ({ReportGuard.Lit(targets.Id)}, X'00')";
            await Assert.ThrowsAsync<SqliteException>(() => command.ExecuteNonQueryAsync());
            await transaction.CommitAsync();
        }
        var after = await ReportGuard.SnapshotAsync(connection);
        Assert.Equal(before.Records, after.Records);
        Assert.Equal(before.Contents, after.Contents);
        Assert.Equal("ok", await ReportGuard.TextAsync(connection, "PRAGMA integrity_check"));
        Assert.Equal(0, await Task026Data.ScalarAsync(connection, "SELECT COUNT(*) FROM pragma_foreign_key_check"));
    }

    [Fact]
    public async Task NewIssues_StillWork_PdfXlsx_TwoConcurrent_RawInsertsWithoutConflict_AndCodeConflictStillRejected()
    {
        await using var database = await Task026Database.CreateAsync();
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        var targets = await SeedAsync(database.Context, connection, "N53");
        var before = await ReportGuard.SnapshotAsync(connection);
        Guid study = Guid.Parse(targets.StudyId), run;
        await using (var db = database.Context()) run = await db.GrrAnalysisRuns.Where(x => x.StudyId == study).Select(x => x.Id).SingleAsync();

        // Phát hành của ứng dụng bằng renderer thật: PDF và XLSX nối tiếp, rồi hai phát hành cùng lúc (hai tab) cấp số liên tiếp.
        await using (var db = database.Context())
        {
            var service = Task026Data.Service(db);
            Assert.Equal(51, (await service.IssueAsync("grr", study, run, "pdf", default))!.ReportVersion);
            Assert.Equal(52, (await service.IssueAsync("grr", study, run, "xlsx", default))!.ReportVersion);
        }
        using var start = new ManualResetEventSlim(false);
        var tabs = new[] { "pdf", "xlsx" }.Select(format => Task.Run(async () =>
        {
            await using var db = database.Context();
            var service = Task026Data.Service(db);
            start.Wait();
            return (await service.IssueAsync("grr", study, run, format, default))!;
        })).ToArray();
        start.Set();
        var concurrent = await Task.WhenAll(tabs);
        Assert.Equal([53, 54], concurrent.Select(x => x.ReportVersion).Order());
        await using (var db = database.Context())
            foreach (var issued in concurrent)
                Assert.Equal(issued.Sha256, ReportVersionService.Sha256Hex(await db.ReportRecordContents.Where(x => x.ReportRecordId == issued.Id).Select(x => x.Content).SingleAsync()));

        // SQL thô không xung đột vẫn chèn được: rowid tự cấp, rowid NULL tường minh, rowid mới tường minh, REPLACE/INSERT OR REPLACE không
        // xung đột, ON CONFLICT DO NOTHING không xung đột, ReportCode NULL (dòng kiểu cũ), tệp cho dòng cũ chưa có tệp.
        var columns = await ReportGuard.ColumnsAsync(connection, ReportGuard.Records);
        var maxRowid = await Task026Data.ScalarAsync(connection, "SELECT MAX(rowid) FROM ReportRecords");
        var self = $"\"Id\" = {ReportGuard.Lit(targets.Id)}";
        var version = 100;
        Dictionary<string, string> Fresh(string? code = "fresh") => new()
        {
            ["Id"] = ReportGuard.Lit(ReportGuard.NewId()), ["ReportVersion"] = (version++).ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["ReportCode"] = code is null ? "NULL" : ReportGuard.Lit("N53-RAW-" + version)
        };
        foreach (var sql in new[]
                 {
                     ReportGuard.Copy("INSERT", ReportGuard.Records, columns, self, Fresh()),
                     ReportGuard.Copy("INSERT", ReportGuard.Records, columns, self, Fresh(), "NULL"),
                     ReportGuard.Copy("INSERT", ReportGuard.Records, columns, self, Fresh(), (maxRowid + 100).ToString(System.Globalization.CultureInfo.InvariantCulture)),
                     ReportGuard.Copy("REPLACE", ReportGuard.Records, columns, self, Fresh()),
                     ReportGuard.Copy("INSERT OR REPLACE", ReportGuard.Records, columns, self, Fresh()),
                     ReportGuard.Copy("INSERT", ReportGuard.Records, columns, self, Fresh(), tail: " ON CONFLICT DO NOTHING"),
                     ReportGuard.Copy("INSERT", ReportGuard.Records, columns, self, Fresh(code: null)),
                     $"INSERT INTO ReportRecordContents (ReportRecordId, Content) VALUES ({ReportGuard.Lit(targets.LegacyId)}, X'00')",
                 })
            Assert.Equal(1, await Task026Data.ExecuteAsync(connection, sql));

        var after = await ReportGuard.SnapshotAsync(connection);
        Assert.Equal(before.Records.Count + 4 + 7, after.Records.Count);
        Assert.Equal(before.Contents.Count + 4 + 1, after.Contents.Count);
        Assert.Equal(before.Records, after.Records.Take(before.Records.Count)); // dòng cũ giữ nguyên, đúng thứ tự rowid
        Assert.Equal(before.Contents, after.Contents.Take(before.Contents.Count));

        // Mã báo cáo trùng khi Mã Study dùng lại: vẫn ReportIssueFailure.CodeConflict (409 ở tầng Web), không ghi dòng nào.
        await using (var db = database.Context())
        {
            var service = Task026Data.Service(db, new DelegateRenderer());
            var (c, cRun) = await Task026Data.GrrWithRunAsync(db, "N53-C");
            Assert.Equal("N53-C-BC001", (await service.IssueAsync("grr", c, cRun, "pdf", default))!.ReportCode);
            await db.InWriteTransactionAsync(() => db.AnalysisStudies.Where(x => x.Id == c).ExecuteUpdateAsync(s => s.SetProperty(x => x.Code, "N53-C-CU")));
            var (d, dRun) = await Task026Data.GrrWithRunAsync(db, "N53-C");
            var records = await db.ReportRecords.CountAsync();
            var error = await Assert.ThrowsAsync<ReportIssueException>(() => service.IssueAsync("grr", d, dRun, "xlsx", default));
            Assert.Equal(ReportIssueFailure.CodeConflict, error.Failure);
            Assert.Contains("N53-C-BC001", error.Message);
            Assert.Equal(records, await db.ReportRecords.CountAsync());
        }
    }

    [Fact]
    public async Task Upgrade_From5aa540aState_AddsGuards_KeepsRows_AndDownRemovesOnlyNewTriggers()
    {
        await using var database = new Task026Database();
        Directory.CreateDirectory(database.Directory);
        await using (var db = database.Context()) await db.GetService<IMigrator>().MigrateAsync(Previous);
        // TASK-039: dịch vụ hiện hành ghi cột mới của AnalysisStudies; dựng dữ liệu trên CSDL tạm đủ lược đồ rồi chép đúng các cột cũ (LegacySchema).
        await using var seedDatabase = await Task026Database.CreateAsync();
        await using var seedConnection = new SqliteConnection(seedDatabase.ConnectionString);
        await seedConnection.OpenAsync();
        var seeded = await SeedAsync(seedDatabase.Context, seedConnection, "U53");
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        await LegacySchema.CopyIntersectingAsync(seedDatabase.FilePath, connection);
        var targets = await ReportGuard.TargetsAsync(connection, seeded.Id, seeded.OtherId, seeded.LegacyId);
        Assert.Equal(0, await ReportGuard.TriggerCountAsync(connection, ReportVersionTriggers.InsertGuardNames));
        Assert.Equal(4, await ReportGuard.TriggerCountAsync(connection, ReportVersionTriggers.Names));
        var before = await ReportGuard.SnapshotAsync(connection);

        await using (var db = database.Context())
        {
            Assert.Equal(ReportVersionTriggers.InsertGuardMigrationId, (await db.Database.GetPendingMigrationsAsync()).First()); // migration chờ đầu tiên
            await db.Database.MigrateAsync();
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        }
        Assert.Equal(6, await ReportGuard.TriggerCountAsync(connection, ReportVersionTriggers.AllNames));
        Assert.Equal(3, await Task026Data.ScalarAsync(connection,
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'trigger' AND tbl_name = 'AuditEvents'")); // trigger DEV-FIX-035A không đổi
        var upgraded = await ReportGuard.SnapshotAsync(connection);
        Assert.Equal(before.Records, upgraded.Records);
        Assert.Equal(before.Contents, upgraded.Contents);
        await ReportGuard.AssertAllTamperingRejectedAsync(connection, targets);

        // Down (chỉ trên bản sao) về 5aa540a: chỉ gỡ hai trigger mới; dữ liệu và 4 trigger cũ giữ nguyên. Ở trạng thái đó REPLACE lại ghi đè
        // được (tái hiện BUG-053 — đối chứng rằng trigger mới là thứ chặn).
        var downCopy = Path.Combine(database.Directory, "down.db");
        await using (var copy = new SqliteConnection($"Data Source={downCopy};Pooling=False"))
        {
            await copy.OpenAsync();
            connection.BackupDatabase(copy);
        }
        await using (var db = new AnalyzerDbContext(new DbContextOptionsBuilder<AnalyzerDbContext>().UseSqlite($"Data Source={downCopy};Pooling=False").Options))
            await db.GetService<IMigrator>().MigrateAsync(Previous);
        await using (var down = new SqliteConnection($"Data Source={downCopy};Pooling=False"))
        {
            await down.OpenAsync();
            Assert.Equal(0, await ReportGuard.TriggerCountAsync(down, ReportVersionTriggers.InsertGuardNames));
            Assert.Equal(4, await ReportGuard.TriggerCountAsync(down, ReportVersionTriggers.Names));
            var atDown = await ReportGuard.SnapshotAsync(down);
            Assert.Equal(before.Records, atDown.Records);
            Assert.Equal(before.Contents, atDown.Contents);
            await ReportGuard.SetPragmasAsync(down, recursiveTriggers: false, foreignKeys: false);
            Assert.Equal(1, await Task026Data.ExecuteAsync(down, $"REPLACE INTO ReportRecordContents (ReportRecordId, Content) VALUES ({ReportGuard.Lit(targets.Id)}, X'00')"));
            Assert.NotEqual(before.Contents, await ReportGuard.DumpWithRowidAsync(down, ReportGuard.Contents));
        }
        SqliteConnection.ClearAllPools();
    }

    [Fact]
    public async Task Upgrade_FromPreTask035Database_HasAllSixTriggers_AndBlocksReplace()
    {
        await using var database = new Task026Database();
        Directory.CreateDirectory(database.Directory);
        await using (var db = database.Context()) await db.GetService<IMigrator>().MigrateAsync("20261221122641_AddIdentityAuthentication");
        await using var seedDatabase = await Task026Database.CreateAsync();
        await using var seedConnection = new SqliteConnection(seedDatabase.ConnectionString);
        await seedConnection.OpenAsync();
        var targets = await SeedAsync(seedDatabase.Context, seedConnection, "P53");
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        await LegacySchema.CopyIntersectingAsync(seedDatabase.FilePath, connection);
        Assert.Equal(0, await Task026Data.ScalarAsync(connection, "SELECT COUNT(*) FROM sqlite_master WHERE name = 'AuditEvents'"));
        Assert.Equal(0, await ReportGuard.TriggerCountAsync(connection, ReportVersionTriggers.InsertGuardNames));
        Assert.Equal(3, await Task026Data.ScalarAsync(connection, "SELECT COUNT(*) FROM ReportRecords"));
        Assert.Equal(2, await Task026Data.ScalarAsync(connection, "SELECT COUNT(*) FROM ReportRecordContents"));
        var contents = await ReportGuard.DumpWithRowidAsync(connection, ReportGuard.Contents);

        await using (var db = database.Context()) await db.Database.MigrateAsync();
        Assert.Equal(6, await ReportGuard.TriggerCountAsync(connection, ReportVersionTriggers.AllNames));
        Assert.Equal(contents, await ReportGuard.DumpWithRowidAsync(connection, ReportGuard.Contents));
        await ReportGuard.AssertAllTamperingRejectedAsync(connection, await ReportGuard.TargetsAsync(connection, targets.Id, targets.OtherId, targets.LegacyId));
    }

    [Fact]
    public async Task MsaBackup_BackupAndRestore_KeepsInsertGuards_AndRestoredDatabaseBlocksReplace()
    {
        using var temp = new Task032Support.TempDir();
        var path = temp.Combine("data", "msa-analyzer.db");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var options = new DbContextOptionsBuilder<AnalyzerDbContext>().UseSqlite($"Data Source={path};Pooling=False").Options;
        await using (var db = new AnalyzerDbContext(options)) await db.Database.MigrateAsync();
        ReportGuard.Targets targets;
        (List<string> Records, List<string> Contents) atBackup;
        await using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            await connection.OpenAsync();
            targets = await SeedAsync(() => new AnalyzerDbContext(options), connection, "B53");
            atBackup = await ReportGuard.SnapshotAsync(connection);
        }
        var backup = SqliteBackupTool.Backup(path, temp.Combine("backup"), BackupKind.Daily);
        Assert.True(backup.Success, backup.Error);
        await using (var copy = new SqliteConnection($"Data Source={backup.FilePath};Mode=ReadOnly;Pooling=False"))
        {
            await copy.OpenAsync();
            Assert.Equal(6, await ReportGuard.TriggerCountAsync(copy, ReportVersionTriggers.AllNames));
        }
        // Sau sao lưu có thêm một báo cáo; khôi phục đưa về đúng điểm sao lưu và vẫn có đủ trigger.
        await using (var db = new AnalyzerDbContext(options))
        {
            var (s, r) = await Task026Data.GrrWithRunAsync(db, "B53-SAU");
            await Task026Data.Service(db, new DelegateRenderer()).IssueAsync("grr", s, r, "pdf", default);
        }
        SqliteConnection.ClearAllPools();
        var restore = SqliteBackupTool.Restore(backup.FilePath!, path);
        Assert.True(restore.Success, restore.Error);
        await using (var restored = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            await restored.OpenAsync();
            Assert.Equal(6, await ReportGuard.TriggerCountAsync(restored, ReportVersionTriggers.AllNames));
            var now = await ReportGuard.SnapshotAsync(restored);
            Assert.Equal(atBackup.Records, now.Records);
            Assert.Equal(atBackup.Contents, now.Contents);
            await ReportGuard.AssertAllTamperingRejectedAsync(restored, targets);
        }
        SqliteConnection.ClearAllPools();
    }

    [Fact]
    public void TriggerSql_UsesExistingMessage_AndCoversEveryUniqueKey()
    {
        Assert.Equal("Phiên bản báo cáo đã phát hành chỉ được thêm, không được sửa hoặc xóa.", ReportVersionTriggers.Message);
        var records = ReportVersionTriggers.CreateRecordsInsertGuard;
        Assert.StartsWith("CREATE TRIGGER \"TR_ReportRecords_NoReplace\" BEFORE INSERT ON \"ReportRecords\" ", records, StringComparison.Ordinal);
        foreach (var fragment in new[] { "\"Id\" = NEW.\"Id\"", "rowid = NEW.rowid", "\"ReportCode\" = NEW.\"ReportCode\"",
                     "\"StudyId\" = NEW.\"StudyId\" AND \"ReportVersion\" = NEW.\"ReportVersion\"", "NEW.rowid <> -1" })
            Assert.Contains(fragment, records, StringComparison.Ordinal);
        var contents = ReportVersionTriggers.CreateContentsInsertGuard;
        Assert.StartsWith("CREATE TRIGGER \"TR_ReportRecordContents_NoReplace\" BEFORE INSERT ON \"ReportRecordContents\" ", contents, StringComparison.Ordinal);
        Assert.Contains("\"ReportRecordId\" = NEW.\"ReportRecordId\"", contents, StringComparison.Ordinal);
        Assert.Contains("rowid = NEW.rowid", contents, StringComparison.Ordinal);
        Assert.All(ReportVersionTriggers.CreateInsertGuards, sql => Assert.Contains($"RAISE(ABORT, '{ReportVersionTriggers.Message}')", sql, StringComparison.Ordinal));
        Assert.Equal(["DROP TRIGGER IF EXISTS \"TR_ReportRecords_NoReplace\";", "DROP TRIGGER IF EXISTS \"TR_ReportRecordContents_NoReplace\";"],
            ReportVersionTriggers.DropInsertGuards);
    }

    [Fact]
    public async Task ExplicitZeroOrNegativeRowid_TargetingRowsWrittenOutsideTheApp_IsAlsoRejected()
    {
        await using var database = await Task026Database.CreateAsync();
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        var targets = await SeedAsync(database.Context, connection, "Z53");
        var columns = await ReportGuard.ColumnsAsync(connection, ReportGuard.Records);
        var self = $"\"Id\" = {ReportGuard.Lit(targets.Id)}";
        // Công cụ ngoài ghi dòng mới với rowid 0 và -5 (chèn mới: được); REPLACE theo đúng các rowid đó phải bị chặn.
        var n = 300;
        Dictionary<string, string> Fresh() => new()
        {
            ["Id"] = ReportGuard.Lit(ReportGuard.NewId()), ["ReportVersion"] = (n++).ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["ReportCode"] = ReportGuard.Lit("Z53-RAW-" + n)
        };
        foreach (var rowid in new[] { "0", "-5" })
            Assert.Equal(1, await Task026Data.ExecuteAsync(connection, ReportGuard.Copy("INSERT", ReportGuard.Records, columns, self, Fresh(), rowid)));
        var before = await ReportGuard.DumpWithRowidAsync(connection, ReportGuard.Records);
        foreach (var rowid in new[] { "0", "-5" })
        {
            var error = await Assert.ThrowsAsync<SqliteException>(() =>
                Task026Data.ExecuteAsync(connection, ReportGuard.Copy("REPLACE", ReportGuard.Records, columns, self, Fresh(), rowid)));
            Assert.Contains(ReportVersionTriggers.Message, error.Message, StringComparison.Ordinal);
        }
        Assert.Equal(before, await ReportGuard.DumpWithRowidAsync(connection, ReportGuard.Records));
    }
}
