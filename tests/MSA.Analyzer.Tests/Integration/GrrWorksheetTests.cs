using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using MSA.Analyzer.Infrastructure.Entities;
using MSA.Analyzer.Core.GRR;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Logging.Abstractions;
using System.Text;
using System.Globalization;
using Microsoft.Extensions.Primitives;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using MSA.Analyzer.Web.Pages.GRR;

namespace MSA.Analyzer.Tests.Integration;

public sealed class GrrWorksheetTests
{
    [Fact]
    public async Task History_PagesRunsByStudyAndSnapshotWithoutChangingDatabase()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AnalyzerDbContext>().UseSqlite(connection).Options;
        await using var db = new AnalyzerDbContext(options);
        await db.Database.EnsureCreatedAsync();
        var studies = new StudyService(db);
        var request = Request("HISTORY");
        request.NumberOfParts = 2;
        request.NumberOfAppraisers = 2;
        request.NumberOfTrials = 2;
        var id = await studies.CreateAsync(request);
        var other = await studies.CreateAsync(Request("HISTORY-OTHER"));
        var service = new GrrWorksheetService(db);
        Assert.Empty((await service.GetHistoryAsync(id, 1, default))!.Entries);
        Assert.Null(await service.GetHistoryAsync(Guid.NewGuid(), 1, default));
        var (study, rows) = await service.LoadAsync(id);
        decimal[] measurements = [6.25m, 6.35m, 6.45m, 6.55m, 9.25m, 9.35m, 9.45m, 9.55m];
        rows = rows.Select((row, index) => row with { Measurement = measurements[index] }).ToList();
        await service.SaveAsync(id, study.ConcurrencyToken, rows);
        var initial = await service.GetReadinessAsync(id);
        var originalRun = await service.AnalyzeAsync(id, initial.ConcurrencyToken, initial.DatasetVersion, default);

        request.LowerSpecificationLimit = 0;
        request.UpperSpecificationLimit = 20;
        await studies.UpdateAsync(id, request, initial.ConcurrencyToken);
        var configured = await service.GetReadinessAsync(id);
        var configuredRun = await service.AnalyzeAsync(id, configured.ConcurrencyToken, configured.DatasetVersion, default);
        Assert.Equal(initial.DatasetVersion, configured.DatasetVersion);
        Assert.NotEqual(originalRun, configuredRun);

        rows[0] = rows[0] with { Measurement = 6.24m };
        await service.SaveAsync(id, configured.ConcurrencyToken, rows);
        var current = await service.GetReadinessAsync(id);
        var currentRun = await service.AnalyzeAsync(id, current.ConcurrencyToken, current.DatasetVersion, default);
        Assert.Equal(configured.DatasetVersion + 1, current.DatasetVersion);
        Assert.Equal(currentRun, await service.AnalyzeAsync(id, current.ConcurrencyToken, current.DatasetVersion, default));

        var tiedAt = DateTime.UnixEpoch;
        var olderIds = Enumerable.Range(1, 20).Select(index => new Guid(index, 0, 0, new byte[8])).ToArray();
        // TASK-039 (D1): run cùng snapshot hiện hành mang token dữ liệu phân tích của run hiện hành (không còn là ConcurrencyToken).
        var currentSnapshot = (await db.GrrAnalysisRuns.AsNoTracking().SingleAsync(x => x.Id == currentRun)).SnapshotToken;
        db.GrrAnalysisRuns.AddRange(olderIds.Select(runId => new GrrAnalysisRun
        {
            Id = runId, StudyId = id, SnapshotToken = currentSnapshot,
            AlgorithmVersion = $"legacy-{runId}", ExecutedAtUtc = tiedAt
        }));
        db.GrrAnalysisRuns.Add(new GrrAnalysisRun
        {
            Id = Guid.NewGuid(), StudyId = other, SnapshotToken = Guid.NewGuid(),
            AlgorithmVersion = "legacy", ExecutedAtUtc = tiedAt
        });
        await db.SaveChangesAsync();

