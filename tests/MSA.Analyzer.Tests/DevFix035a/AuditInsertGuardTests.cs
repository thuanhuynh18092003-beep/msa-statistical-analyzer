using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using MSA.Analyzer.Core.Auditing;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Migrations;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Tests.Task026;
using MSA.Analyzer.Tests.Task032;
using MSA.Analyzer.Tests.Task035;
using MSA.Backup;

namespace MSA.Analyzer.Tests.DevFix035a;

/// <summary>
/// DEV-FIX-035A (BUG-051, ADR-002 §4.6 quy tắc 2, §9 mục 9): bảng <c>AuditEvents</c> chỉ thêm với <b>mọi</b> dạng DML trên SQLite thật —
/// <c>REPLACE INTO</c>, <c>INSERT OR REPLACE</c> (trùng Id hoặc trùng rowid), UPSERT, <c>UPDATE</c> (kể cả <c>UPDATE OR REPLACE</c>),
/// <c>DELETE</c> — bị từ chối, dòng cũ giữ nguyên cả <c>rowid</c>, dù <c>recursive_triggers</c> tắt (mặc định) hay bật. INSERT dòng mới của
/// ứng dụng vẫn chạy. Nâng cấp từ CSDL ở trạng thái <c>85e682b</c> (đã có <c>AddAuditTrail</c>) và từ CSDL trước TASK-035 đều có trigger mới;
/// sao lưu/khôi phục bằng MSA.Backup giữ trigger.
/// </summary>
public sealed class AuditInsertGuardTests
{
    private const string Columns = "Id, OccurredAtUtc, UserId, UserName, Action, Outcome, StudyId, RunId, DatasetVersion, Details, ClientIp, CorrelationId";

    private static string Values(string id) =>
        $"'{id}', '2026-01-01 00:00:00', NULL, 'gia-mao', 'User.Create', 'Success', NULL, NULL, NULL, '{{\"sua\":\"bang REPLACE\"}}', NULL, 'qc'";

