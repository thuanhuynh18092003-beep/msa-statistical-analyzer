using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Migrations;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Web.ViewModels;

namespace MSA.Analyzer.Tests.Task026;

/// <summary>
/// TASK-026 AC-11: migration <c>AddReportVersionHistory</c> trên bản sao CSDL lược đồ cũ có dữ liệu (Study GR&amp;R/AR&amp;R, run hiện hành
/// và lịch sử, Study lưu trữ, dòng <c>ReportRecords</c> cũ): không mất/đổi dòng nào, integrity ok, foreign_key_check rỗng; Down chạy được.
/// Đặt biến môi trường <c>MSA_TASK026_MIGRATION_EVIDENCE</c> để lưu bản CSDL trước/sau làm bằng chứng.
/// </summary>
[Collection(Task026Collection.Name)]
public sealed class ReportVersionMigrationTests
{
    private const string Previous = "20261123032141_AddArrAnalysisRuns";
    private const string Target = "AddReportVersionHistory";
    private static readonly string[] OldReportColumns = ["Id", "StudyId", "AnalysisResultVersion", "ReportVersion", "GeneratedAtUtc"];

    [Fact]
    public async Task Migration_OnPopulatedPreviousSchema_KeepsAllRows_AddsTriggers_AndDownWorks()
    {
        await using var database = new Task026Database();
        Directory.CreateDirectory(database.Directory);
        Guid grr, grrOld, grrNew, arr, arrRun, archived;
        Guid legacyGrr = Guid.NewGuid(), legacyArr = Guid.NewGuid();
        // TASK-035: dữ liệu dựng bằng dịch vụ trên CSDL tạm đủ lược đồ, chép sang lược đồ cũ đúng các cột cũ (LegacySchema).
        await using (var db = database.Context())
        {
            await db.GetService<IMigrator>().MigrateAsync(Previous);
            Assert.DoesNotContain(await db.Database.GetAppliedMigrationsAsync(), m => m.EndsWith(Target, StringComparison.Ordinal));
        }
        await using var seedDatabase = await Task026Database.CreateAsync();
        await using (var db = seedDatabase.Context())
        {
            (grr, grrOld) = await Task026Data.GrrWithRunAsync(db, "MIG-GRR");
            grrNew = await Task026Data.AnalyzeGrrAsync(db, grr, 6.5m);
            (arr, arrRun) = await Task026Data.ArrWithRunAsync(db, "MIG-ARR");
            (archived, _) = await Task026Data.ArrWithRunAsync(db, "MIG-ARCH");
            await new StudyService(db).ArchiveAsync(archived, (await db.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == archived)).ConcurrencyToken);
            // Dòng ReportRecords cũ (lược đồ trước TASK-026 chỉ có 5 cột).
            await db.ExecuteSqlRawInWriteTransactionAsync("INSERT INTO \"ReportRecords\" (\"Id\", \"StudyId\", \"AnalysisResultVersion\", \"ReportVersion\", \"GeneratedAtUtc\") VALUES ({0}, {1}, 2, 1, {2})",
                legacyGrr, grr, new DateTime(2026, 11, 20, 1, 2, 3, DateTimeKind.Utc));
            await db.ExecuteSqlRawInWriteTransactionAsync("INSERT INTO \"ReportRecords\" (\"Id\", \"StudyId\", \"AnalysisResultVersion\", \"ReportVersion\", \"GeneratedAtUtc\") VALUES ({0}, {1}, 1, 1, {2})",
                legacyArr, arr, new DateTime(2026, 11, 21, 4, 5, 6, DateTimeKind.Utc));
        }

        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        await MSA.Analyzer.Tests.Task035.LegacySchema.CopyIntersectingAsync(seedDatabase.FilePath, connection);
        var tables = await TablesAsync(connection);
        Assert.DoesNotContain("ReportRecordContents", tables);
        var before = new Dictionary<string, List<string>>();
        foreach (var table in tables.Where(t => t is not ("ReportRecords" or "__EFMigrationsHistory" or "__EFMigrationsLock")))
            before[table] = await Task026Data.DumpAsync(connection, table);
        var reportsBefore = await OldReportRowsAsync(connection);
        Assert.Equal(2, reportsBefore.Count);
        Assert.True(before["GrrAnalysisRuns"].Count == 2 && before["ArrAnalysisRuns"].Count == 2);
        SaveEvidence(connection, "task026-before.db");

        // TASK-035: so dòng ngay sau đúng migration TASK-026 (migration TASK-035 thêm cột người thực hiện, kiểm ở Task035).
        await using (var db = database.Context()) await db.GetService<IMigrator>().MigrateAsync("20261214142632_" + Target);

