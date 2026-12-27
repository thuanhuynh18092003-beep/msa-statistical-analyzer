using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using MSA.Analyzer.Core.Auditing;
using MSA.Analyzer.Infrastructure.Auditing;
using MSA.Analyzer.Infrastructure.Migrations;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Tests.Task026;
using MSA.Analyzer.Web.ViewModels;

namespace MSA.Analyzer.Tests.Task035;

/// <summary>
/// TASK-035 (ADR-002 §9 mục 9): nâng cấp từ lược đồ TASK-034 có dữ liệu. Không mất/đổi dòng nào; cột người thực hiện mới đều NULL
/// (dữ liệu cũ hiển thị "Không xác định (trước khi có đăng nhập)"); đúng một sự kiện <c>System.AuthEnabled</c>; trigger chỉ thêm có mặt;
/// Down (trên bản sao) bỏ bảng và cột mới, giữ dòng cũ.
/// </summary>
public sealed class AuditMigrationTests
{
    private const string Previous = "20261221122641_AddIdentityAuthentication";

    private static readonly Dictionary<string, string[]> NewColumns = new()
    {
        ["AnalysisStudies"] = ["CreatedByUserId", "UpdatedByUserId"],
        ["GrrAnalysisRuns"] = ["ExecutedByUserId"],
        ["ArrAnalysisRuns"] = ["ExecutedByUserId"],
    };

    /// <summary>Cột do migration sau TASK-035 thêm (MigrateAsync chạy tới migration cuối): TASK-039 token dữ liệu phân tích (kiểm ở Task039).</summary>
    private static readonly Dictionary<string, string[]> LaterColumns = new()
    {
        ["AnalysisStudies"] = ["AnalysisDataToken", "AnalysisDataTokenBase"],
    };

