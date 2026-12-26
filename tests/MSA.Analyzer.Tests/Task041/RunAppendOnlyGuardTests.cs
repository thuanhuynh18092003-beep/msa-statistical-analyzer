using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MSA.Analyzer.Core.ARR;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.DependencyInjection;
using MSA.Analyzer.Infrastructure.Entities;
using MSA.Analyzer.Infrastructure.Migrations;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Tests.DevFix053;
using MSA.Analyzer.Tests.Task026;
using MSA.Analyzer.Tests.Task031;
using MSA.Analyzer.Tests.Task032;
using MSA.Analyzer.Tests.Task035;
using MSA.Analyzer.Web.Hosting;
using MSA.Backup;

namespace MSA.Analyzer.Tests.Task041;

/// <summary>
/// TASK-041 (QS-1, QS-2 của QC-DEV-FIX-053): <c>GrrAnalysisRuns</c>, <c>ArrAnalysisRuns</c> chỉ thêm và <c>AnalysisStudies</c> không bị chèn đè
/// với mọi dạng DML trên SQLite thật, với <c>recursive_triggers</c>/<c>foreign_keys</c> bật/tắt; <c>REPLACE INTO AnalysisStudies</c> cùng Id
/// không còn xóa run/dữ liệu đo. Đường ghi của ứng dụng giữ nguyên (tạo, nhân bản, sửa, lưu trữ, phân tích, dùng lại run, vi phạm chỉ mục
/// duy nhất khi hai phân tích cùng snapshot, mã Study trùng). Nâng cấp CSDL cũ giữ nguyên dữ liệu; đủ tên trigger sau migrate; MSA.Backup giữ
/// trigger; <c>recompute-study-status --apply</c> vẫn chạy. QS-2: <c>TR_AuditEvents_NoReplace</c> dùng điều kiện rowid <c>&lt;&gt; -1</c>.
/// </summary>
public sealed class RunAppendOnlyGuardTests
{
    private const string Previous = "20261225170000_AddAnalysisDataToken"; // migration cuối của baseline 87501fe (accept/DEV-FIX-057)

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AllTamperingDml_OnRunsAndStudies_IsRejected_AndNoTableChanges(bool recursiveTriggers, bool foreignKeys)
    {
        await using var database = await Task026Database.CreateAsync();
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        var targets = await RunGuard.SeedAsync(database.Context, connection, "T41M");
        await ReportGuard.SetPragmasAsync(connection, recursiveTriggers, foreignKeys);
        Assert.Equal(RunGuard.ExpectedTriggerNames(), await RunGuard.TriggerNamesAsync(connection));

        // 2 bảng run × 34 lệnh + 2 Study × 25 lệnh.
        Assert.Equal(118, await RunGuard.AssertAllTamperingRejectedAsync(connection, targets));

        // Trong giao dịch tường minh: lệnh lỗi không để lại thay đổi khi commit.
        var before = await RunGuard.SnapshotAsync(connection);
        await using (var transaction = connection.BeginTransaction())
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = ReportGuard.Copy("REPLACE", "AnalysisStudies", await ReportGuard.ColumnsAsync(connection, "AnalysisStudies"),
                $"\"Id\" = {ReportGuard.Lit(targets.Study.Id)}");
            await Assert.ThrowsAsync<SqliteException>(() => command.ExecuteNonQueryAsync());
            await transaction.CommitAsync();
        }
        RunGuard.AssertSame(before, await RunGuard.SnapshotAsync(connection), "giao dịch tường minh");
        Assert.Equal("ok", await ReportGuard.TextAsync(connection, "PRAGMA integrity_check"));
        Assert.Equal(0, await Task026Data.ScalarAsync(connection, "SELECT COUNT(*) FROM pragma_foreign_key_check"));
    }

    /// <summary>Ca QS-1: Study có hai run và dữ liệu đo, chưa có báo cáo; foreign_keys bật (như ứng dụng). REPLACE cùng Id bị chặn, không mất gì.</summary>
    [Fact]
    public async Task ReplaceStudySameId_WithForeignKeysOn_NoLongerDeletesRunsOrMeasurements()
    {
        await using var database = await Task026Database.CreateAsync();
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        var targets = await RunGuard.SeedAsync(database.Context, connection, "T41Q");
        await ReportGuard.SetPragmasAsync(connection, recursiveTriggers: false, foreignKeys: true);
        var study = $"StudyId = {ReportGuard.Lit(targets.Study.Id)}";
        async Task<(long Runs, long Observations, long Configurations)> Counts() =>
            (await Task026Data.ScalarAsync(connection, $"SELECT COUNT(*) FROM GrrAnalysisRuns WHERE {study}"),
             await Task026Data.ScalarAsync(connection, $"SELECT COUNT(*) FROM GrrObservations WHERE {study}"),
             await Task026Data.ScalarAsync(connection, $"SELECT COUNT(*) FROM StudyConfigurations WHERE {study}"));
        Assert.Equal((2L, 8L, 1L), await Counts());
        var columns = await ReportGuard.ColumnsAsync(connection, "AnalysisStudies");
        foreach (var verb in new[] { "REPLACE", "INSERT OR REPLACE" })
        {
            var error = await Assert.ThrowsAsync<SqliteException>(() => Task026Data.ExecuteAsync(connection,
                ReportGuard.Copy(verb, "AnalysisStudies", columns, $"\"Id\" = {ReportGuard.Lit(targets.Study.Id)}")));
            Assert.Contains(AnalysisRunTriggers.StudyMessage, error.Message);
        }
        Assert.Equal((2L, 8L, 1L), await Counts());
        // AR&R: đánh giá và chuẩn cũng còn.
        var arr = $"StudyId = {ReportGuard.Lit(targets.ArrStudy.Id)}";
        await Assert.ThrowsAsync<SqliteException>(() => Task026Data.ExecuteAsync(connection,
            ReportGuard.Copy("REPLACE", "AnalysisStudies", columns, $"\"Id\" = {ReportGuard.Lit(targets.ArrStudy.Id)}")));
        Assert.Equal(1, await Task026Data.ScalarAsync(connection, $"SELECT COUNT(*) FROM ArrAnalysisRuns WHERE {arr}"));
        Assert.Equal(4, await Task026Data.ScalarAsync(connection, $"SELECT COUNT(*) FROM ArrAssessments WHERE {arr}"));
        Assert.Equal(2, await Task026Data.ScalarAsync(connection, $"SELECT COUNT(*) FROM ArrReferences WHERE {arr}"));
    }

    /// <summary>
    /// Không chặn DELETE Study (ngoài phạm vi): Study chưa có run vẫn xóa được (dây chuyền cấu hình). Study có run với foreign_keys bật: xóa
    /// dây chuyền run chạy trigger DELETE của run nên bị chặn. foreign_keys tắt: SQLite không xóa dây chuyền — Study xóa được, run còn lại
    /// (giới hạn đã biết, ghi trong báo cáo).
    /// </summary>
    [Fact]
    public async Task DeleteStudy_NotGuarded_ButCascadeToRunsIsBlocked_WhenForeignKeysOn()
    {
        await using var database = await Task026Database.CreateAsync();
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        Guid empty, withRun;
        await using (var db = database.Context())
        {
            empty = await new StudyService(db).CreateAsync(Task026Data.GrrRequest("T41D-RONG"));
            (withRun, _) = await Task026Data.GrrWithRunAsync(db, "T41D-RUN");
        }
        await ReportGuard.SetPragmasAsync(connection, recursiveTriggers: false, foreignKeys: true);
        Assert.Equal(1, await Task026Data.ExecuteAsync(connection, $"DELETE FROM AnalysisStudies WHERE Id = {RunGuard.Key(empty)}"));
        Assert.Equal(0, await Task026Data.ScalarAsync(connection, $"SELECT COUNT(*) FROM StudyConfigurations WHERE StudyId = {RunGuard.Key(empty)}"));

        var before = await RunGuard.SnapshotAsync(connection);
        var error = await Assert.ThrowsAsync<SqliteException>(() =>
            Task026Data.ExecuteAsync(connection, $"DELETE FROM AnalysisStudies WHERE Id = {RunGuard.Key(withRun)}"));
        Assert.Contains(AnalysisRunTriggers.RunMessage, error.Message);
        RunGuard.AssertSame(before, await RunGuard.SnapshotAsync(connection), "DELETE Study có run");

        await ReportGuard.SetPragmasAsync(connection, recursiveTriggers: false, foreignKeys: false);
        Assert.Equal(1, await Task026Data.ExecuteAsync(connection, $"DELETE FROM AnalysisStudies WHERE Id = {RunGuard.Key(withRun)}"));
        Assert.Equal(1, await Task026Data.ScalarAsync(connection, $"SELECT COUNT(*) FROM GrrAnalysisRuns WHERE StudyId = {RunGuard.Key(withRun)}"));
    }

    [Fact]
    public async Task NonConflictingRawInserts_AndStudyUpdates_StillWork()
    {
        await using var database = await Task026Database.CreateAsync();
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        var targets = await RunGuard.SeedAsync(database.Context, connection, "T41N");
        var before = await RunGuard.SnapshotAsync(connection);
        var inserted = 0;
        foreach (var run in new[] { targets.Grr, targets.Arr })
        {
            var columns = await ReportGuard.ColumnsAsync(connection, run.Table);
            var self = $"\"Id\" = {ReportGuard.Lit(run.Id)}";
            var maxRowid = await Task026Data.ScalarAsync(connection, $"SELECT MAX(rowid) FROM \"{run.Table}\"");
            Dictionary<string, string> Fresh() => new() { ["Id"] = ReportGuard.Lit(ReportGuard.NewId()), ["SnapshotToken"] = ReportGuard.Lit(ReportGuard.NewId()) };
            foreach (var sql in new[]
                     {
                         ReportGuard.Copy("INSERT", run.Table, columns, self, Fresh()),
                         ReportGuard.Copy("INSERT", run.Table, columns, self, Fresh(), "NULL"),
                         ReportGuard.Copy("INSERT", run.Table, columns, self, Fresh(), (maxRowid + 100).ToString(System.Globalization.CultureInfo.InvariantCulture)),
                         ReportGuard.Copy("REPLACE", run.Table, columns, self, Fresh()),
                         ReportGuard.Copy("INSERT OR REPLACE", run.Table, columns, self, Fresh()),
                         ReportGuard.Copy("INSERT", run.Table, columns, self, Fresh(), tail: " ON CONFLICT DO NOTHING"),
                         // Cùng Study và snapshot nhưng phiên bản thuật toán khác: không trùng khóa duy nhất.
                         ReportGuard.Copy("INSERT", run.Table, columns, self, new Dictionary<string, string> { ["Id"] = ReportGuard.Lit(ReportGuard.NewId()), ["AlgorithmVersion"] = "'khac-1'" }),
                     })
            {
                Assert.Equal(1, await Task026Data.ExecuteAsync(connection, sql));
                inserted++;
            }
        }
        var studyColumns = await ReportGuard.ColumnsAsync(connection, "AnalysisStudies");
        var selfStudy = $"\"Id\" = {ReportGuard.Lit(targets.Study.Id)}";
        Dictionary<string, string> FreshStudy() => new()
        {
            ["Id"] = ReportGuard.Lit(ReportGuard.NewId()), ["Code"] = ReportGuard.Lit("T41N-RAW-" + Guid.NewGuid().ToString("N")[..8])
        };
        foreach (var sql in new[]
                 {
                     ReportGuard.Copy("INSERT", "AnalysisStudies", studyColumns, selfStudy, FreshStudy()),
                     ReportGuard.Copy("INSERT", "AnalysisStudies", studyColumns, selfStudy, FreshStudy(), "NULL"),
                     ReportGuard.Copy("REPLACE", "AnalysisStudies", studyColumns, selfStudy, FreshStudy()),
                     ReportGuard.Copy("INSERT", "AnalysisStudies", studyColumns, selfStudy, FreshStudy(), tail: " ON CONFLICT DO NOTHING"),
                 })
            Assert.Equal(1, await Task026Data.ExecuteAsync(connection, sql));
        // UPDATE Study (đường sửa của ứng dụng) không bị chặn, kể cả đổi Code sang mã chưa dùng.
        Assert.Equal(1, await Task026Data.ExecuteAsync(connection, $"UPDATE AnalysisStudies SET Description = 'sua', Code = 'T41N-DOI' WHERE {selfStudy}"));

        var after = await RunGuard.SnapshotAsync(connection);
        Assert.Equal(before["GrrAnalysisRuns"].Count + before["ArrAnalysisRuns"].Count + inserted, after["GrrAnalysisRuns"].Count + after["ArrAnalysisRuns"].Count);
        foreach (var table in new[] { "GrrAnalysisRuns", "ArrAnalysisRuns" })
            Assert.Equal(before[table], after[table].Take(before[table].Count)); // run cũ giữ nguyên, đúng thứ tự rowid
        Assert.Equal(before["AnalysisStudies"].Count + 4, after["AnalysisStudies"].Count);
    }

    /// <summary>Đường ghi của ứng dụng trên CSDL có trigger: tạo, nhân bản, sửa, lưu trữ, phân tích GR&amp;R/AR&amp;R, dùng lại run, run mới khi dữ liệu đổi.</summary>
    [Fact]
    public async Task ApplicationWritePaths_StillWork_WithGuards()
    {
        await using var database = await Task031Db.CreateAsync();
        await using (var check = new SqliteConnection(database.ConnectionString))
        {
            await check.OpenAsync();
            Assert.Equal(RunGuard.ExpectedTriggerNames(), await RunGuard.TriggerNamesAsync(check));
        }
        var (grr, token, version) = await database.SeedGrrAsync("T41A-GRR");
        Guid first, reused, copy;
        await using (var db = database.Context())
        {
            first = await new GrrWorksheetService(db).AnalyzeAsync(grr, token, version, default);
            db.ChangeTracker.Clear();
            var current = await database.StudyAsync(grr);
            reused = await new GrrWorksheetService(db).AnalyzeAsync(grr, current.Token, current.Version, default);
        }
        Assert.Equal(first, reused); // cùng snapshot: dùng lại run, không thêm run
        Assert.Equal((1, 0), await database.RunCountsAsync(grr));

        // Dữ liệu đổi → run mới; run cũ giữ nguyên.
        await using (var db = database.Context()) await Task026Data.AnalyzeGrrAsync(db, grr, 6.5m);
        Assert.Equal((2, 0), await database.RunCountsAsync(grr));

        var (arr, arrToken, arrVersion) = await database.SeedArrAsync("T41A-ARR");
        await using (var db = database.Context())
        {
            var arrService = new ArrAnalysisService(db, new ArrWorksheetService(db), new AttributeAgreementCalculator());
            var arrRun = await arrService.AnalyzeAsync(arr, arrToken, arrVersion, default);
            db.ChangeTracker.Clear();
            var current = await database.StudyAsync(arr);
            Assert.Equal(arrRun, await arrService.AnalyzeAsync(arr, current.Token, current.Version, default));
        }
        Assert.Equal((0, 1), await database.RunCountsAsync(arr));

        await using (var db = database.Context())
        {
            var studies = new StudyService(db);
            copy = await studies.DuplicateAsync(grr);
            db.ChangeTracker.Clear();
            var request = Task031Db.GrrRequest("T41A-GRR-SUA");
            await studies.UpdateAsync(copy, request, (await database.StudyAsync(copy)).Token);
            db.ChangeTracker.Clear();
            await studies.ArchiveAsync(arr, (await database.StudyAsync(arr)).Token);
        }
        Assert.True((await database.StudyAsync(arr)).Archived);
        Assert.Equal((0, 1), await database.RunCountsAsync(arr)); // lưu trữ mềm không đụng run
        await using (var db = database.Context())
            Assert.Equal("T41A-GRR-SUA", await db.AnalysisStudies.Where(x => x.Id == copy).Select(x => x.Code).SingleAsync());
    }

    /// <summary>
    /// Hai phân tích cùng snapshot: run thứ hai vấp trigger chèn trùng khóa duy nhất (mã 19, như chỉ mục UNIQUE trước đây) và
    /// <c>WriteRunAsync</c> vẫn trả run đã có (mô phỏng như Task031 <c>UniqueIndexViolationInWritePhase_ReturnsExistingRun</c>).
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TwoAnalysesOfSameSnapshot_TriggerViolation_ReturnsExistingRun(bool grr)
    {
        await using var database = await Task031Db.CreateAsync();
        var (id, token, version) = grr ? await database.SeedGrrAsync("T41U-GRR") : await database.SeedArrAsync("T41U-ARR");
        var inserter = new ConflictingRun(grr);
        await using var db = database.Context(inserter);
        var runId = grr
            ? await new GrrWorksheetService(db).AnalyzeAsync(id, token, version, default)
            : await new ArrAnalysisService(db, new ArrWorksheetService(db), new AttributeAgreementCalculator()).AnalyzeAsync(id, token, version, default);
        Assert.NotNull(inserter.InsertedId);
        Assert.Equal(inserter.InsertedId, runId);
        Assert.Equal(grr ? (1, 0) : (0, 1), await database.RunCountsAsync(id));
        Assert.NotNull(inserter.Violation);
        Assert.Equal(19, inserter.Violation!.SqliteErrorCode);
        Assert.Contains(AnalysisRunTriggers.RunMessage, inserter.Violation.Message); // trigger bắt trước chỉ mục
        Assert.Equal(StudyStatus.Analyzed, (await database.StudyAsync(id)).Status);
    }

    /// <summary>Chèn run cùng snapshot trong cùng giao dịch ngay trước khi EF ghi run mới; ghi lại lỗi SQLite của lần ghi run thua.</summary>
    private sealed class ConflictingRun(bool grr) : SaveChangesInterceptor
    {
        public Guid? InsertedId { get; private set; }
        public SqliteException? Violation { get; private set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var context = (AnalyzerDbContext)eventData.Context!;
            var added = grr
                ? context.ChangeTracker.Entries<GrrAnalysisRun>().Where(x => x.State == EntityState.Added)
                    .Select(x => (x.Entity.StudyId, x.Entity.SnapshotToken, x.Entity.AlgorithmVersion, x.Entity.DatasetVersion)).ToList()
                : context.ChangeTracker.Entries<ArrAnalysisRun>().Where(x => x.State == EntityState.Added)
                    .Select(x => (x.Entity.StudyId, x.Entity.SnapshotToken, x.Entity.AlgorithmVersion, x.Entity.DatasetVersion)).ToList();
            if (InsertedId is null && added.Count == 1)
            {
                var run = added[0];
                InsertedId = Guid.NewGuid();
                var table = grr ? "GrrAnalysisRuns" : "ArrAnalysisRuns";
                // Tên bảng là hằng của test; giá trị truyền bằng tham số.
                var sql = "INSERT INTO " + table +
                          " (Id, StudyId, DatasetVersion, SnapshotToken, AlgorithmVersion, ExecutedAtUtc, Payload) VALUES ({0}, {1}, {2}, {3}, {4}, {5}, {6})";
                await context.Database.ExecuteSqlRawAsync(sql,
                    [InsertedId.Value.ToString().ToUpperInvariant(), run.StudyId.ToString().ToUpperInvariant(), run.DatasetVersion,
                     run.SnapshotToken.ToString().ToUpperInvariant(), run.AlgorithmVersion, "2026-12-26 00:00:00", "{}"], cancellationToken);
            }
            return result;
        }

        public override Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
        {
            if (eventData.Exception is DbUpdateException { InnerException: SqliteException e }) Violation ??= e;
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Mã Study trùng: kiểm trước của <c>StudyService</c> như cũ; khi người khác chèn cùng mã ngay trước lúc ghi (đua), trigger chống chèn đè
    /// theo Code bắt trước chỉ mục với đúng chữ của chỉ mục UNIQUE, nên thông điệp người dùng vẫn là "Mã nghiên cứu này đang được sử dụng.".
    /// Sửa Code sang mã đã dùng (UPDATE, không có trigger) vẫn do chỉ mục bắt như cũ.
    /// </summary>
    [Fact]
    public async Task DuplicateStudyCode_Messages_Unchanged_IncludingRaceAndUpdate()
    {
        await using var database = await Task031Db.CreateAsync();
        Guid seed;
        await using (var db = database.Context()) seed = await new StudyService(db).CreateAsync(Task031Db.GrrRequest("T41C-GOC"));
        await using (var db = database.Context())
        {
            var duplicate = await Assert.ThrowsAsync<StudyOperationException>(() => new StudyService(db).CreateAsync(Task031Db.GrrRequest("t41c-goc")));
            Assert.Equal("Mã nghiên cứu 'T41C-GOC' đã tồn tại.", duplicate.Message);
        }

        string columns;
        await using (var connection = new SqliteConnection(database.ConnectionString))
        {
            await connection.OpenAsync();
            columns = string.Join(", ", (await ReportGuard.ColumnsAsync(connection, "AnalysisStudies")).Select(c => $"\"{c}\""));
        }
        var racer = new SameCodeRacer(seed, columns);
        await using (var db = database.Context(racer))
        {
            var error = await Assert.ThrowsAsync<StudyOperationException>(() => new StudyService(db).CreateAsync(Task031Db.GrrRequest("T41C-DUA")));
            Assert.Equal("Mã nghiên cứu này đang được sử dụng.", error.Message);
        }
        Assert.True(racer.Inserted);
        // Trigger TR_AnalysisStudies_NoReplaceCode bắt trước chỉ mục (SQLITE_CONSTRAINT_TRIGGER = 1811), cùng chữ với lỗi chỉ mục.
        Assert.Equal(AnalysisRunTriggers.StudiesCodeMessage, racer.Violation!.Message.Split('\'')[1]);
        Assert.Equal(19, racer.Violation.SqliteErrorCode);
        Assert.Equal(1811, racer.Violation.SqliteExtendedErrorCode);
        await using (var db = database.Context())
        {
            // Giao dịch tạo bị bỏ: không còn Study nào mã T41C-DUA (kể cả dòng của "người đua" trong cùng giao dịch).
            Assert.Equal(0, await db.AnalysisStudies.CountAsync(x => x.Code == "T41C-DUA"));
            var other = await new StudyService(db).CreateAsync(Task031Db.GrrRequest("T41C-KHAC"));
            db.ChangeTracker.Clear();
            // Race của UPDATE: bỏ qua kiểm trước bằng cách ghi thẳng qua EF — chỉ mục UNIQUE bắt (không có trigger UPDATE), như cũ.
            var entity = await db.AnalysisStudies.AsTracking().SingleAsync(x => x.Id == other);
            entity.Code = "T41C-GOC";
            var update = await Assert.ThrowsAsync<DbUpdateException>(() => db.InWriteTransactionAsync(() => db.SaveChangesAsync()));
            Assert.Contains("UNIQUE constraint failed: AnalysisStudies.Code", update.InnerException!.Message);
            Assert.Equal(2067, ((SqliteException)update.InnerException).SqliteExtendedErrorCode); // SQLITE_CONSTRAINT_UNIQUE
        }
    }

    /// <summary>Ngay trước khi EF ghi Study mới, chèn (trong cùng giao dịch) một Study khác Id cùng Code, chép từ Study <paramref name="seed"/>.</summary>
    private sealed class SameCodeRacer(Guid seed, string columns) : SaveChangesInterceptor
    {
        public bool Inserted { get; private set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var context = (AnalyzerDbContext)eventData.Context!;
            var added = context.ChangeTracker.Entries<AnalysisStudy>().Where(x => x.State == EntityState.Added).Select(x => x.Entity.Code).ToList();
            if (!Inserted && added.Count == 1)
            {
                Inserted = true;
                var select = columns.Replace("\"Id\"", $"'{Guid.NewGuid().ToString().ToUpperInvariant()}'", StringComparison.Ordinal)
                    .Replace("\"Code\"", ReportGuard.Lit(added[0]), StringComparison.Ordinal);
                // Tên cột lấy từ pragma_table_info, giá trị là Guid/mã của test (đã thoát dấu nháy).
                var sql = "INSERT INTO AnalysisStudies (" + columns + ") SELECT " + select + " FROM AnalysisStudies WHERE Id = " + RunGuard.Key(seed);
                await context.Database.ExecuteSqlRawAsync(sql, cancellationToken);
            }
            return result;
        }

        public SqliteException? Violation { get; private set; }

        public override Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
        {
            if (eventData.Exception is DbUpdateException { InnerException: SqliteException e }) Violation ??= e;
            return Task.CompletedTask;
        }
    }

    /// <summary>QS-2 và cùng điều kiện ở bảng mới: dòng do công cụ ngoài chèn với rowid 0 hoặc âm cũng không bị REPLACE theo rowid đó.</summary>
    [Fact]
    public async Task ExplicitZeroOrNegativeRowid_IsRejected_OnRunsStudiesAndAuditEvents()
    {
        await using var database = await Task026Database.CreateAsync();
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        var targets = await RunGuard.SeedAsync(database.Context, connection, "T41Z");
        var cases = new List<(string Table, string Self, Func<Dictionary<string, string>> Fresh, string Message)>
        {
            ("GrrAnalysisRuns", $"\"Id\" = {ReportGuard.Lit(targets.Grr.Id)}",
                () => new() { ["Id"] = ReportGuard.Lit(ReportGuard.NewId()), ["SnapshotToken"] = ReportGuard.Lit(ReportGuard.NewId()) }, AnalysisRunTriggers.RunMessage),
            ("ArrAnalysisRuns", $"\"Id\" = {ReportGuard.Lit(targets.Arr.Id)}",
                () => new() { ["Id"] = ReportGuard.Lit(ReportGuard.NewId()), ["SnapshotToken"] = ReportGuard.Lit(ReportGuard.NewId()) }, AnalysisRunTriggers.RunMessage),
            ("AnalysisStudies", $"\"Id\" = {ReportGuard.Lit(targets.Study.Id)}",
                () => new() { ["Id"] = ReportGuard.Lit(ReportGuard.NewId()), ["Code"] = ReportGuard.Lit("T41Z-" + Guid.NewGuid().ToString("N")[..8]) }, AnalysisRunTriggers.StudyMessage),
            ("AuditEvents", "rowid = (SELECT MIN(rowid) FROM AuditEvents)",
                () => new() { ["Id"] = ReportGuard.Lit(ReportGuard.NewId()), ["UserName"] = "'gia-mao'" }, AuditTriggers.Message),
        };
        foreach (var (table, self, fresh, message) in cases)
        {
            var columns = await ReportGuard.ColumnsAsync(connection, table);
            foreach (var rowid in new[] { "0", "-5" })
            {
                // Chèn mới với rowid tường minh chưa dùng: được (công cụ ngoài).
                Assert.Equal(1, await Task026Data.ExecuteAsync(connection, ReportGuard.Copy("INSERT", table, columns, self, fresh(), rowid)));
                var before = await RunGuard.SnapshotAsync(connection);
                foreach (var verb in new[] { "REPLACE", "INSERT OR REPLACE" })
                {
                    var error = await Assert.ThrowsAsync<SqliteException>(() =>
                        Task026Data.ExecuteAsync(connection, ReportGuard.Copy(verb, table, columns, self, fresh(), rowid)));
                    Assert.True(error.Message.Contains(message, StringComparison.Ordinal), $"{table} {verb} rowid {rowid}: {error.Message}");
                }
                RunGuard.AssertSame(before, await RunGuard.SnapshotAsync(connection), $"{table} rowid {rowid}");
            }
        }
    }

    /// <summary>Sau migrate CSDL mới: đúng và đủ tên trigger (migration sau này dựng lại bảng làm mất trigger thì test này đỏ).</summary>
    [Fact]
    public async Task FreshMigrate_HasExactlyAllGuardTriggers_OnTheRightTables()
    {
        await using var database = await Task026Database.CreateAsync();
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        Assert.Equal(RunGuard.ExpectedTriggerNames(), await RunGuard.TriggerNamesAsync(connection));
        Assert.Equal(17, AnalysisRunTriggers.AllGuardNames.Length);
        foreach (var table in AnalysisRunTriggers.RunTables)
            Assert.Equal(3, await Task026Data.ScalarAsync(connection,
                $"SELECT COUNT(*) FROM sqlite_master WHERE type = 'trigger' AND tbl_name = '{table}' AND name LIKE 'TR_{table}_No%'"));
        Assert.Equal(2, await Task026Data.ScalarAsync(connection, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'trigger' AND tbl_name = 'AnalysisStudies'"));
        Assert.Equal(3, await Task026Data.ScalarAsync(connection, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'trigger' AND tbl_name = 'AuditEvents'"));
        var audit = await RunGuard.TriggerSqlAsync(connection, AuditTriggers.InsertGuardName);
        Assert.Contains("NEW.rowid <> -1", audit, StringComparison.Ordinal);
        Assert.DoesNotContain("NEW.rowid > 0", audit, StringComparison.Ordinal);
        await using var db = database.Context();
        Assert.Equal(AnalysisRunTriggers.MigrationId, (await db.Database.GetAppliedMigrationsAsync()).Last());
    }

    [Fact]
    public void TriggerSql_CoversEveryKey_AndDownOnlyRemovesOwnTriggers()
    {
        foreach (var table in AnalysisRunTriggers.RunTables)
        {
            Assert.Equal($"CREATE TRIGGER \"TR_{table}_NoUpdate\" BEFORE UPDATE ON \"{table}\" BEGIN SELECT RAISE(ABORT, '{AnalysisRunTriggers.RunMessage}'); END;",
                AnalysisRunTriggers.CreateRunNoUpdate(table));
            Assert.Equal($"CREATE TRIGGER \"TR_{table}_NoDelete\" BEFORE DELETE ON \"{table}\" BEGIN SELECT RAISE(ABORT, '{AnalysisRunTriggers.RunMessage}'); END;",
                AnalysisRunTriggers.CreateRunNoDelete(table));
            var insert = AnalysisRunTriggers.CreateRunNoReplace(table);
            Assert.StartsWith($"CREATE TRIGGER \"TR_{table}_NoReplace\" BEFORE INSERT ON \"{table}\" ", insert, StringComparison.Ordinal);
            foreach (var fragment in new[] { "\"Id\" = NEW.\"Id\"", "NEW.rowid <> -1", "rowid = NEW.rowid",
                         "\"StudyId\" = NEW.\"StudyId\" AND \"SnapshotToken\" = NEW.\"SnapshotToken\" AND \"AlgorithmVersion\" = NEW.\"AlgorithmVersion\"" })
                Assert.Contains(fragment, insert, StringComparison.Ordinal);
        }
        Assert.Contains("\"Code\" = NEW.\"Code\" COLLATE NOCASE AND \"Id\" IS NOT NEW.\"Id\"", AnalysisRunTriggers.CreateStudiesCodeGuard, StringComparison.Ordinal);
        Assert.Contains($"RAISE(ABORT, '{AnalysisRunTriggers.StudiesCodeMessage}')", AnalysisRunTriggers.CreateStudiesCodeGuard, StringComparison.Ordinal);
        Assert.Contains("NEW.rowid <> -1", AnalysisRunTriggers.CreateStudiesInsertGuard, StringComparison.Ordinal);
        // Down: tám trigger mới, rồi trả trigger AuditEvents về định nghĩa cũ (đúng chuỗi của AuditEventsInsertGuard).
        var down = AnalysisRunTriggers.Down.ToList();
        Assert.Equal(AnalysisRunTriggers.NewNames.Select(n => $"DROP TRIGGER IF EXISTS \"{n}\";").Append(AuditTriggers.DropInsertGuard).Append(AuditTriggers.CreateInsertGuard), down);
        Assert.Contains("NEW.rowid > 0", AuditTriggers.CreateInsertGuard, StringComparison.Ordinal); // migration cũ không đổi
        Assert.DoesNotContain(AnalysisRunTriggers.Up, sql => sql.Contains("DROP TABLE", StringComparison.OrdinalIgnoreCase) || sql.Contains("ALTER", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Nâng cấp từ CSDL ở baseline 87501fe (migration cuối <c>AddAnalysisDataToken</c>) có dữ liệu: chỉ thêm trigger, mọi bảng dữ liệu giữ nguyên
    /// (cả rowid và kiểu lưu). Down (bản sao) về baseline: chỉ gỡ trigger mới, <c>TR_AuditEvents_NoReplace</c> về định nghĩa cũ; ở trạng thái đó
    /// REPLACE Study cùng Id lại xóa dây chuyền run (đối chứng rằng trigger mới là thứ chặn).
    /// </summary>
    [Fact]
    public async Task Upgrade_FromBaselineDatabase_KeepsAllData_AddsTriggers_AndDownRestoresPreviousTriggers()
    {
        await using var database = new Task026Database();
        Directory.CreateDirectory(database.Directory);
        await using (var db = database.Context()) await db.GetService<IMigrator>().MigrateAsync(Previous);
        await using var seedDatabase = await Task026Database.CreateAsync();
        await using var seedConnection = new SqliteConnection(seedDatabase.ConnectionString);
        await seedConnection.OpenAsync();
        var seeded = await RunGuard.SeedAsync(seedDatabase.Context, seedConnection, "T41U");
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        await LegacySchema.CopyIntersectingAsync(seedDatabase.FilePath, connection);
        var previousTriggers = await RunGuard.TriggerNamesAsync(connection);
        Assert.Equal([.. AuditTriggers.AllNames.Concat(ReportVersionTriggers.AllNames).Order(StringComparer.Ordinal)], previousTriggers);
        var previousAuditSql = await RunGuard.TriggerSqlAsync(connection, AuditTriggers.InsertGuardName);
        Assert.Contains("NEW.rowid > 0", previousAuditSql, StringComparison.Ordinal);
        var before = await RunGuard.SnapshotAsync(connection);
        Assert.True(before["GrrAnalysisRuns"].Count == 3 && before["ArrAnalysisRuns"].Count == 2 && before["GrrObservations"].Count == 16, "dữ liệu cũ");

        await using (var db = database.Context())
        {
            Assert.Equal([AnalysisRunTriggers.MigrationId], await db.Database.GetPendingMigrationsAsync());
            await db.Database.MigrateAsync();
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        }
        Assert.Equal(RunGuard.ExpectedTriggerNames(), await RunGuard.TriggerNamesAsync(connection));
        RunGuard.AssertSame(before, await RunGuard.SnapshotAsync(connection), "nâng cấp");
        Assert.Equal("ok", await ReportGuard.TextAsync(connection, "PRAGMA integrity_check"));
        await ReportGuard.SetPragmasAsync(connection, recursiveTriggers: false, foreignKeys: true);
        var targets = new RunGuard.Targets(seeded.Grr, seeded.Arr, seeded.Study, seeded.ArrStudy);
        await RunGuard.AssertAllTamperingRejectedAsync(connection, targets);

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
            Assert.Equal(previousTriggers, await RunGuard.TriggerNamesAsync(down));
            Assert.Equal(previousAuditSql, await RunGuard.TriggerSqlAsync(down, AuditTriggers.InsertGuardName));
            RunGuard.AssertSame(before, await RunGuard.SnapshotAsync(down), "Down");
            await ReportGuard.SetPragmasAsync(down, recursiveTriggers: false, foreignKeys: true);
            Assert.Equal(1, await Task026Data.ExecuteAsync(down, ReportGuard.Copy("REPLACE", "AnalysisStudies",
                await ReportGuard.ColumnsAsync(down, "AnalysisStudies"), $"\"Id\" = {ReportGuard.Lit(seeded.Study.Id)}")));
            Assert.Equal(0, await Task026Data.ScalarAsync(down, $"SELECT COUNT(*) FROM GrrAnalysisRuns WHERE StudyId = {ReportGuard.Lit(seeded.Study.Id)}"));
        }
        SqliteConnection.ClearAllPools();
    }

    /// <summary>Nâng cấp từ CSDL trước TASK-035 (chưa có AuditEvents): đủ 17 trigger, số dòng các bảng giữ nguyên, chèn đè bị chặn.</summary>
    [Fact]
    public async Task Upgrade_FromPreTask035Database_HasAllTriggers_AndBlocksTampering()
    {
        await using var database = new Task026Database();
        Directory.CreateDirectory(database.Directory);
        await using (var db = database.Context()) await db.GetService<IMigrator>().MigrateAsync("20261221122641_AddIdentityAuthentication");
        await using var seedDatabase = await Task026Database.CreateAsync();
        await using var seedConnection = new SqliteConnection(seedDatabase.ConnectionString);
        await seedConnection.OpenAsync();
        var seeded = await RunGuard.SeedAsync(seedDatabase.Context, seedConnection, "T41P");
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        await LegacySchema.CopyIntersectingAsync(seedDatabase.FilePath, connection);
        var tables = RunGuard.DataTables.Where(t => t != "AuditEvents").ToArray();
        var counts = new List<long>();
        foreach (var table in tables) counts.Add(await Task026Data.ScalarAsync(connection, $"SELECT COUNT(*) FROM \"{table}\""));
        var runs = await ReportGuard.DumpWithRowidAsync(connection, "GrrAnalysisRuns");

        await using (var db = database.Context()) await db.Database.MigrateAsync();
        Assert.Equal(RunGuard.ExpectedTriggerNames(), await RunGuard.TriggerNamesAsync(connection));
        var after = new List<long>();
        foreach (var table in tables) after.Add(await Task026Data.ScalarAsync(connection, $"SELECT COUNT(*) FROM \"{table}\""));
        Assert.Equal(counts, after);
        // Run cũ: chỉ thêm cột ExecutedByUserId (null) ở cuối, các cột cũ và rowid giữ nguyên.
        Assert.Equal(runs.Select(r => r + "|NULL"), await ReportGuard.DumpWithRowidAsync(connection, "GrrAnalysisRuns"));
        await RunGuard.AssertAllTamperingRejectedAsync(connection, new RunGuard.Targets(seeded.Grr, seeded.Arr, seeded.Study, seeded.ArrStudy));
        SqliteConnection.ClearAllPools();
    }

    [Fact]
    public async Task MsaBackup_BackupAndRestore_KeepsAllTriggers_AndRestoredDatabaseBlocksTampering()
    {
        using var temp = new Task032Support.TempDir();
        var path = temp.Combine("data", "msa-analyzer.db");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var options = new DbContextOptionsBuilder<AnalyzerDbContext>().UseSqlite($"Data Source={path};Pooling=False").Options;
        await using (var db = new AnalyzerDbContext(options)) await db.Database.MigrateAsync();
        RunGuard.Targets targets;
        Dictionary<string, List<string>> atBackup;
        await using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            await connection.OpenAsync();
            targets = await RunGuard.SeedAsync(() => new AnalyzerDbContext(options), connection, "T41B");
            atBackup = await RunGuard.SnapshotAsync(connection);
        }
        var backup = SqliteBackupTool.Backup(path, temp.Combine("backup"), BackupKind.Daily);
        Assert.True(backup.Success, backup.Error);
        Assert.Equal(3, backup.Verification!.Counts["GrrAnalysisRuns"]);
        await using (var copy = new SqliteConnection($"Data Source={backup.FilePath};Mode=ReadOnly;Pooling=False"))
        {
            await copy.OpenAsync();
            Assert.Equal(RunGuard.ExpectedTriggerNames(), await RunGuard.TriggerNamesAsync(copy));
        }
        // Sau sao lưu có thêm Study và run; khôi phục đưa về đúng điểm sao lưu và vẫn có đủ trigger.
        await using (var db = new AnalyzerDbContext(options)) await Task026Data.GrrWithRunAsync(db, "T41B-SAU");
        SqliteConnection.ClearAllPools();
        var restore = SqliteBackupTool.Restore(backup.FilePath!, path);
        Assert.True(restore.Success, restore.Error);
        await using (var restored = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            await restored.OpenAsync();
            Assert.Equal(RunGuard.ExpectedTriggerNames(), await RunGuard.TriggerNamesAsync(restored));
            RunGuard.AssertSame(atBackup, await RunGuard.SnapshotAsync(restored), "khôi phục");
            await ReportGuard.SetPragmasAsync(restored, recursiveTriggers: false, foreignKeys: true);
            await RunGuard.AssertAllTamperingRejectedAsync(restored, targets);
        }
        SqliteConnection.ClearAllPools();
    }

    /// <summary><c>recompute-study-status --apply --yes</c> chạy trên CSDL có trigger: chỉ UPDATE Study, run không đổi, trigger còn đủ.</summary>
    [Fact]
    public async Task RecomputeStudyStatus_Apply_StillRuns_WithGuards_AndLeavesRunsUntouched()
    {
        await using var database = await Task031Db.CreateAsync();
        Guid legacy;
        await using (var db = database.Context()) legacy = await new StudyService(db).CreateAsync(Task031Db.GrrRequest("T41R-CU"));
        var (withRun, token, version) = await database.SeedGrrAsync("T41R-RUN");
        await using (var db = database.Context()) await new GrrWorksheetService(db).AnalyzeAsync(withRun, token, version, default);
        await using (var db = database.Context())
            await db.InWriteTransactionAsync(() => db.Database.ExecuteSqlAsync(
                $"UPDATE AnalysisStudies SET Status = 'Draft', AnalysisOutdated = 1 WHERE Id = {legacy.ToString().ToUpperInvariant()}"));
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        var runs = await ReportGuard.DumpWithRowidAsync(connection, "GrrAnalysisRuns");

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { [CommandLineArguments.DatabaseKey] = database.ConnectionString }).Build();
        await using var services = new ServiceCollection().AddLogging().AddAnalyzerInfrastructure(configuration, "Production").BuildServiceProvider();
        var output = new StringWriter();
        var error = new StringWriter();
        var exit = await RecomputeStatusCommand.RunAsync(services, database.ConnectionString, [RecomputeStatusCommand.Name, "--apply", "--yes"],
            new StringReader(""), output, error, _ => null);
        Assert.True(exit == 0, output + Environment.NewLine + error);
        Assert.Contains("Đã ghi vào CSDL", output.ToString());
        Assert.False((await database.StudyAsync(legacy)).Outdated);
        Assert.Equal(runs, await ReportGuard.DumpWithRowidAsync(connection, "GrrAnalysisRuns"));
        Assert.Equal(RunGuard.ExpectedTriggerNames(), await RunGuard.TriggerNamesAsync(connection));
    }
}
