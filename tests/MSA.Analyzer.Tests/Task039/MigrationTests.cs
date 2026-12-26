using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using MSA.Analyzer.Core.ARR;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Migrations;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Tests.Task026;
using MSA.Analyzer.Tests.Task035;

namespace MSA.Analyzer.Tests.Task039;

/// <summary>
/// TASK-039 mục 1, AC1-6, AC1-7, AC1-10 (T-M1..T-M3, T-L1, T-L2): nâng cấp từ lược đồ <c>accept/TASK-037</c> (migration cuối
/// <c>ReportVersionInsertGuard</c>) có dữ liệu; mô phỏng bản cũ ghi sau bản mới (rollback); migration chỉ <c>ADD COLUMN</c>.
/// </summary>
[Collection(Task026Collection.Name)]
public sealed class MigrationTests
{
    public const string Task037Migration = "20261225150000_ReportVersionInsertGuard";
    public const string Task039Migration = "20261225170000_AddAnalysisDataToken";

    private sealed record Legacy(Task026Database Database, SqliteConnection Connection, Guid Grr, Guid GrrOld, Guid GrrNew, Guid Arr, Guid ArrRun,
        Guid Report) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await Connection.DisposeAsync();
            await Database.DisposeAsync();
        }
    }

    /// <summary>
    /// CSDL ở lược đồ TASK-037 có dữ liệu như bản cũ đã ghi: GR&amp;R có run lịch sử và run hiện hành, AR&amp;R có run hiện hành,
    /// một báo cáo đã phát hành. Dữ liệu dựng bằng dịch vụ trên CSDL tạm đủ lược đồ rồi chép đúng các cột cũ (LegacySchema;
    /// run hiện hành mang <c>SnapshotToken = ConcurrencyToken</c> như bản cũ).
    /// </summary>
    private static async Task<Legacy> LegacyAsync(string prefix)
    {
        var database = new Task026Database();
        Directory.CreateDirectory(database.Directory);
        await using (var db = database.Context()) await db.GetService<IMigrator>().MigrateAsync(Task037Migration);
        Guid grr, grrOld, grrNew, arr, arrRun, report;
        await using (var seedDatabase = await Task026Database.CreateAsync())
        {
            await using (var db = seedDatabase.Context())
            {
                (grr, grrOld) = await Task026Data.GrrWithRunAsync(db, prefix + "-G");
                grrNew = await Task026Data.AnalyzeGrrAsync(db, grr, 6.5m);
                (arr, arrRun) = await Task026Data.ArrWithRunAsync(db, prefix + "-A");
                report = (await Task026Data.Service(db, new DelegateRenderer()).IssueAsync("arr", arr, arrRun, "xlsx", default))!.Id;
            }
            var target = new SqliteConnection(database.ConnectionString);
            await target.OpenAsync();
            await LegacySchema.CopyIntersectingAsync(seedDatabase.FilePath, target);
            return new(database, target, grr, grrOld, grrNew, arr, arrRun, report);
        }
    }

    private static async Task<(bool GrrOld, bool GrrNew, bool Arr)> HistoricalAsync(AnalyzerDbContext db, Legacy l)
    {
        db.ChangeTracker.Clear();
        var grr = new GrrWorksheetService(db);
        var arr = new ArrAnalysisService(db, new ArrWorksheetService(db), new AttributeAgreementCalculator());
        return ((await grr.GetAnalysisAsync(l.Grr, l.GrrOld, default))!.IsHistorical, (await grr.GetAnalysisAsync(l.Grr, l.GrrNew, default))!.IsHistorical,
            (await arr.GetAsync(l.Arr, l.ArrRun, default))!.IsHistorical);
    }

    private static async Task<Dictionary<string, List<string>>> DumpAsync(SqliteConnection connection, params string[] tables)
    {
        var dump = new Dictionary<string, List<string>>();
        foreach (var table in tables) dump[table] = await Task026Data.DumpAsync(connection, table);
        return dump;
    }

    private static readonly string[] Unchanged = ["GrrAnalysisRuns", "ArrAnalysisRuns", "ReportRecords", "ReportRecordContents", "GrrObservations",
        "ArrAssessments", "ArrReferences", "StudyConfigurations", "AuditEvents"];

    /// <summary>Dòng AnalysisStudies bỏ hai cột mới (để so với dòng trước nâng cấp).</summary>
    private static async Task<List<string>> StudiesWithoutNewColumnsAsync(SqliteConnection connection) =>
        (await Task026Data.DumpAsync(connection, "AnalysisStudies"))
            .Select(r => string.Join("|", r.Split('|').Where(c => !c.StartsWith("AnalysisDataToken", StringComparison.Ordinal)))).ToList();

    /// <summary>T-M1 (AC1-6): sau migrate, run giữ đúng trạng thái; byte của run và ReportRecords không đổi; hai cột mới null.</summary>
    [Fact]
    public async Task Upgrade_FromTask037Schema_KeepsRunsAndStatuses()
    {
        await using var l = await LegacyAsync("M39");
        var studiesBefore = await Task026Data.DumpAsync(l.Connection, "AnalysisStudies");
        Assert.DoesNotContain(studiesBefore, r => r.Contains("AnalysisDataToken", StringComparison.Ordinal));
        var before = await DumpAsync(l.Connection, Unchanged);
        Assert.True(before["GrrAnalysisRuns"].Count == 2 && before["ArrAnalysisRuns"].Count == 1 && before["ReportRecords"].Count == 1);

        await using (var db = l.Database.Context())
        {
            // TASK-041: migration bổ sung sau (AnalysisRunAppendOnlyGuard) cũng đang chờ; kiểm riêng migration TASK-039.
            Assert.Equal(Task039Migration, (await db.Database.GetPendingMigrationsAsync()).First());
            await db.GetService<IMigrator>().MigrateAsync(Task039Migration);
        }
        Assert.Equal(before, await DumpAsync(l.Connection, Unchanged));
        Assert.Equal(studiesBefore, await StudiesWithoutNewColumnsAsync(l.Connection));
        foreach (var column in new[] { "AnalysisDataToken", "AnalysisDataTokenBase" })
        {
            Assert.Equal(1, await Task026Data.ScalarAsync(l.Connection,
                $"SELECT COUNT(*) FROM pragma_table_info('AnalysisStudies') WHERE name = '{column}' AND \"notnull\" = 0 AND dflt_value IS NULL"));
            Assert.Equal(0, await Task026Data.ScalarAsync(l.Connection, $"SELECT COUNT(*) FROM AnalysisStudies WHERE {column} IS NOT NULL"));
        }
        await using (var db = l.Database.Context())
        {
            Assert.Equal((true, false, false), await HistoricalAsync(db, l));
            Assert.Equal(StudyStatus.Analyzed, (await db.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == l.Grr)).Status);
            Assert.Equal(StudyStatus.Reported, (await db.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == l.Arr)).Status);
            var history = (await new GrrWorksheetService(db).GetHistoryAsync(l.Grr, 1, default))!.Entries;
            Assert.Equal([false, true], history.OrderBy(x => x.RunId == l.GrrOld).Select(x => x.IsHistorical));
            var source = (await Task026Data.Service(db, new DelegateRenderer()).GetSourceAsync("arr", l.Arr, l.ArrRun, default))!;
            Assert.False(source.IsHistorical);
        }
        Assert.Equal(before, await DumpAsync(l.Connection, Unchanged)); // đọc không ghi
        Assert.Equal(0, await Task026Data.ScalarAsync(l.Connection, "SELECT COUNT(*) FROM pragma_integrity_check WHERE integrity_check <> 'ok'"));
        Assert.Equal(0, await Task026Data.ScalarAsync(l.Connection, "SELECT COUNT(*) FROM pragma_foreign_key_check"));
        SqliteConnection.ClearAllPools();
    }

    /// <summary>
    /// T-L1: dòng cũ (cột null) — sửa mô tả "vật chất hóa" token (<c>AnalysisDataToken</c> = <c>ConcurrencyToken</c> cũ), run hiện hành vẫn hiện hành,
    /// phân tích lại dùng lại run; sửa dữ liệu → lịch sử.
    /// </summary>
    [Fact]
    public async Task LegacyRow_DescriptionEdit_MaterializesToken()
    {
        await using var l = await LegacyAsync("L39");
        await using (var db = l.Database.Context()) await db.Database.MigrateAsync();
        await using var ctx = l.Database.Context();
        var legacy = await ctx.AnalysisStudies.AsNoTracking().Include(x => x.Configuration).SingleAsync(x => x.Id == l.Grr);
        Assert.Null(legacy.AnalysisDataToken);
        var request = Task026Data.GrrRequest("L39-G");
        request.Description = "Sửa mô tả sau nâng cấp";
        await new StudyService(ctx).UpdateAsync(l.Grr, request, legacy.ConcurrencyToken);
        ctx.ChangeTracker.Clear();
        var edited = await ctx.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == l.Grr);
        Assert.Equal(legacy.ConcurrencyToken, edited.AnalysisDataToken);
        Assert.Equal(edited.ConcurrencyToken, edited.AnalysisDataTokenBase);
        Assert.NotEqual(legacy.ConcurrencyToken, edited.ConcurrencyToken);
        Assert.Equal((true, false, false), await HistoricalAsync(ctx, l));
        Assert.Equal(l.GrrNew, await new GrrWorksheetService(ctx).AnalyzeAsync(l.Grr, edited.ConcurrencyToken, edited.DatasetVersion, default));
        Assert.Equal(2, await ctx.GrrAnalysisRuns.CountAsync(x => x.StudyId == l.Grr));

        // Lưu trữ dòng cũ AR&R (D3): vẫn hiện hành.
        var arr = await ctx.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == l.Arr);
        await new StudyService(ctx).ArchiveAsync(l.Arr, arr.ConcurrencyToken);
        Assert.False((await HistoricalAsync(ctx, l)).Arr);

        // Sửa dữ liệu → lịch sử.
        ctx.ChangeTracker.Clear();
        var service = new GrrWorksheetService(ctx);
        var (study, rows) = await service.LoadAsync(l.Grr);
        rows[0] = rows[0] with { Measurement = 6.0m };
        await service.SaveAsync(l.Grr, study.ConcurrencyToken, rows);
        Assert.Equal((true, true, false), await HistoricalAsync(ctx, l));
        SqliteConnection.ClearAllPools();
    }

    /// <summary>T-L2 (D4): run đã thành lịch sử trước nâng cấp (bản cũ sửa mô tả) vẫn lịch sử; phân tích lại tạo run mới (payload trùng).</summary>
    [Fact]
    public async Task LegacyHistoricalRun_StaysHistorical()
    {
        await using var l = await LegacyAsync("H39");
        // Bản cũ sửa mô tả: đổi ConcurrencyToken (và mô tả), không biết cột mới.
        Assert.Equal(1, await Task026Data.ExecuteAsync(l.Connection,
            $"UPDATE AnalysisStudies SET ConcurrencyToken = '{Guid.NewGuid().ToString().ToUpperInvariant()}', Description = 'Sửa bởi bản cũ' WHERE Id = '{l.Grr.ToString().ToUpperInvariant()}'"));
        await using (var db = l.Database.Context()) await db.Database.MigrateAsync();
        await using var ctx = l.Database.Context();
        Assert.Equal((true, true, false), await HistoricalAsync(ctx, l));
        var study = await ctx.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == l.Grr);
        var rerun = await new GrrWorksheetService(ctx).AnalyzeAsync(l.Grr, study.ConcurrencyToken, study.DatasetVersion, default);
        Assert.NotEqual(l.GrrNew, rerun);
        Assert.Equal(3, await ctx.GrrAnalysisRuns.CountAsync(x => x.StudyId == l.Grr));
        var payloads = await ctx.GrrAnalysisRuns.AsNoTracking().Where(x => x.Id == rerun || x.Id == l.GrrNew).Select(x => x.Payload).ToListAsync();
        Assert.Equal(payloads[0], payloads[1]);
        Assert.Equal((true, true, false), await HistoricalAsync(ctx, l));
        Assert.False((await new GrrWorksheetService(ctx).GetAnalysisAsync(l.Grr, rerun, default))!.IsHistorical);
        SqliteConnection.ClearAllPools();
    }

    /// <summary>
    /// T-M2 (AC1-7): bản mới ghi (sửa mô tả → có token phân tích), rồi một bên không biết cột mới (bản cũ khi rollback) đổi
    /// <c>ConcurrencyToken</c> và một số đo → <c>Base</c> lệch, mọi run trước thành lịch sử; phân tích bằng bản mới tạo run có
    /// <c>SnapshotToken = ConcurrencyToken</c>. Bỏ điều kiện <c>Base</c> trong <c>StudyTokens.Effective</c> thì test FAIL (run cũ khớp nhầm).
    /// </summary>
    [Fact]
    public async Task OldWriterAfterNewWriter_FallsBackToConcurrencyToken()
    {
        await using var database = await Task026Database.CreateAsync();
        Guid id, run;
        await using (var db = database.Context())
        {
            (id, run) = await Task026Data.GrrWithRunAsync(db, "R39");
            var s = await db.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == id);
            var request = Task026Data.GrrRequest("R39");
            request.Description = "Bản mới sửa mô tả";
            await new StudyService(db).UpdateAsync(id, request, s.ConcurrencyToken);
            db.ChangeTracker.Clear();
            Assert.False((await new GrrWorksheetService(db).GetAnalysisAsync(id, run, default))!.IsHistorical);
        }
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        var oldToken = Guid.NewGuid().ToString().ToUpperInvariant();
        var key = id.ToString().ToUpperInvariant();
        // Bản cũ lưu một ô: đổi số đo, tăng phiên bản, đổi ConcurrencyToken; hai cột mới giữ giá trị cũ.
        Assert.Equal(1, await Task026Data.ExecuteAsync(connection,
            $"UPDATE GrrObservations SET Measurement = '6.3' WHERE StudyId = '{key}' AND PartId = 'P01' AND OperatorId = 'OP01' AND Trial = 1"));
        Assert.Equal(1, await Task026Data.ExecuteAsync(connection,
            $"UPDATE AnalysisStudies SET ConcurrencyToken = '{oldToken}', DatasetVersion = DatasetVersion + 1 WHERE Id = '{key}'"));
        Assert.Equal(1, await Task026Data.ScalarAsync(connection,
            $"SELECT COUNT(*) FROM AnalysisStudies WHERE Id = '{key}' AND AnalysisDataToken IS NOT NULL AND AnalysisDataTokenBase <> ConcurrencyToken"));

        await using (var db = database.Context())
        {
            var grr = new GrrWorksheetService(db);
            Assert.True((await grr.GetAnalysisAsync(id, run, default))!.IsHistorical);
            Assert.All((await grr.GetHistoryAsync(id, 1, default))!.Entries, e => Assert.True(e.IsHistorical));
            var ready = await grr.GetReadinessAsync(id);
            var rerun = await grr.AnalyzeAsync(id, ready.ConcurrencyToken, ready.DatasetVersion, default);
            Assert.NotEqual(run, rerun);
            var stored = await db.GrrAnalysisRuns.AsNoTracking().SingleAsync(x => x.Id == rerun);
            Assert.Equal(Guid.Parse(oldToken), stored.SnapshotToken);
            Assert.False((await grr.GetAnalysisAsync(id, rerun, default))!.IsHistorical);
            Assert.True((await grr.GetAnalysisAsync(id, run, default))!.IsHistorical);
            // Bản mới ghi lại sau đó: token phân tích được vật chất hóa từ ConcurrencyToken (run bản cũ/bản mới vừa tạo vẫn hiện hành).
            db.ChangeTracker.Clear();
            var request = Task026Data.GrrRequest("R39");
            request.Description = "Bản mới sửa lại";
            await new StudyService(db).UpdateAsync(id, request, Guid.Parse(oldToken));
            db.ChangeTracker.Clear();
            Assert.False((await grr.GetAnalysisAsync(id, rerun, default))!.IsHistorical);
        }
        SqliteConnection.ClearAllPools();
    }

    /// <summary>
    /// T-M3 (AC1-10): SQL của migration chỉ là <c>ALTER TABLE "AnalysisStudies" ADD …</c> (không dựng lại bảng: <c>rootpage</c> và câu lệnh
    /// tạo bảng cũ giữ nguyên tiền tố); số trigger không đổi (AuditEvents 3, bảng báo cáo 6). Down (chỉ trên bản sao) bỏ đúng hai cột.
    /// </summary>
    [Fact]
    public async Task Migration_IsAddColumnOnly_TriggersUnchanged()
    {
        await using var database = new Task026Database();
        Directory.CreateDirectory(database.Directory);
        await using (var db = database.Context())
        {
            var migrator = db.GetService<IMigrator>();
            var script = migrator.GenerateScript(Task037Migration, Task039Migration);
            var statements = script.Split(';').Select(x => x.Trim()).Where(x => x.Length > 0 && !x.StartsWith("--", StringComparison.Ordinal)).ToList();
            Assert.Equal(
                [
                    "BEGIN TRANSACTION",
                    "ALTER TABLE \"AnalysisStudies\" ADD \"AnalysisDataToken\" TEXT NULL",
                    "ALTER TABLE \"AnalysisStudies\" ADD \"AnalysisDataTokenBase\" TEXT NULL",
                ],
                statements.Where(x => !x.Contains("__EFMigrationsHistory", StringComparison.Ordinal) && x != "COMMIT").ToList());
            Assert.DoesNotContain("CREATE TABLE", script, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("UPDATE ", script.Replace("__EFMigrationsHistory", ""), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("DROP ", script, StringComparison.OrdinalIgnoreCase);
            await migrator.MigrateAsync(Task037Migration);
        }
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        async Task<(long Root, string Sql)> TableAsync()
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT rootpage, sql FROM sqlite_master WHERE type = 'table' AND name = 'AnalysisStudies'";
            await using var reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            return (reader.GetInt64(0), reader.GetString(1));
        }
        async Task<long> TriggersAsync(string table) =>
            await Task026Data.ScalarAsync(connection, $"SELECT COUNT(*) FROM sqlite_master WHERE type = 'trigger' AND tbl_name = '{table}'");
        var tableBefore = await TableAsync();
        var indexesBefore = await Task026Data.DumpAsync(connection, "sqlite_master");
        Assert.Equal(3, await TriggersAsync("AuditEvents"));
        Assert.Equal(6, await TriggersAsync("ReportRecords") + await TriggersAsync("ReportRecordContents"));

        // TASK-041: migrate đúng tới migration TASK-039 (migration sau chỉ thêm trigger, kiểm ở Task041).
        await using (var db = database.Context()) await db.GetService<IMigrator>().MigrateAsync(Task039Migration);
        var tableAfter = await TableAsync();
        Assert.Equal(tableBefore.Root, tableAfter.Root);
        Assert.StartsWith(tableBefore.Sql.TrimEnd(')', ' ', '\n', '\r', '\t'), tableAfter.Sql, StringComparison.Ordinal);
        Assert.Equal(3, await TriggersAsync("AuditEvents"));
        Assert.Equal(6, await TriggersAsync("ReportRecords") + await TriggersAsync("ReportRecordContents"));
        // Mọi đối tượng lược đồ khác (bảng, chỉ mục, trigger) giữ nguyên.
        Assert.Equal(indexesBefore.Where(r => !r.Contains("|name=AnalysisStudies|", StringComparison.Ordinal)).ToList(),
            (await Task026Data.DumpAsync(connection, "sqlite_master")).Where(r => !r.Contains("|name=AnalysisStudies|", StringComparison.Ordinal)).ToList());

        // Down (chỉ trên bản sao): bỏ hai cột, giữ dòng.
        await using (var db = database.Context()) await new StudyService(db).CreateAsync(Task026Data.GrrRequest("DOWN39"));
        var downCopy = Path.Combine(database.Directory, "down.db");
        await using (var copy = new SqliteConnection($"Data Source={downCopy};Pooling=False"))
        {
            await copy.OpenAsync();
            connection.BackupDatabase(copy);
        }
        await using (var db = new AnalyzerDbContext(new DbContextOptionsBuilder<AnalyzerDbContext>().UseSqlite($"Data Source={downCopy};Pooling=False").Options))
            await db.GetService<IMigrator>().MigrateAsync(Task037Migration);
        await using (var down = new SqliteConnection($"Data Source={downCopy};Pooling=False"))
        {
            await down.OpenAsync();
            Assert.Equal(0, await Task026Data.ScalarAsync(down, "SELECT COUNT(*) FROM pragma_table_info('AnalysisStudies') WHERE name LIKE 'AnalysisDataToken%'"));
            Assert.Equal(1, await Task026Data.ScalarAsync(down, "SELECT COUNT(*) FROM AnalysisStudies WHERE Code = 'DOWN39'"));
            Assert.Equal(3, await Task026Data.ScalarAsync(down, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'trigger' AND tbl_name = 'AuditEvents'"));
        }
        SqliteConnection.ClearAllPools();
    }
}