    [Fact]
    public async Task Migration_OnPopulatedTask034Schema_KeepsRows_NewColumnsNull_OneAuthEnabledEvent_TriggersPresent_AndDownWorks()
    {
        await using var database = new Task026Database();
        Directory.CreateDirectory(database.Directory);
        await using (var db = database.Context())
        {
            await db.GetService<IMigrator>().MigrateAsync(Previous);
            Assert.DoesNotContain(await db.Database.GetAppliedMigrationsAsync(), m => m == AuditTriggers.MigrationId);
        }
        Guid grr, grrRun, arr, arrRun;
        await using var seedDatabase = await Task026Database.CreateAsync();
        await using (var seed = seedDatabase.Context())
        {
            (grr, grrRun) = await Task026Data.GrrWithRunAsync(seed, "MIG35-GRR");
            (arr, arrRun) = await Task026Data.ArrWithRunAsync(seed, "MIG35-ARR");
            Assert.NotNull(await Task026Data.Service(seed).IssueAsync("grr", grr, grrRun, "xlsx", default));
        }
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        await LegacySchema.CopyIntersectingAsync(seedDatabase.FilePath, connection);
        Assert.Equal(0, await Task026Data.ScalarAsync(connection, "SELECT COUNT(*) FROM sqlite_master WHERE name = 'AuditEvents'"));

        var tablesBefore = await TablesAsync(connection);
        var before = new Dictionary<string, List<string>>();
        foreach (var table in tablesBefore.Where(t => t is not ("__EFMigrationsHistory" or "__EFMigrationsLock")))
            before[table] = await Task026Data.DumpAsync(connection, table);
        Assert.True(before["GrrAnalysisRuns"].Count == 1 && before["ArrAnalysisRuns"].Count == 1 && before["AnalysisStudies"].Count == 2 &&
                    before["ReportRecords"].Count == 1);
        SaveEvidence(connection, "task035-before.db");

        await using (var db = database.Context()) await db.Database.MigrateAsync();

        // Bảng mới của TASK-035 là AuditEvents (TASK-044 thêm 5 bảng tem QR, chỉ thêm); mọi dòng cũ giữ nguyên trên các cột cũ; cột mới đều NULL.
        var addedTables = (await TablesAsync(connection)).Except(tablesBefore).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "AuditEvents" }.Concat(MSA.Analyzer.Infrastructure.Migrations.QrLabelTriggers.Tables).Order(StringComparer.Ordinal).ToArray(), addedTables);
        foreach (var (table, rows) in before)
            Assert.Equal(Normalize(rows), Normalize(Without(await Task026Data.DumpAsync(connection, table),
                [.. NewColumns.GetValueOrDefault(table) ?? [], .. LaterColumns.GetValueOrDefault(table) ?? []])));
        foreach (var (table, columns) in NewColumns)
            foreach (var column in columns)
            {
                Assert.Equal(1, await Task026Data.ScalarAsync(connection, $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = '{column}' AND \"notnull\" = 0"));
                Assert.Equal(0, await Task026Data.ScalarAsync(connection, $"SELECT COUNT(*) FROM \"{table}\" WHERE \"{column}\" IS NOT NULL"));
            }
        Assert.Equal(0, await Task026Data.ScalarAsync(connection, "SELECT COUNT(*) FROM ReportRecords WHERE GeneratedByUserId IS NOT NULL"));
        // Đúng một sự kiện mốc System.AuthEnabled (người dùng hệ thống, không có tài khoản).
        Assert.Equal(1, await Task026Data.ScalarAsync(connection, "SELECT COUNT(*) FROM AuditEvents"));
        Assert.Equal(1, await Task026Data.ScalarAsync(connection,
            $"SELECT COUNT(*) FROM AuditEvents WHERE Id = '{AuditTriggers.AuthEnabledEventId.ToString().ToUpperInvariant()}' AND Action = 'System.AuthEnabled' " +
            "AND Outcome = 'Success' AND UserId IS NULL AND UserName = 'system' AND StudyId IS NULL AND CorrelationId = 'migration'"));
        Assert.Equal(2, await Task026Data.ScalarAsync(connection,
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'trigger' AND name IN ('" + string.Join("','", AuditTriggers.Names) + "')"));
        await AssertIntegrityAsync(connection);
        SaveEvidence(connection, "task035-after.db");

        // Dữ liệu cũ đọc và hiển thị được: người thực hiện "Không xác định (trước khi có đăng nhập)".
        await using (var db = database.Context())
        {
            var audit = new AuditQueryService(db);
            var view = (await new GrrWorksheetService(db).GetAnalysisAsync(grr, grrRun, default))!;
            Assert.Null(view.ExecutedByUserId);
            Assert.Equal(ActorDisplay.Unknown, ActorDisplay.Of(view.ExecutedByUserId, await audit.UserLabelsAsync([view.ExecutedByUserId], default)));
            var worksheet = new ArrWorksheetService(db);
            var arrView = (await new ArrAnalysisService(db, worksheet, new MSA.Analyzer.Core.ARR.AttributeAgreementCalculator()).GetAsync(arr, arrRun, default))!;
            Assert.Null(arrView.Run.ExecutedByUserId);
            var study = (await new StudyService(db).GetAsync(grr))!;
            Assert.Null(study.CreatedByUserId);
            Assert.Null(study.UpdatedByUserId);
            Assert.Equal("Không xác định (trước khi có đăng nhập)", ActorDisplay.Unknown);
            var row = Assert.Single(await Task026Data.Service(db).RecentAsync(grr, null, 5, default));
            Assert.Equal(ReportVersionDisplay.UnknownCreator, ReportVersionDisplay.Creator(row));
            var (studyEvents, total) = await audit.ForStudyAsync(grr, AuditQueryService.StudyTabSize, default);
            Assert.Empty(studyEvents);
            Assert.Equal(0, total);
        }
        // Thao tác mới sau nâng cấp ghi người thực hiện và sự kiện.
        await using (var db = database.Context())
        {
            var trail = TestAudit.Trail("u-after", "sau.nang.cap");
            var studies = new StudyService(db, trail);
            var current = (await studies.GetAsync(grr))!;
            await studies.ArchiveAsync(grr, current.ConcurrencyToken);
            Assert.Equal("u-after", (await db.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == grr)).UpdatedByUserId);
            Assert.Null((await db.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == grr)).CreatedByUserId);
            Assert.Equal(1, await db.AuditEvents.CountAsync(x => x.StudyId == grr && x.Action == AuditActions.StudyArchive && x.UserId == "u-after"));
        }

        // Down (chỉ trên bản sao): bỏ trigger, bảng AuditEvents và các cột mới; giữ mọi dòng cũ.
        var downCopy = Path.Combine(database.Directory, "down.db");
        await using (var copy = new SqliteConnection($"Data Source={downCopy};Pooling=False"))
        {
            await copy.OpenAsync();
            connection.BackupDatabase(copy);
        }
        await using (var db = new MSA.Analyzer.Infrastructure.Data.AnalyzerDbContext(
                         new DbContextOptionsBuilder<MSA.Analyzer.Infrastructure.Data.AnalyzerDbContext>().UseSqlite($"Data Source={downCopy};Pooling=False").Options))
            await db.GetService<IMigrator>().MigrateAsync(Previous);
        await using (var down = new SqliteConnection($"Data Source={downCopy};Pooling=False"))
        {
            await down.OpenAsync();
            Assert.Equal(tablesBefore, await TablesAsync(down));
            Assert.Equal(0, await Task026Data.ScalarAsync(down, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'trigger' AND name LIKE 'TR_AuditEvents%'"));
            foreach (var (table, columns) in NewColumns)
                foreach (var column in columns)
                    Assert.Equal(0, await Task026Data.ScalarAsync(down, $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = '{column}'"));
            foreach (var (table, rows) in before.Where(x => x.Key is not "AnalysisStudies"))
                Assert.Equal(Normalize(rows), Normalize(await Task026Data.DumpAsync(down, table)));
            Assert.Equal(2, await Task026Data.ScalarAsync(down, "SELECT COUNT(*) FROM AnalysisStudies"));
            await AssertIntegrityAsync(down);
        }
        SqliteConnection.ClearAllPools();
    }

    [Fact]
    public async Task Migration_OnNewDatabase_WritesExactlyOneAuthEnabledEvent_AndReRunIsNoOp()
    {
        await using var database = await Task026Database.CreateAsync();
        await using (var db = database.Context()) await db.Database.MigrateAsync();
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        Assert.Equal(1, await Task026Data.ScalarAsync(connection, "SELECT COUNT(*) FROM AuditEvents WHERE Action = 'System.AuthEnabled'"));
        Assert.Equal(1, await Task026Data.ScalarAsync(connection, "SELECT COUNT(*) FROM AuditEvents"));
        await using (var db = database.Context())
        {
            var entry = await db.AuditEvents.AsNoTracking().SingleAsync();
            Assert.InRange(entry.OccurredAtUtc, DateTime.UtcNow.AddMinutes(-5), DateTime.UtcNow.AddMinutes(1));
            Assert.Equal("{\"migration\":\"" + AuditTriggers.MigrationId + "\"}", entry.Details);
            var page = await new AuditQueryService(db).SearchAsync(new(), default);
            Assert.Equal(AuditActions.SystemAuthEnabled, Assert.Single(page.Items).Action);
            Assert.Equal("Hệ thống", ActorDisplay.Of(page.Items[0]));
        }
        await AssertIntegrityAsync(connection);
    }

    internal static async Task<List<string>> TablesAsync(SqliteConnection connection)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' ORDER BY name";
        var names = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) names.Add(reader.GetString(0));
        return names;
    }

    /// <summary>Bỏ các cặp cột=giá trị của cột mới khỏi một bản dump.</summary>
    private static IEnumerable<string> Without(IEnumerable<string> rows, string[] columns) =>
        rows.Select(r => string.Join("|", r.Split('|').Where(pair => !columns.Any(c => pair.StartsWith(c + "=", StringComparison.Ordinal)))));

    /// <summary>So theo tập cột=giá trị của từng dòng (Down của SQLite dựng lại bảng nên thứ tự cột có thể khác).</summary>
    private static List<string> Normalize(IEnumerable<string> rows) =>
        rows.Select(r => string.Join("|", r.Split('|').Order(StringComparer.Ordinal))).Order(StringComparer.Ordinal).ToList();

    private static async Task AssertIntegrityAsync(SqliteConnection connection)
    {
        await using (var check = connection.CreateCommand())
        {
            check.CommandText = "PRAGMA integrity_check";
            Assert.Equal("ok", (await check.ExecuteScalarAsync())?.ToString());
        }
        await using (var fk = connection.CreateCommand())
        {
            fk.CommandText = "PRAGMA foreign_key_check";
            await using var reader = await fk.ExecuteReaderAsync();
            Assert.False(await reader.ReadAsync());
        }
    }

    /// <summary>Lưu bản CSDL trước/sau nâng cấp làm bằng chứng nếu biến môi trường MSA_TASK035_MIGRATION_EVIDENCE được đặt (không bắt buộc).</summary>
    private static void SaveEvidence(SqliteConnection connection, string name)
    {
        var directory = Environment.GetEnvironmentVariable("MSA_TASK035_MIGRATION_EVIDENCE");
        if (string.IsNullOrWhiteSpace(directory)) return;
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, name);
        if (File.Exists(path)) File.Delete(path);
        using var target = new SqliteConnection($"Data Source={path};Pooling=False");
        target.Open();
        connection.BackupDatabase(target);
    }
}