        // Không mất/đổi dòng nào; dòng ReportRecords cũ giữ nguyên 5 cột cũ, các cột mới đều NULL.
        foreach (var (table, rows) in before) Assert.Equal(rows, await Task026Data.DumpAsync(connection, table));
        Assert.Equal(reportsBefore, await OldReportRowsAsync(connection));
        Assert.Equal(0, await Task026Data.ScalarAsync(connection,
            "SELECT COUNT(*) FROM ReportRecords WHERE COALESCE(ReportCode, RunKind, RunId, RunAlgorithmVersion, RunWasHistorical, Format, FileName, SizeBytes, Sha256, LayoutVersion, GeneratedByUserId) IS NOT NULL"));
        Assert.Equal(0, await Task026Data.ScalarAsync(connection, "SELECT COUNT(*) FROM ReportRecordContents"));
        Assert.Equal(4, await Task026Data.ScalarAsync(connection,
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'trigger' AND name IN ('" + string.Join("','", ReportVersionTriggers.Names) + "')"));
        await AssertIntegrityAsync(connection);
        SaveEvidence(connection, "task026-after.db");
        await using (var db = database.Context()) await db.Database.MigrateAsync();

        // Dòng cũ: nhãn "dữ liệu cũ", không có tệp, tải lại trả null (404 ở tầng Web). Phát hành mới tiếp số sau dòng cũ.
        await using (var db = database.Context())
        {
            var service = Task026Data.Service(db, new DelegateRenderer());
            var rows = (await service.SearchAsync(new(), default)).Items;
            Assert.Equal(2, rows.Count);
            Assert.All(rows, r => Assert.True(r.IsLegacy && !r.HasContent));
            Assert.Equal(["BC001 (dữ liệu cũ)", "BC001 (dữ liệu cũ)"], rows.Select(ReportVersionDisplay.Code));
            Assert.Null(await service.GetFileAsync(legacyGrr, default));
            Assert.Null(await service.GetFileAsync(legacyArr, default));
            var issued = (await service.IssueAsync("grr", grr, grrNew, "pdf", default))!;
            Assert.Equal(("MIG-GRR-BC002", 2), (issued.ReportCode, issued.ReportVersion));
            Assert.True((await service.IssueAsync("grr", grr, grrOld, "xlsx", default))!.ReportVersion == 3);
            Assert.Equal("MIG-ARCH-BC001", (await service.IssueAsync("arr", archived, (await db.ArrAnalysisRuns.Where(x => x.StudyId == archived).Select(x => x.Id).SingleAsync()), "pdf", default))!.ReportCode);
            Assert.Equal(StudyStatus.Reported, (await db.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == grr)).Status);
            Assert.Equal(arrRun, (await service.GetSourceAsync("arr", arr, arrRun, default))!.RunId);
        }
        await AssertIntegrityAsync(connection);

        // Down (chỉ trên bản sao; không chạy trên CSDL thật): xóa trigger trước, bỏ bảng nội dung và cột mới, giữ mọi dòng cũ.
        var downCopy = Path.Combine(database.Directory, "down.db");
        await using (var copy = new SqliteConnection($"Data Source={downCopy};Pooling=False"))
        {
            await copy.OpenAsync();
            connection.BackupDatabase(copy);
        }
        var downOptions = new DbContextOptionsBuilder<MSA.Analyzer.Infrastructure.Data.AnalyzerDbContext>().UseSqlite($"Data Source={downCopy};Pooling=False").Options;
        await using (var db = new MSA.Analyzer.Infrastructure.Data.AnalyzerDbContext(downOptions))
            await db.GetService<IMigrator>().MigrateAsync(Previous);
        await using (var down = new SqliteConnection($"Data Source={downCopy};Pooling=False"))
        {
            await down.OpenAsync();
            Assert.DoesNotContain("ReportRecordContents", await TablesAsync(down));
            Assert.Equal(0, await Task026Data.ScalarAsync(down, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'trigger'"));
            Assert.Equal(0, await Task026Data.ScalarAsync(down, "SELECT COUNT(*) FROM pragma_table_info('ReportRecords') WHERE name = 'ReportCode'"));
            Assert.Equal(5, await Task026Data.ScalarAsync(down, "SELECT COUNT(*) FROM ReportRecords"));
            // TASK-035: Down của migration TASK-035 dựng lại bảng run (SQLite) nên thứ tự cột có thể khác; so theo tập cột=giá trị của từng dòng.
            static List<string> Columns(IEnumerable<string> dump) => dump.Select(r => string.Join("|", r.Split('|').Order(StringComparer.Ordinal))).Order(StringComparer.Ordinal).ToList();
            foreach (var (table, rows) in before.Where(x => x.Key is not "AnalysisStudies")) Assert.Equal(Columns(rows), Columns(await Task026Data.DumpAsync(down, table)));
            await AssertIntegrityAsync(down);
        }
        SqliteConnection.ClearAllPools();
    }

    private static async Task<List<string>> TablesAsync(SqliteConnection connection)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' ORDER BY name";
        await using var reader = await command.ExecuteReaderAsync();
        var names = new List<string>();
        while (await reader.ReadAsync()) names.Add(reader.GetString(0));
        return names;
    }

    private static async Task<List<string>> OldReportRowsAsync(SqliteConnection connection)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {string.Join(", ", OldReportColumns.Select(c => $"\"{c}\""))} FROM ReportRecords ORDER BY Id";
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string>();
        while (await reader.ReadAsync())
            rows.Add(string.Join("|", Enumerable.Range(0, reader.FieldCount).Select(i => Convert.ToString(reader.GetValue(i), System.Globalization.CultureInfo.InvariantCulture))));
        return rows;
    }

    private static async Task AssertIntegrityAsync(SqliteConnection connection)
    {
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "PRAGMA integrity_check";
            Assert.Equal("ok", (string?)await command.ExecuteScalarAsync());
        }
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "PRAGMA foreign_key_check";
            await using var reader = await command.ExecuteReaderAsync();
            Assert.False(await reader.ReadAsync());
        }
    }

    private static void SaveEvidence(SqliteConnection source, string fileName)
    {
        var directory = Environment.GetEnvironmentVariable("MSA_TASK026_MIGRATION_EVIDENCE");
        if (string.IsNullOrWhiteSpace(directory)) return;
        Directory.CreateDirectory(directory);
        using var destination = new SqliteConnection($"Data Source={Path.Combine(directory, fileName)};Pooling=False");
        destination.Open();
        source.BackupDatabase(destination);
    }
}