    /// <summary>Mọi cột kèm <c>rowid</c>, theo rowid: REPLACE thành công sẽ đổi nội dung hoặc rowid của dòng.</summary>
    internal static async Task<List<string>> DumpWithRowidAsync(SqliteConnection connection)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT rowid, {Columns} FROM AuditEvents ORDER BY rowid";
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string>();
        while (await reader.ReadAsync())
            rows.Add(string.Join("|", Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? "NULL" : Convert.ToString(reader.GetValue(i), System.Globalization.CultureInfo.InvariantCulture))));
        return rows;
    }

    /// <summary>Các lệnh ghi đè/sửa/xóa một sự kiện đã có (<paramref name="id"/>, <paramref name="rowid"/>); <paramref name="otherId"/> là Id của dòng khác.</summary>
    internal static IEnumerable<(string Name, string Sql)> TamperStatements(string id, long rowid, string otherId) =>
    [
        ("REPLACE INTO (trùng Id)", $"REPLACE INTO AuditEvents ({Columns}) VALUES ({Values(id)})"),
        ("INSERT OR REPLACE (trùng Id)", $"INSERT OR REPLACE INTO AuditEvents ({Columns}) VALUES ({Values(id)})"),
        ("REPLACE INTO (trùng rowid, Id mới)", $"REPLACE INTO AuditEvents (rowid, {Columns}) VALUES ({rowid}, {Values(Guid.NewGuid().ToString().ToUpperInvariant())})"),
        ("INSERT OR REPLACE (trùng _rowid_, Id mới)", $"INSERT OR REPLACE INTO AuditEvents (_rowid_, {Columns}) VALUES ({rowid}, {Values(Guid.NewGuid().ToString().ToUpperInvariant())})"),
        ("INSERT OR REPLACE … SELECT * (toàn bảng)", "INSERT OR REPLACE INTO AuditEvents SELECT * FROM AuditEvents"),
        ("REPLACE INTO … SELECT (một dòng, đổi tên)", $"REPLACE INTO AuditEvents ({Columns}) SELECT Id, OccurredAtUtc, UserId, 'x', Action, Outcome, StudyId, RunId, DatasetVersion, Details, ClientIp, CorrelationId FROM AuditEvents WHERE Id = '{id}'"),
        ("INSERT trùng Id", $"INSERT INTO AuditEvents ({Columns}) VALUES ({Values(id)})"),
        ("INSERT OR IGNORE trùng Id", $"INSERT OR IGNORE INTO AuditEvents ({Columns}) VALUES ({Values(id)})"),
        ("INSERT OR ROLLBACK trùng Id", $"INSERT OR ROLLBACK INTO AuditEvents ({Columns}) VALUES ({Values(id)})"),
        ("UPSERT ON CONFLICT(Id) DO UPDATE", $"INSERT INTO AuditEvents ({Columns}) VALUES ({Values(id)}) ON CONFLICT(Id) DO UPDATE SET UserName = 'gia-mao'"),
        ("UPSERT ON CONFLICT DO UPDATE", $"INSERT INTO AuditEvents ({Columns}) VALUES ({Values(id)}) ON CONFLICT DO UPDATE SET Details = '{{}}'"),
        ("UPDATE", $"UPDATE AuditEvents SET UserName = 'gia-mao' WHERE Id = '{id}'"),
        ("UPDATE OR REPLACE (đổi Id sang Id dòng khác)", $"UPDATE OR REPLACE AuditEvents SET Id = '{otherId}' WHERE Id = '{id}'"),
        ("UPDATE OR REPLACE (đổi rowid sang rowid dòng khác)", $"UPDATE OR REPLACE AuditEvents SET rowid = (SELECT rowid FROM AuditEvents WHERE Id = '{otherId}') WHERE Id = '{id}'"),
        ("DELETE một dòng", $"DELETE FROM AuditEvents WHERE Id = '{id}'"),
        ("DELETE toàn bảng", "DELETE FROM AuditEvents"),
    ];

    /// <summary>Chạy từng lệnh: phải lỗi với thông điệp của trigger; bảng (cả rowid) không đổi sau mỗi lệnh.</summary>
    internal static async Task AssertAllTamperingRejectedAsync(SqliteConnection connection)
    {
        var target = await FirstNonSystemAsync(connection);
        string other;
        await using (var select = connection.CreateCommand())
        {
            select.CommandText = $"SELECT Id FROM AuditEvents WHERE Id <> '{target.Id}' ORDER BY rowid LIMIT 1";
            other = (string)(await select.ExecuteScalarAsync())!;
        }
        var before = await DumpWithRowidAsync(connection);
        foreach (var (name, sql) in TamperStatements(target.Id, target.Rowid, other))
        {
            var error = await Assert.ThrowsAsync<SqliteException>(() => Task026Data.ExecuteAsync(connection, sql));
            Assert.True(error.Message.Contains(AuditTriggers.Message, StringComparison.Ordinal), $"{name}: {error.Message}");
            Assert.True(before.SequenceEqual(await DumpWithRowidAsync(connection)), $"{name}: bảng AuditEvents đã bị đổi");
        }
    }

    private static async Task<(string Id, long Rowid)> FirstNonSystemAsync(SqliteConnection connection)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT Id, rowid FROM AuditEvents WHERE Action <> 'System.AuthEnabled' ORDER BY rowid LIMIT 1";
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync(), "Cần ít nhất một sự kiện ngoài System.AuthEnabled");
        return (reader.GetString(0), reader.GetInt64(1));
    }

    private static async Task<Task026Database> DatabaseWithEventsAsync(string code)
    {
        var database = await Task026Database.CreateAsync();
        await using var db = database.Context();
        var trail = TestAudit.Trail("u-guard", "nguoi.ghi");
        var id = await new StudyService(db, trail).CreateAsync(Task026Data.GrrRequest(code));
        db.ChangeTracker.Clear();
        var study = (await new StudyService(db).GetAsync(id))!;
        await new StudyService(db, trail).ArchiveAsync(id, study.ConcurrencyToken);
        return database;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AllTamperingDml_IsRejected_RowsAndRowidsUnchanged_RegardlessOfRecursiveTriggers(bool recursiveTriggers)
    {
        await using var database = await DatabaseWithEventsAsync("GUARD-DML");
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        await Task026Data.ExecuteAsync(connection, $"PRAGMA recursive_triggers = {(recursiveTriggers ? "ON" : "OFF")}");
        Assert.Equal(recursiveTriggers ? 1 : 0, await Task026Data.ScalarAsync(connection, "PRAGMA recursive_triggers"));
        Assert.Equal(3, await Task026Data.ScalarAsync(connection, "SELECT COUNT(*) FROM AuditEvents"));
        await AssertAllTamperingRejectedAsync(connection);
        // Trong một giao dịch tường minh cũng vậy (lệnh lỗi không để lại thay đổi khi commit).
        var beforeTransaction = await DumpWithRowidAsync(connection);
        var first = await FirstNonSystemAsync(connection);
        await using (var transaction = connection.BeginTransaction())
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"REPLACE INTO AuditEvents ({Columns}) VALUES ({Values(first.Id)})";
            await Assert.ThrowsAsync<SqliteException>(() => command.ExecuteNonQueryAsync());
            await transaction.CommitAsync();
        }
        Assert.Equal(beforeTransaction, await DumpWithRowidAsync(connection));
        await using var check = connection.CreateCommand();
        check.CommandText = "PRAGMA integrity_check";
        Assert.Equal("ok", (await check.ExecuteScalarAsync())?.ToString());
    }

    [Fact]
    public async Task NewEvents_StillInsert_ByApplication_RawInsert_ExplicitNewRowid_AndReplaceWithoutConflict()
    {
        await using var database = await DatabaseWithEventsAsync("GUARD-INSERT");
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        var before = await DumpWithRowidAsync(connection);
        var maxRowid = await Task026Data.ScalarAsync(connection, "SELECT MAX(rowid) FROM AuditEvents");

        // Ứng dụng: sự kiện trong giao dịch nghiệp vụ và sự kiện ngoài giao dịch (AuditLog).
        await using (var db = database.Context())
        {
            await new StudyService(db, TestAudit.Trail("u-guard", "nguoi.ghi")).CreateAsync(Task026Data.GrrRequest("GUARD-INSERT-2"));
            var log = new MSA.Analyzer.Infrastructure.Auditing.AuditLog(new TestScopeFactory(database), TestAudit.Trail("u-guard", "nguoi.ghi"),
                new MSA.Analyzer.Infrastructure.Auditing.AuditFailureThrottle(TimeProvider.System), Microsoft.Extensions.Logging.Abstractions.NullLogger<MSA.Analyzer.Infrastructure.Auditing.AuditLog>.Instance);
            await log.RecordAsync(AuditActions.ReportDownload);
            Assert.True(await log.TryRecordSecurityAsync(AuditActions.AuthLoginFailed, AuditOutcomes.Failed, "ip:1", overrideUser: true, userName: "system"));
        }
        // SQL thô: Id mới (rowid tự cấp, kể cả rowid NULL tường minh), rowid mới tường minh, REPLACE/INSERT OR REPLACE không xung đột.
        foreach (var sql in new[]
                 {
                     $"INSERT INTO AuditEvents ({Columns}) VALUES ({Values(Guid.NewGuid().ToString().ToUpperInvariant())})",
                     $"INSERT INTO AuditEvents (rowid, {Columns}) VALUES (NULL, {Values(Guid.NewGuid().ToString().ToUpperInvariant())})",
                     $"INSERT INTO AuditEvents (rowid, {Columns}) VALUES ({maxRowid + 100}, {Values(Guid.NewGuid().ToString().ToUpperInvariant())})",
                     $"REPLACE INTO AuditEvents ({Columns}) VALUES ({Values(Guid.NewGuid().ToString().ToUpperInvariant())})",
                     $"INSERT OR REPLACE INTO AuditEvents ({Columns}) VALUES ({Values(Guid.NewGuid().ToString().ToUpperInvariant())})",
                     $"INSERT INTO AuditEvents ({Columns}) VALUES ({Values(Guid.NewGuid().ToString().ToUpperInvariant())}) ON CONFLICT(Id) DO NOTHING",
                 })
            Assert.Equal(1, await Task026Data.ExecuteAsync(connection, sql));

        var after = await DumpWithRowidAsync(connection);
        Assert.Equal(before.Count + 3 + 6, after.Count);
        Assert.Equal(before, after.Take(before.Count)); // dòng cũ giữ nguyên, đúng thứ tự rowid
    }

    [Fact]
    public async Task Upgrade_From85e682bState_AddsGuard_KeepsEvents_AndDownRemovesOnlyNewTrigger()
    {
        await using var database = new Task026Database();
        Directory.CreateDirectory(database.Directory);
        await using (var db = database.Context())
        {
            // Trạng thái CSDL của snapshot 85e682b: migration cuối là AddAuditTrail (có 2 trigger UPDATE/DELETE, chưa có trigger INSERT).
            await db.GetService<IMigrator>().MigrateAsync(AuditTriggers.MigrationId);
        }
        // TASK-039: AnalysisStudy có cột mới (AnalysisDataToken…), dịch vụ hiện hành không ghi được trên lược đồ cũ; dựng dữ liệu trên CSDL tạm
        // đủ lược đồ rồi chép sang đúng các cột cũ (LegacySchema, như các test nâng cấp khác).
        await using var seedDatabase = await Task026Database.CreateAsync();
        await using (var seed = seedDatabase.Context())
        {
            var trail = TestAudit.Trail("u-old", "nguoi.cu");
            var id = await new StudyService(seed, trail).CreateAsync(Task026Data.GrrRequest("GUARD-UPG"));
            seed.ChangeTracker.Clear();
            var study = (await new StudyService(seed).GetAsync(id))!;
            await new StudyService(seed, trail).ArchiveAsync(id, study.ConcurrencyToken);
        }
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        await LegacySchema.CopyIntersectingAsync(seedDatabase.FilePath, connection);
        Assert.Equal(0, await TriggerCountAsync(connection, AuditTriggers.InsertGuardName));
        Assert.Equal(2, await TriggerCountAsync(connection, AuditTriggers.Names));
        var before = await DumpWithRowidAsync(connection);

        await using (var db = database.Context())
        {
            // DEV-FIX-053: các migration bổ sung sau (ReportVersionInsertGuard…) cũng đang chờ; migration chờ đầu tiên phải là AuditEventsInsertGuard.
            Assert.Equal(AuditTriggers.InsertGuardMigrationId, (await db.Database.GetPendingMigrationsAsync()).First());
            await db.Database.MigrateAsync();
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        }
        Assert.Equal(3, await TriggerCountAsync(connection, AuditTriggers.AllNames));
        Assert.Equal(before, await DumpWithRowidAsync(connection));
        await AssertAllTamperingRejectedAsync(connection);

        // Down (chỉ trên bản sao) về AddAuditTrail: chỉ gỡ trigger mới; dữ liệu và 2 trigger cũ giữ nguyên. Ở trạng thái đó REPLACE lại
        // ghi đè được (tái hiện BUG-051 — đối chứng rằng trigger mới là thứ chặn).
        var downCopy = Path.Combine(database.Directory, "down.db");
        await using (var copy = new SqliteConnection($"Data Source={downCopy};Pooling=False"))
        {
            await copy.OpenAsync();
            connection.BackupDatabase(copy);
        }
        await using (var db = new AnalyzerDbContext(new DbContextOptionsBuilder<AnalyzerDbContext>().UseSqlite($"Data Source={downCopy};Pooling=False").Options))
            await db.GetService<IMigrator>().MigrateAsync(AuditTriggers.MigrationId);
        await using (var down = new SqliteConnection($"Data Source={downCopy};Pooling=False"))
        {
            await down.OpenAsync();
            Assert.Equal(0, await TriggerCountAsync(down, AuditTriggers.InsertGuardName));
            Assert.Equal(2, await TriggerCountAsync(down, AuditTriggers.Names));
            Assert.Equal(before, await DumpWithRowidAsync(down));
            var target = await FirstNonSystemAsync(down);
            Assert.Equal(1, await Task026Data.ExecuteAsync(down, $"REPLACE INTO AuditEvents ({Columns}) VALUES ({Values(target.Id)})"));
            Assert.NotEqual(before, await DumpWithRowidAsync(down));
        }
        SqliteConnection.ClearAllPools();
    }

    [Fact]
    public async Task Upgrade_FromPreTask035Database_HasAllThreeTriggers_AndBlocksReplace()
    {
        await using var database = new Task026Database();
        Directory.CreateDirectory(database.Directory);
        await using (var db = database.Context()) await db.GetService<IMigrator>().MigrateAsync("20261221122641_AddIdentityAuthentication");
        await using var seedDatabase = await Task026Database.CreateAsync();
        await using (var seed = seedDatabase.Context()) await Task026Data.GrrWithRunAsync(seed, "GUARD-PRE35");
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        await LegacySchema.CopyIntersectingAsync(seedDatabase.FilePath, connection);
        Assert.Equal(0, await Task026Data.ScalarAsync(connection, "SELECT COUNT(*) FROM sqlite_master WHERE name = 'AuditEvents'"));

        await using (var db = database.Context()) await db.Database.MigrateAsync();
        Assert.Equal(3, await TriggerCountAsync(connection, AuditTriggers.AllNames));
        // Sau nâng cấp chỉ có sự kiện mốc; thêm một sự kiện của ứng dụng rồi thử mọi dạng ghi đè.
        await using (var db = database.Context())
            await new StudyService(db, TestAudit.Trail("u-new", "nguoi.moi")).CreateAsync(Task026Data.GrrRequest("GUARD-PRE35-NEW"));
        Assert.Equal(2, await Task026Data.ScalarAsync(connection, "SELECT COUNT(*) FROM AuditEvents"));
        await AssertAllTamperingRejectedAsync(connection);
    }

    [Fact]
    public async Task MsaBackup_BackupAndRestore_KeepsInsertGuard_AndRestoredDatabaseBlocksReplace()
    {
        using var temp = new Task032Support.TempDir();
        var database = temp.Combine("data", "msa-analyzer.db");
        Directory.CreateDirectory(Path.GetDirectoryName(database)!);
        var options = new DbContextOptionsBuilder<AnalyzerDbContext>().UseSqlite($"Data Source={database};Pooling=False").Options;
        await using (var db = new AnalyzerDbContext(options))
        {
            await db.Database.MigrateAsync();
            await new StudyService(db, TestAudit.Trail("u-bk", "sao.luu")).CreateAsync(Task026Data.GrrRequest("GUARD-BK"));
        }
        List<string> atBackup;
        await using (var connection = new SqliteConnection($"Data Source={database};Pooling=False"))
        {
            await connection.OpenAsync();
            atBackup = await DumpWithRowidAsync(connection);
        }
        var backup = SqliteBackupTool.Backup(database, temp.Combine("backup"), BackupKind.Daily);
        Assert.True(backup.Success, backup.Error);
        await using (var copy = new SqliteConnection($"Data Source={backup.FilePath};Mode=ReadOnly;Pooling=False"))
        {
            await copy.OpenAsync();
            Assert.Equal(3, await TriggerCountAsync(copy, AuditTriggers.AllNames));
        }
        // Sau sao lưu có thêm sự kiện; khôi phục đưa về đúng điểm sao lưu và vẫn có đủ trigger.
        await using (var db = new AnalyzerDbContext(options))
            await new StudyService(db, TestAudit.Trail("u-bk", "sao.luu")).CreateAsync(Task026Data.GrrRequest("GUARD-BK-2"));
        SqliteConnection.ClearAllPools();
        var restore = SqliteBackupTool.Restore(backup.FilePath!, database);
        Assert.True(restore.Success, restore.Error);
        await using (var restored = new SqliteConnection($"Data Source={database};Pooling=False"))
        {
            await restored.OpenAsync();
            Assert.Equal(3, await TriggerCountAsync(restored, AuditTriggers.AllNames));
            Assert.Equal(atBackup, await DumpWithRowidAsync(restored));
            await AssertAllTamperingRejectedAsync(restored);
        }
        SqliteConnection.ClearAllPools();
    }

    private static Task<long> TriggerCountAsync(SqliteConnection connection, params string[] names) =>
        Task026Data.ScalarAsync(connection,
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'trigger' AND tbl_name = 'AuditEvents' AND name IN ('" + string.Join("','", names) + "')");
}