        await using var changes = connection.CreateCommand();
        changes.CommandText = "SELECT total_changes()";
        var before = await changes.ExecuteScalarAsync();
        var first = (await service.GetHistoryAsync(id, 1, default))!;
        var second = (await service.GetHistoryAsync(id, 2, default))!;
        Assert.Equal(20, first.Entries.Count);
        Assert.True(first.HasNextPage);
        Assert.False(second.HasNextPage);
        var entries = first.Entries.Concat(second.Entries).ToArray();
        Assert.Equal(23, entries.Select(x => x.RunId).Distinct().Count());
        Assert.Equal(olderIds.Reverse(), entries.Skip(3).Select(x => x.RunId));
        Assert.All(entries.Skip(3), x => Assert.False(x.IsHistorical));
        Assert.True(Assert.Single(entries, x => x.RunId == originalRun).IsHistorical);
        Assert.True(Assert.Single(entries, x => x.RunId == configuredRun).IsHistorical);
        Assert.False(Assert.Single(entries, x => x.RunId == currentRun).IsHistorical);
        Assert.Equal("legacy-" + olderIds[^1], entries[3].AlgorithmVersion);
        Assert.Single((await service.GetHistoryAsync(other, 1, default))!.Entries);
        Assert.Null(await service.GetAnalysisAsync(other, currentRun, default));
        Assert.True((await service.GetAnalysisAsync(id, originalRun, default))!.IsHistorical);
        Assert.Equal(before, await changes.ExecuteScalarAsync());
        Assert.Equal(24, await db.GrrAnalysisRuns.CountAsync());
    }

    [Fact]
    public async Task GenerateSaveReload_ProducesNinetyUniqueRows_AndIsolatesStudies()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AnalyzerDbContext>().UseSqlite(connection).Options;
        await using var db = new AnalyzerDbContext(options);
        await db.Database.EnsureCreatedAsync();
        var studies = new StudyService(db);
        var a = await studies.CreateAsync(Request("GRR-A"));
        var b = await studies.CreateAsync(Request("GRR-B"));
        var service = new GrrWorksheetService(db);
        var (studyA, rows) = await service.LoadAsync(a);
        Assert.Equal(90, rows.Count);
        Assert.Equal(90, rows.Select(x => (x.PartId, x.OperatorId, x.Trial)).Distinct().Count());
        var populated = rows.Select((x, i) => i == 0 ? x with { Measurement = 10.012m } : x).ToList();
        await service.SaveAsync(a, studyA.ConcurrencyToken, populated);
        var (_, reloaded) = await service.LoadAsync(a);
        var (_, other) = await service.LoadAsync(b);
        Assert.Equal(10.012m, reloaded[0].Measurement);
        Assert.All(other, x => Assert.Null(x.Measurement));
        Assert.Single(await db.GrrObservations.ToListAsync());
    }

    [Fact]
    public async Task DuplicateRow_IsRejectedWithoutPartialWrite()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AnalyzerDbContext>().UseSqlite(connection).Options;
        await using var db = new AnalyzerDbContext(options);
        await db.Database.EnsureCreatedAsync();
        var id = await new StudyService(db).CreateAsync(Request("GRR-C"));
        var service = new GrrWorksheetService(db);
        var (study, rows) = await service.LoadAsync(id);
        rows[1] = rows[0] with { Measurement = 1.23m };
        await Assert.ThrowsAsync<StudyOperationException>(() => service.SaveAsync(id, study.ConcurrencyToken, rows));
        Assert.Empty(await db.GrrObservations.ToListAsync());
    }

    [Fact]
    public async Task UpdateClearAndRepeatedSave_PreserveOtherMeasurements()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AnalyzerDbContext>().UseSqlite(connection).Options;
        await using var db = new AnalyzerDbContext(options);
        await db.Database.EnsureCreatedAsync();
        var id = await new StudyService(db).CreateAsync(Request("GRR-CRUD"));
        var service = new GrrWorksheetService(db);
        var (study, rows) = await service.LoadAsync(id);
        rows[0] = rows[0] with { Measurement = 0m };
        rows[1] = rows[1] with { Measurement = -1.123456m };
        var token = await service.SaveAsync(id, study.ConcurrencyToken, rows);
        rows[0] = rows[0] with { Measurement = 2.5m };
        token = await service.SaveAsync(id, token, rows);
        token = await service.SaveAsync(id, token, rows);
        Assert.Equal(2, await db.GrrObservations.CountAsync());
        rows[0] = rows[0] with { Measurement = null };
        await service.SaveAsync(id, token, rows);
        var (_, reloaded) = await service.LoadAsync(id);
        Assert.Null(reloaded[0].Measurement);
        Assert.Equal(-1.123456m, reloaded[1].Measurement);
        Assert.Single(await db.GrrObservations.ToListAsync());
        Assert.Contains(await service.ValidateAnalysisReadinessAsync(id), x => x.Contains("89"));
    }

    [Theory]
    [InlineData("100000000000000000000", "0.00000001")]
    [InlineData("0", "0.000000000000000000000001")]
    public async Task Analyze_PreservesDecimalDifferences(string origin, string scale)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new AnalyzerDbContext(new DbContextOptionsBuilder<AnalyzerDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        var (id, request, rows) = await SeedBenchmark(db);
        decimal factor = decimal.Parse(scale, CultureInfo.InvariantCulture);
        decimal offset = decimal.Parse(origin, CultureInfo.InvariantCulture);
        var data = rows.Select(x => x with { Measurement = offset + factor * (x.Measurement!.Value * 4) }).ToList();
        var service = new GrrWorksheetService(db);
        var initial = await service.GetReadinessAsync(id);
        var token = await service.SaveAsync(id, initial.ConcurrencyToken, data);
        var ready = await service.GetReadinessAsync(id);
        var run = await service.AnalyzeAsync(id, token, ready.DatasetVersion, default);
        var stats = (await service.GetAnalysisAsync(id, run, default))!.Snapshot.Statistics;
        Assert.Equal("WITHOUT_INTERACTION", stats.SelectedModel);
        double squaredScale = Math.Pow((double)(factor * 4), 2);
        Assert.Equal(32, stats.Full[0].Ss / squaredScale, 11);
        Assert.Equal(1.7, stats.Final[2].Ms!.Value / squaredScale, 11);
        Assert.Equal(3.275, stats.Components[4].ReportedVariance!.Value / squaredScale, 11);
        Assert.Equal(data.Select(x => x.Measurement), (await service.LoadAsync(id)).Rows.Select(x => x.Measurement));
        Assert.Equal(ready.DatasetVersion, (await service.GetReadinessAsync(id)).DatasetVersion);
    }

    [Theory]
    [InlineData("P99", "OP01", 1)]
    [InlineData("P01", "OP99", 1)]
    [InlineData("P01", "OP01", 0)]
    [InlineData("P01", "OP01", 3)]
    [InlineData(null, null, 0)]
    public async Task Analyze_RejectsInvalidKeysAndDoesNotBorrowObservations(string? part, string? op, int trial)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new AnalyzerDbContext(new DbContextOptionsBuilder<AnalyzerDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        var (id, request, rows) = await SeedBenchmark(db);
        var service = new GrrWorksheetService(db);
        var before = await service.GetReadinessAsync(id);
        rows[0] = rows[0] with { Measurement = null };
        await service.SaveAsync(id, before.ConcurrencyToken, rows);
        request.Code = "OTHER-KEY";
        var other = await new StudyService(db).CreateAsync(request);
        db.GrrObservations.Add(new GrrObservation { Id = Guid.NewGuid(), StudyId = part is null ? other : id,
            PartId = part ?? "P01", OperatorId = op ?? "OP01", Trial = part is null ? 1 : trial, Measurement = 9m });
        await db.SaveChangesAsync();
        var ready = await service.GetReadinessAsync(id);
        Assert.False(ready.IsReady);
        Assert.Equal(7, ready.ValidCombinations);
        if (part is not null) Assert.Contains(ready.Issues, x => x.Contains("ngoài cấu hình"));
        await Assert.ThrowsAsync<StudyOperationException>(() => service.AnalyzeAsync(id, ready.ConcurrencyToken, ready.DatasetVersion, default));
        Assert.Empty(await db.GrrAnalysisRuns.ToListAsync());
        Assert.Equal(8, await db.GrrObservations.CountAsync());
    }

    [Theory]
    [InlineData(1, 2, 2, false)]
    [InlineData(2, 1, 2, false)]
    [InlineData(2, 2, 1, false)]
    [InlineData(2, 2, 2, true)]
    public async Task Analyze_RejectsUnsupportedStudyOrDimensions(int parts, int ops, int trials, bool arr)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new AnalyzerDbContext(new DbContextOptionsBuilder<AnalyzerDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        var request = Request("INVALID-DESIGN");
        request.NumberOfParts = parts; request.NumberOfAppraisers = ops; request.NumberOfTrials = trials;
        if (arr) { request.Type = StudyType.Arr; request.AnalysisMethod = AnalysisMethodCatalog.AttributeAgreement; }
        // TASK-030 (SPEC-GRR-LIMITS LIM-001..003): GR&R có chiều = 1 không còn tạo được qua StudyService; tạo 2×2×2 đủ số đo,
        // rồi đặt cấu hình cũ bằng SQL (mô phỏng CSDL trước TASK-030). Trước TASK-030 test này tạo trực tiếp qua CreateAsync.
        if (!arr) request.NumberOfParts = request.NumberOfAppraisers = request.NumberOfTrials = 2;
        var id = await new StudyService(db).CreateAsync(request);
        var study = (await new StudyService(db).GetAsync(id))!;
        var service = new GrrWorksheetService(db);
        if (!arr)
        {
            var (_, rows) = await service.LoadAsync(id);
            await service.SaveAsync(id, study.ConcurrencyToken, rows.Select(x => x with { Measurement = 1m }).ToList());
            await Task030.LegacyStudies.SetConfigurationAsync(db, id, parts, ops, trials);
            study = (await new StudyService(db).GetAsync(id))!;
        }
        var error = await Assert.ThrowsAsync<StudyOperationException>(() => service.AnalyzeAsync(id, study.ConcurrencyToken, study.DatasetVersion, default));
        Assert.Contains(arr ? "không thuộc loại GR&R" : GrrConfigurationLimits.LegacyMessage(parts, ops, trials), error.Message);
        Assert.Empty(await db.GrrAnalysisRuns.ToListAsync());
        Assert.Equal(study, await new StudyService(db).GetAsync(id));
    }

    private static async Task<(Guid Id, StudySaveRequest Request, List<GrrWorksheetRow> Rows)> SeedBenchmark(AnalyzerDbContext db)
    {
        var request = Request("CLOSEOUT-BENCH");
        request.NumberOfParts = request.NumberOfAppraisers = request.NumberOfTrials = 2;
        request.LowerSpecificationLimit = 0; request.UpperSpecificationLimit = 16;
        var id = await new StudyService(db).CreateAsync(request);
        var service = new GrrWorksheetService(db);
        var (study, rows) = await service.LoadAsync(id);
        decimal[] values = [6.25m, 8.25m, 7.75m, 9.75m, 9.75m, 11.75m, 12.25m, 14.25m];
        rows = rows.Select((row, i) => row with { Measurement = values[i] }).ToList();
        await service.SaveAsync(id, study.ConcurrencyToken, rows);
        return (id, request, rows);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Analyze_SerializesConcurrentWriter_ThenMarksResultHistorical(bool configuration)
    {
        var directory = Directory.CreateTempSubdirectory("msa-closeout-");
        var cs = $"Data Source={Path.Combine(directory.FullName, "sqlite.db")};Default Timeout=1;Pooling=False";
        try
        {
            var options = new DbContextOptionsBuilder<AnalyzerDbContext>().UseSqlite(cs).Options;
            await using var seed = new AnalyzerDbContext(options);
            await seed.Database.EnsureCreatedAsync();
            var (id, request, rows) = await SeedBenchmark(seed);
            var before = await new GrrWorksheetService(seed).GetReadinessAsync(id);
            request.UpperSpecificationLimit = 32;
            rows[0] = rows[0] with { Measurement = 100m };
            async Task WriteB()
            {
                await using var client = new AnalyzerDbContext(options);
                if (configuration) await new StudyService(client).UpdateAsync(id, request, before.ConcurrencyToken);
                else await new GrrWorksheetService(client).SaveAsync(id, before.ConcurrencyToken, rows);
            }
            // DEV-FIX-031A: người ghi B (người dùng khác) chen vào lúc A đang ghi run. Khóa SQLite là thật (kết nối ngoài cổng nhận
            // "database is locked"); B của ứng dụng bị chặn (chờ cổng ghi, hoặc thử lại SQLite khi cổng tắt) và chỉ ghi được sau khi A commit.
            Task? writerB = null;
            var checkpoint = new BeforeAnalysisInsert(async () =>
            {
                var locked = await Record.ExceptionAsync(() => TestSqlite.BeginImmediateAsync(cs));
                var sqlite = locked as SqliteException ?? locked?.InnerException as SqliteException;
                Assert.NotNull(sqlite);
                Assert.Contains(sqlite.SqliteErrorCode, new[] { 5, 6 });
                writerB = OtherUser.Start(WriteB);
                await OtherUser.AssertBlockedAsync(writerB);
            });
            await using var a = new AnalyzerDbContext(new DbContextOptionsBuilder<AnalyzerDbContext>()
                .UseSqlite(cs).AddInterceptors(checkpoint).Options);
            var service = new GrrWorksheetService(a);
            var resultId = await service.AnalyzeAsync(id, before.ConcurrencyToken, before.DatasetVersion, default);
            Assert.True(checkpoint.Reached);
            await writerB!;
            await using var verify = new AnalyzerDbContext(options);
            var reader = new GrrWorksheetService(verify);
            var after = await reader.GetReadinessAsync(id);
            var result = (await reader.GetAnalysisAsync(id, resultId, default))!;
            Assert.True(result.IsHistorical);
            Assert.Equal(before.DatasetVersion, result.DatasetVersion);
            Assert.Equal(16m, result.Snapshot.Usl);
            Assert.Equal(3.275, result.Snapshot.Statistics.Components[4].ReportedVariance!.Value, 12);
            var (study, current) = await reader.LoadAsync(id);
            Assert.Equal(configuration ? 32m : 16m, study.Configuration.UpperSpecificationLimit);
            Assert.Equal(configuration ? 6.25m : 100m, current[0].Measurement);
            Assert.Equal(before.DatasetVersion + (configuration ? 0 : 1), after.DatasetVersion);
            Assert.Single(await verify.GrrAnalysisRuns.ToListAsync());
        }
        finally { directory.Delete(true); }
    }

    private sealed class BeforeAnalysisInsert(Func<Task> atSnapshot) : SaveChangesInterceptor
    {
        public bool Reached { get; private set; }
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<GrrAnalysisRun>().Any(x => x.State == EntityState.Added))
            {
                Reached = true;
                await atSnapshot();
            }
            return result;
        }
    }

    [Fact]
    public async Task Migration_PreservesPopulatedPreviousSchema_AndSupportsAnalyze()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var backup = new SqliteConnection("Data Source=:memory:");
        await backup.OpenAsync();
        var options = new DbContextOptionsBuilder<AnalyzerDbContext>().UseSqlite(connection).Options;
        await using var db = new AnalyzerDbContext(options);
        await db.GetService<IMigrator>().MigrateAsync("20261114072003_AddStudyProcessInformation");
        // TASK-035: entity có cột mới (người thực hiện), nên dữ liệu được dựng bằng dịch vụ trên CSDL tạm đủ lược đồ rồi chép sang
        // lược đồ cũ đúng các cột cũ (LegacySchema). Cách ghi giữ như trước:
        // DEV-FIX-027A: dữ liệu của lược đồ cũ được ghi như phiên bản trước (chưa có bảng GrrAnalysisRuns),
        // vì SaveAsync hiện hành cần lược đồ đầy đủ để tính lại trạng thái quy trình (BUG-011).
        await using var seedDatabase = await MSA.Analyzer.Tests.Task026.Task026Database.CreateAsync();
        Guid id, arr, historic;
        StudyDetails original;
        StudyDetails? originalArr;
        List<GrrWorksheetRow> rows;
        await using (var seed = seedDatabase.Context())
        {
            var request = Request("CLOSEOUT-BENCH");
            request.NumberOfParts = request.NumberOfAppraisers = request.NumberOfTrials = 2;
            request.LowerSpecificationLimit = 0; request.UpperSpecificationLimit = 16;
            id = await new StudyService(seed).CreateAsync(request);
            decimal[] values = [6.25m, 8.25m, 7.75m, 9.75m, 9.75m, 11.75m, 12.25m, 14.25m];
            rows = (await new GrrWorksheetService(seed).LoadAsync(id)).Rows.Select((row, i) => row with { Measurement = values[i] }).ToList();
            await SaveAsPreviousVersionAsync(seed, id, rows);
            var seedStudies = new StudyService(seed);
            request.Code = "MIGRATION-ARR"; request.Type = StudyType.Arr; request.AnalysisMethod = AnalysisMethodCatalog.AttributeAgreement;
            arr = await seedStudies.CreateAsync(request);
            // TASK-026: dòng ReportRecords của lược đồ cũ chỉ có 5 cột cũ.
            await seed.ExecuteSqlRawInWriteTransactionAsync(
                "INSERT INTO \"ReportRecords\" (\"Id\", \"StudyId\", \"AnalysisResultVersion\", \"ReportVersion\", \"GeneratedAtUtc\") VALUES ({0}, {1}, 1, 1, {2})",
                Guid.NewGuid(), id, DateTime.UtcNow);
            rows[0] = rows[0] with { Measurement = 6.25000000000000000001m };
            await SaveAsPreviousVersionAsync(seed, id, rows);
            await seed.SaveChangesAsync();
            original = (await seedStudies.GetAsync(id))!;
            originalArr = await seedStudies.GetAsync(arr);
            historic = await seed.ReportRecords.AsNoTracking().Select(x => x.Id).SingleAsync();
        }
        await MSA.Analyzer.Tests.Task035.LegacySchema.CopyIntersectingAsync(seedDatabase.FilePath, connection);
        var studies = new StudyService(db);
        var service = new GrrWorksheetService(db);
        connection.BackupDatabase(backup);
        SaveMigrationEvidence(backup, "before.db");
        await db.Database.MigrateAsync();
        var run = await service.AnalyzeAsync(id, original.ConcurrencyToken, original.DatasetVersion, default);
        // Dữ liệu cũ mang cờ lỗi thời/Bản nháp; phân tích thành công chỉ cập nhật trạng thái quy trình (BUG-011),
        // không đổi token, phiên bản dữ liệu hay các trường khác.
        Assert.True(original.AnalysisOutdated);
        Assert.Equal(StudyStatus.Draft, original.Status);
        Assert.Equal(original with { Status = StudyStatus.Analyzed, AnalysisOutdated = false }, await studies.GetAsync(id));
        Assert.Equal(originalArr, await studies.GetAsync(arr));
        Assert.Equal(historic, await db.ReportRecords.AsNoTracking().Select(x => x.Id).SingleAsync());
        Assert.Equal(rows.Select(x => x.Measurement), (await service.LoadAsync(id)).Rows.Select(x => x.Measurement));
        Assert.Equal(run, await service.AnalyzeAsync(id, original.ConcurrencyToken, original.DatasetVersion, default));
        Assert.Equal("ok", (await db.Database.SqlQueryRaw<string>("PRAGMA integrity_check").ToListAsync()).Single());
        await using var check = connection.CreateCommand();
        check.CommandText = "PRAGMA foreign_key_check";
        await using var reader = await check.ExecuteReaderAsync();
        Assert.False(await reader.ReadAsync());
        await reader.DisposeAsync();
        SaveMigrationEvidence(connection, "after.db");
    }

    /// <summary>Ghi số đo theo cách của phiên bản trước DEV-FIX-027A (luôn đặt AnalysisOutdated = true).</summary>
    private static async Task SaveAsPreviousVersionAsync(AnalyzerDbContext db, Guid id, IReadOnlyList<GrrWorksheetRow> rows)
    {
        var study = await db.AnalysisStudies.SingleAsync(x => x.Id == id);
        var existing = await db.GrrObservations.Where(x => x.StudyId == id).ToListAsync();
        db.GrrObservations.RemoveRange(existing);
        await db.SaveChangesAsync();
        var now = DateTime.UtcNow;
        db.GrrObservations.AddRange(rows.Where(x => x.Measurement.HasValue).Select(x => new GrrObservation
        {
            Id = Guid.NewGuid(), StudyId = id, PartId = x.PartId, OperatorId = x.OperatorId, Trial = x.Trial,
            Measurement = x.Measurement!.Value, CreatedAtUtc = now, UpdatedAtUtc = now
        }));
        study.DatasetVersion++;
        study.AnalysisOutdated = true;
        study.UpdatedAtUtc = now;
        study.ConcurrencyToken = Guid.NewGuid();
        await db.SaveChangesAsync();
    }

    private static void SaveMigrationEvidence(SqliteConnection source, string filename)
    {
        var directory = Environment.GetEnvironmentVariable("MSA_CLOSEOUT_MIGRATION_EVIDENCE");
        if (string.IsNullOrWhiteSpace(directory)) return;
        Directory.CreateDirectory(directory);
        using var destination = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(directory, filename),
            Pooling = false
        }.ToString());
        destination.Open();
        source.BackupDatabase(destination);
    }

    private static StudySaveRequest Request(string code) => new()
    {
        Code = code, Name = code, ModelCode = "MODEL-A01", ProcessCode = "OP-010", ProcessName = "Kiểm tra kích thước", Type = StudyType.Grr, NumberOfParts = 10,
        NumberOfAppraisers = 3, NumberOfTrials = 3, MeasurementUnit = "mm",
        AnalysisMethod = "Balanced Crossed ANOVA"
    };

    [Fact]
    public async Task DatabaseFailureDuringMixedBatch_RollsBackAllChanges()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AnalyzerDbContext>().UseSqlite(connection).Options;
        await using (var setup = new AnalyzerDbContext(options))
        {
            await setup.Database.EnsureCreatedAsync();
            var id = await new StudyService(setup).CreateAsync(Request("GRR-ROLLBACK"));
            var service = new GrrWorksheetService(setup);
            var (study, rows) = await service.LoadAsync(id);
            rows[0] = rows[0] with { Measurement = 1m };
            rows[1] = rows[1] with { Measurement = 2m };
            await service.SaveAsync(id, study.ConcurrencyToken, rows);
            await setup.ExecuteSqlRawInWriteTransactionAsync("CREATE TRIGGER RejectMeasurement BEFORE INSERT ON GrrObservations WHEN NEW.PartId = 'P02' BEGIN SELECT RAISE(ABORT, 'controlled failure'); END;");
            rows[0] = rows[0] with { Measurement = 9m };
            rows[1] = rows[1] with { Measurement = null };
            rows[3] = rows[3] with { Measurement = 3m };
            rows[9] = rows[9] with { Measurement = 4m };
            var currentToken = (await service.LoadAsync(id)).Study.ConcurrencyToken;
            await Assert.ThrowsAsync<StudyOperationException>(() => service.SaveAsync(id, currentToken, rows));
            await using var verify = new AnalyzerDbContext(options);
            var observations = await verify.GrrObservations.Where(x => x.StudyId == id).OrderBy(x => x.Trial).ToListAsync();
            Assert.Equal(2, observations.Count);
            Assert.Equal(1m, observations[0].Measurement);
            Assert.Equal(2m, observations[1].Measurement);
        }
    }

    [Fact]
    public async Task InvalidPreview_PreservesSevenDisplayedAndStoredMeasurements()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AnalyzerDbContext>().UseSqlite(connection).Options;
        await using var db = new AnalyzerDbContext(options);
        await db.Database.EnsureCreatedAsync();
        var request = Request("GRR-PREVIEW");
        request.NumberOfParts = 2; request.NumberOfAppraisers = 2; request.NumberOfTrials = 2;
        var id = await new StudyService(db).CreateAsync(request);
        var service = new GrrWorksheetService(db);
        var (study, rows) = await service.LoadAsync(id);
        for (var i = 0; i < 7; i++) rows[i] = rows[i] with { Measurement = i + 1 };
        await service.SaveAsync(id, study.ConcurrencyToken, rows);
        var before = (await service.LoadAsync(id)).Study.DatasetVersion;
        var data = Encoding.UTF8.GetBytes("Part,Operator,Trial,Measurement\nP01,OP01,1,bad");
        var page = new WorksheetModel(service, new GrrFileService(), new GrrImportStore(TimeProvider.System), new MSA.Analyzer.Tests.Task034.TestCurrentUser("u-test"),
            MSA.Analyzer.Tests.Task035.TestAudit.UnusedLog(), NullLogger<WorksheetModel>.Instance)
        {
            PageContext = new PageContext { HttpContext = new DefaultHttpContext() },
            ImportFile = new FormFile(new MemoryStream(data), 0, data.Length, "ImportFile", "invalid.csv")
        };
        page.HttpContext.Request.Method = "POST";
        await page.OnPostPreviewAsync(id, default);
        Assert.Equal(7, page.Measurements.Count(x => !string.IsNullOrWhiteSpace(x)));
        Assert.Single(page.ImportPreview!.Errors);
        Assert.Equal(7, await db.GrrObservations.CountAsync(x => x.StudyId == id));
        Assert.Equal(before, (await service.LoadAsync(id)).Study.DatasetVersion);
    }

    [Theory]
    [InlineData("vi-VN")]
    [InlineData("en-US")]
    public async Task PreviewThenSave_RoundTripsDecimalValuesWithoutVersionChange(string culture)
    {
        var prior = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
        try
        {
            await using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var options = new DbContextOptionsBuilder<AnalyzerDbContext>().UseSqlite(connection).Options;
            await using var db = new AnalyzerDbContext(options);
            await db.Database.EnsureCreatedAsync();
            var request = Request("GRR-DECIMAL");
            request.NumberOfParts = 2; request.NumberOfAppraisers = 2; request.NumberOfTrials = 2;
            var id = await new StudyService(db).CreateAsync(request);
            var service = new GrrWorksheetService(db);
            var (study, rows) = await service.LoadAsync(id);
            decimal[] values = [-2.5m, 10.125m, 0.000000123456789m, 123456789.12345m,
                999.999999999m, 0m, 1.12345678901234m];
            for (var i = 0; i < values.Length; i++) rows[i] = rows[i] with { Measurement = values[i] };
            await service.SaveAsync(id, study.ConcurrencyToken, rows);
            var (saved, _) = await service.LoadAsync(id);
            var bytes = Encoding.UTF8.GetBytes("Part,Operator,Trial,Measurement\nP01,OP01,1,bad");
            var context = new DefaultHttpContext();
            context.Request.Method = "POST";
            var page = new WorksheetModel(service, new GrrFileService(), new GrrImportStore(TimeProvider.System), new MSA.Analyzer.Tests.Task034.TestCurrentUser("u-test"),
            MSA.Analyzer.Tests.Task035.TestAudit.UnusedLog(), NullLogger<WorksheetModel>.Instance)
            {
                PageContext = new PageContext { HttpContext = context }, Token = saved.ConcurrencyToken,
                TempData = new TempDataDictionary(context, new TestTempDataProvider()),
                ImportFile = new FormFile(new MemoryStream(bytes), 0, bytes.Length, "ImportFile", "invalid.csv")
            };
            await page.OnPostPreviewAsync(id, default);
            Assert.Equal(values.Select(x => x.ToString(CultureInfo.InvariantCulture)), page.Measurements.Take(7));
            Assert.Equal(saved.DatasetVersion, (await service.LoadAsync(id)).Study.DatasetVersion);

            page.WorksheetMarker = "complete";
            context.Request.Form = new FormCollection(new Dictionary<string, StringValues>(
                page.Measurements.Select((value, index) => new KeyValuePair<string, StringValues>($"Measurements[{index}]", value ?? ""))));
            await page.OnPostSaveAsync(id, default);
            Assert.True(page.ModelState.IsValid, string.Join("; ", page.ModelState.SelectMany(x => x.Value!.Errors.Select(e => $"{x.Key}: {e.ErrorMessage}"))));
            var (after, reloaded) = await service.LoadAsync(id);
            Assert.Equal(saved.DatasetVersion, after.DatasetVersion);
            Assert.Equal(values, reloaded.Take(7).Select(x => x.Measurement!.Value));
        }
        finally { CultureInfo.CurrentCulture = prior; }
    }

    private sealed class TestTempDataProvider : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
    }

    [Theory]
    [InlineData(2, 2, 2)]
    [InlineData(10, 3, 3)]
    public async Task Readiness_RequiresEverySavedCombination_AndDoesNotMutateData(int parts, int operators, int trials)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AnalyzerDbContext>().UseSqlite(connection).Options;
        await using var db = new AnalyzerDbContext(options);
        await db.Database.EnsureCreatedAsync();
        var request = Request($"READY-{parts}");
        request.NumberOfParts = parts; request.NumberOfAppraisers = operators; request.NumberOfTrials = trials;
        if (parts == 2) request.AnalysisMethod = AnalysisMethodCatalog.BalancedCrossedAnova;
        var id = await new StudyService(db).CreateAsync(request);
        var service = new GrrWorksheetService(db);
        var (study, rows) = await service.LoadAsync(id);
        var initial = await service.GetReadinessAsync(id);
        Assert.False(initial.IsReady);
        Assert.Equal(rows.Count, initial.RequiredCombinations);
        Assert.Equal(rows.Count, initial.MissingCombinations);
        Assert.Equal(study.DatasetVersion, initial.DatasetVersion);
        for (var i = 0; i < rows.Count; i++) rows[i] = rows[i] with { Measurement = i == 0 ? 0m : i == 1 ? -2.5m : 1.12345678901234m };
        await service.SaveAsync(id, study.ConcurrencyToken, rows);
        var ready = await service.GetReadinessAsync(id);
        Assert.True(ready.IsReady);
        Assert.Equal(rows.Count, ready.ValidCombinations);
        Assert.Equal(0, ready.MissingCombinations);
        Assert.Empty(ready.Issues);
        var again = await service.GetReadinessAsync(id);
        Assert.Equal(ready.DatasetVersion, again.DatasetVersion);
        Assert.Equal(ready.ConcurrencyToken, again.ConcurrencyToken);
        Assert.Equal(0m, (await service.LoadAsync(id)).Rows[0].Measurement);
        Assert.Equal(-2.5m, (await service.LoadAsync(id)).Rows[1].Measurement);
    }

    [Fact]
    public async Task Readiness_DetectsMissingAndOutOfConfiguration_WithoutUsingOtherStudy()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AnalyzerDbContext>().UseSqlite(connection).Options;
        await using var db = new AnalyzerDbContext(options);
        await db.Database.EnsureCreatedAsync();
        var request = Request("READY-MISSING");
        request.NumberOfParts = 2; request.NumberOfAppraisers = 2; request.NumberOfTrials = 2;
        var studies = new StudyService(db);
        var a = await studies.CreateAsync(request);
        request.Code = "READY-OTHER";
        var b = await studies.CreateAsync(request);
        var service = new GrrWorksheetService(db);
        var (studyA, rowsA) = await service.LoadAsync(a);
        var (studyB, rowsB) = await service.LoadAsync(b);
        for (var i = 0; i < rowsA.Count - 1; i++) rowsA[i] = rowsA[i] with { Measurement = i };
        rowsB[7] = rowsB[7] with { Measurement = 99m };
        await service.SaveAsync(a, studyA.ConcurrencyToken, rowsA);
        await service.SaveAsync(b, studyB.ConcurrencyToken, rowsB);
        db.GrrObservations.Add(new MSA.Analyzer.Infrastructure.Entities.GrrObservation
        { Id = Guid.NewGuid(), StudyId = a, PartId = "P99", OperatorId = "OP01", Trial = 1, Measurement = 4m });
        await db.SaveChangesAsync();
        var result = await service.GetReadinessAsync(a);
        Assert.False(result.IsReady);
        Assert.Equal(1, result.MissingCombinations);
        Assert.Contains(result.Issues, x => x.Contains("P99"));
        Assert.Contains(result.Issues, x => x.Contains("P02/OP02/lần 2"));
        Assert.Equal(8, await db.GrrObservations.CountAsync(x => x.StudyId == a));
    }

    [Fact]
    public async Task Analyze_PersistsOnlyCurrentSavedSnapshot_AndRollsBackOnFailure()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AnalyzerDbContext>().UseSqlite(connection).Options;
        await using var db = new AnalyzerDbContext(options);
        await db.Database.EnsureCreatedAsync();
        var request = Request("READY-ANALYZE");
        request.NumberOfParts = 2; request.NumberOfAppraisers = 2; request.NumberOfTrials = 2;
        var id = await new StudyService(db).CreateAsync(request);
        var service = new GrrWorksheetService(db);
        var (study, rows) = await service.LoadAsync(id);
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        var page = new WorksheetModel(service, new GrrFileService(), new GrrImportStore(TimeProvider.System), new MSA.Analyzer.Tests.Task034.TestCurrentUser("u-test"),
            MSA.Analyzer.Tests.Task035.TestAudit.UnusedLog(), NullLogger<WorksheetModel>.Instance)
        { PageContext = new PageContext { HttpContext = context }, Token = study.ConcurrencyToken,
          DatasetVersion = study.DatasetVersion, Measurements = ["999"] };
        await page.OnPostAnalyzeAsync(id, default);
        Assert.Contains(page.ModelState.Values.SelectMany(x => x.Errors), x => x.ErrorMessage.Contains("chưa sẵn sàng"));
        Assert.Empty(await db.GrrObservations.ToListAsync());
        Assert.Equal(study.DatasetVersion, (await service.GetReadinessAsync(id)).DatasetVersion);

        decimal[] benchmark = [6.25m, 8.25m, 7.75m, 9.75m, 9.75m, 11.75m, 12.25m, 14.25m];
        rows = rows.Select((x, index) => x with { Measurement = benchmark[index] }).ToList();
        await service.SaveAsync(id, study.ConcurrencyToken, rows);
        page.ModelState.Clear();
        await page.OnPostAnalyzeAsync(id, default);
        Assert.Contains(page.ModelState.Values.SelectMany(x => x.Errors), x => x.ErrorMessage.Contains("đã thay đổi"));
        var current = await service.GetReadinessAsync(id);
        page.Token = current.ConcurrencyToken;
        page.DatasetVersion = current.DatasetVersion;
        page.ModelState.Clear();
        await db.ExecuteSqlRawInWriteTransactionAsync("""
            CREATE TRIGGER RejectAnalysis BEFORE INSERT ON GrrAnalysisRuns
            BEGIN SELECT RAISE(ABORT, 'test failure'); END;
            """);
        await Assert.ThrowsAsync<DbUpdateException>(() => service.AnalyzeAsync(id, current.ConcurrencyToken, current.DatasetVersion, default));
        Assert.Empty(await db.GrrAnalysisRuns.AsNoTracking().ToListAsync());
        Assert.Equal(benchmark, (await service.LoadAsync(id)).Rows.Select(x => x.Measurement!.Value));
        Assert.Equal(current.DatasetVersion, (await service.GetReadinessAsync(id)).DatasetVersion);
        db.ChangeTracker.Clear();
        await db.ExecuteSqlRawInWriteTransactionAsync("DROP TRIGGER RejectAnalysis");
        await page.OnPostAnalyzeAsync(id, default);
        Assert.True(page.CanAnalyze);
        var run = Assert.Single(await db.GrrAnalysisRuns.ToListAsync());
        var result = await service.GetAnalysisAsync(id, run.Id, default);
        Assert.Equal(GrrClassificationStatus.Failed, result!.Snapshot.Classification.Status);
        Assert.Equal("WITHOUT_INTERACTION", result.Snapshot.Statistics.SelectedModel);
        Assert.False(result.IsHistorical);
        Assert.Equal(run.Id, await service.AnalyzeAsync(id, current.ConcurrencyToken, current.DatasetVersion, default));
        Assert.Null(await service.GetAnalysisAsync(Guid.NewGuid(), run.Id, default));
        Assert.Equal(current.DatasetVersion, (await service.GetReadinessAsync(id)).DatasetVersion);
        Assert.Equal(8, await db.GrrObservations.CountAsync(x => x.StudyId == id));
        Assert.Equal(benchmark, (await service.LoadAsync(id)).Rows.Select(x => x.Measurement!.Value));
        Assert.Equal(id, run.StudyId);
        // TASK-039 (D1): SnapshotToken = token dữ liệu phân tích hiệu lực (khác ConcurrencyToken từ khi tạo Study).
        var tokens = await db.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == id);
        Assert.Equal(tokens.AnalysisDataToken, run.SnapshotToken);
        Assert.Equal(tokens.ConcurrencyToken, tokens.AnalysisDataTokenBase);
        Assert.NotEqual(current.ConcurrencyToken, run.SnapshotToken);
        Assert.Equal(current.DatasetVersion, run.DatasetVersion);
        Assert.Equal(GrrResult.AlgorithmVersion, result.AlgorithmVersion);
        Assert.Equal(GrrResult.SpecificationVersion, result.Snapshot.SpecificationVersion);
        Assert.Equal(0.05, result.Snapshot.Statistics.Alpha);
        Assert.NotNull(result.Snapshot.Statistics.SelectionReason);
        Assert.Equal(5, result.Snapshot.Statistics.Full.Count);
        Assert.Equal(4, result.Snapshot.Statistics.Final.Count);
        Assert.Equal("CLS-NDC-LT5", result.Snapshot.Classification.RuleId);
        Assert.DoesNotContain("NaN", run.Payload);
        Assert.DoesNotContain("Infinity", run.Payload);
        rows[0] = rows[0] with { Measurement = 0m };
        await service.SaveAsync(id, current.ConcurrencyToken, rows);
        Assert.True((await service.GetAnalysisAsync(id, run.Id, default))!.IsHistorical);
        var afterMeasurement = await service.GetReadinessAsync(id);
        request.LowerSpecificationLimit = -1;
        request.UpperSpecificationLimit = 20;
        await new StudyService(db).UpdateAsync(id, request, afterMeasurement.ConcurrencyToken);
        Assert.Equal(afterMeasurement.DatasetVersion, (await service.GetReadinessAsync(id)).DatasetVersion);
        await Assert.ThrowsAsync<StudyOperationException>(() =>
            service.AnalyzeAsync(id, afterMeasurement.ConcurrencyToken, afterMeasurement.DatasetVersion, default));
        Assert.Single(await db.GrrAnalysisRuns.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task Readiness_DetectsDuplicateCombination_InLegacyDatabase()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AnalyzerDbContext>().UseSqlite(connection).Options;
        await using var db = new AnalyzerDbContext(options);
        await db.Database.EnsureCreatedAsync();
        var request = Request("READY-DUPLICATE");
        request.NumberOfParts = 2; request.NumberOfAppraisers = 2; request.NumberOfTrials = 2;
        var id = await new StudyService(db).CreateAsync(request);
        var service = new GrrWorksheetService(db);
        var (study, rows) = await service.LoadAsync(id);
        await service.SaveAsync(id, study.ConcurrencyToken, rows.Select(x => x with { Measurement = 1m }).ToList());
        await db.ExecuteSqlRawInWriteTransactionAsync("DROP INDEX IX_GrrObservations_StudyId_PartId_OperatorId_Trial");
        db.GrrObservations.Add(new MSA.Analyzer.Infrastructure.Entities.GrrObservation
        { Id = Guid.NewGuid(), StudyId = id, PartId = "P01", OperatorId = "OP01", Trial = 1, Measurement = 2m });
        await db.SaveChangesAsync();
        var result = await service.GetReadinessAsync(id);
        Assert.False(result.IsReady);
        Assert.Contains(result.Issues, x => x.Contains("bị trùng") && x.Contains("P01/OP01/lần 1"));
    }

    [Fact]
    public async Task UnsupportedLegacyMethod_NeverBecomesReady_AndDirectAnalyzeIsRejected()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AnalyzerDbContext>().UseSqlite(connection).Options;
        await using var db = new AnalyzerDbContext(options);
        await db.Database.EnsureCreatedAsync();
        var request = Request("UNSUPPORTED-LEGACY");
        request.NumberOfParts = 2; request.NumberOfAppraisers = 2; request.NumberOfTrials = 2;
        var id = await new StudyService(db).CreateAsync(request);
        var service = new GrrWorksheetService(db);
        var (study, rows) = await service.LoadAsync(id);
        await service.SaveAsync(id, study.ConcurrencyToken, rows.Select(x => x with { Measurement = 10.125m }).ToList());
        await db.ExecuteSqlInterpolatedInWriteTransactionAsync($"UPDATE StudyConfigurations SET AnalysisMethod = {"UNSUPPORTED METHOD"} WHERE StudyId = {id}");
        db.ChangeTracker.Clear();
        var before = await service.GetReadinessAsync(id);
        Assert.Equal(8, before.ValidCombinations);
        Assert.False(before.IsReady);
        Assert.Contains("UNSUPPORTED_ANALYSIS_METHOD", before.IssueCodes);
        Assert.Contains(before.Issues, x => x.Contains("không được hỗ trợ"));
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        var page = new WorksheetModel(service, new GrrFileService(), new GrrImportStore(TimeProvider.System), new MSA.Analyzer.Tests.Task034.TestCurrentUser("u-test"),
            MSA.Analyzer.Tests.Task035.TestAudit.UnusedLog(), NullLogger<WorksheetModel>.Instance)
        { PageContext = new PageContext { HttpContext = context }, Token = before.ConcurrencyToken, DatasetVersion = before.DatasetVersion };
        await page.OnPostAnalyzeAsync(id, default);
        Assert.False(page.CanAnalyze);
        Assert.Contains(page.ModelState.Values.SelectMany(x => x.Errors), x => x.ErrorMessage.Contains("chưa sẵn sàng"));
        var after = await service.GetReadinessAsync(id);
        Assert.Equal(before.DatasetVersion, after.DatasetVersion);
        Assert.Equal(before.ConcurrencyToken, after.ConcurrencyToken);
        Assert.Equal(8, await db.GrrObservations.CountAsync(x => x.StudyId == id));
        Assert.Equal("UNSUPPORTED METHOD", (await new StudyService(db).GetAsync(id))!.AnalysisMethod);
    }
}
