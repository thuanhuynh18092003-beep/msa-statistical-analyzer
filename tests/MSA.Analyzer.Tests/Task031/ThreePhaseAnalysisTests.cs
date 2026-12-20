using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MSA.Analyzer.Core.ARR;
using MSA.Analyzer.Core.GRR;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Entities;
using MSA.Analyzer.Infrastructure.Services;

namespace MSA.Analyzer.Tests.Task031;

/// <summary>
/// TASK-031 (ADR-003 §4.1, §9 mục 1 và 3): phân tích ba pha. Pha đọc và pha tính không giữ khóa ghi;
/// thao tác ghi chen vào làm phân tích bị từ chối, không có run mới; hai phân tích cùng snapshot cho đúng một run.
/// </summary>
public sealed class ThreePhaseAnalysisTests
{
    private const string Changed = "Dữ liệu hoặc cấu hình đã thay đổi. Hãy tải lại bảng.";

    public enum Writer { GrrSave, ConfigurationUpdate, DescriptionUpdate, Archive }

    private static async Task WriteAsync(Task031Db database, Guid id, Guid token, Writer writer)
    {
        await using var other = database.Context();
        switch (writer)
        {
            case Writer.GrrSave:
                var service = new GrrWorksheetService(other);
                var rows = (await service.LoadAsync(id)).Rows;
                rows[0] = rows[0] with { Measurement = 100m };
                await service.SaveAsync(id, token, rows);
                break;
            case Writer.ConfigurationUpdate:
                var config = Task031Db.GrrRequest("T031-GRR", 0, 32);
                await new StudyService(other).UpdateAsync(id, config, token);
                break;
            case Writer.DescriptionUpdate:
                var description = Task031Db.GrrRequest("T031-GRR");
                description.Description = "Chỉ sửa mô tả";
                await new StudyService(other).UpdateAsync(id, description, token);
                break;
            case Writer.Archive:
                await new StudyService(other).ArchiveAsync(id, token);
                break;
        }
    }

    [Theory]
    [InlineData(Writer.GrrSave)]
    [InlineData(Writer.ConfigurationUpdate)]
    [InlineData(Writer.DescriptionUpdate)]
    [InlineData(Writer.Archive)]
    public async Task Grr_WriteBetweenComputeAndWritePhase_IsNotBlocked_AndAnalysisIsRejectedWithoutRun(Writer writer)
    {
        await using var database = await Task031Db.CreateAsync();
        var (id, token, version) = await database.SeedGrrAsync("T031-GRR");
        var before = await database.StudyAsync(id);
        var elapsed = TimeSpan.Zero;
        // Chạy ngay trước BEGIN IMMEDIATE của pha ghi: pha đọc đã đóng, phép tính đã xong.
        var hook = new BeforeWriteTransaction(async () =>
        {
            var watch = Stopwatch.StartNew();
            await WriteAsync(database, id, token, writer);
            elapsed = watch.Elapsed;
        });
        await using var a = database.Context(hook);
        var error = await Assert.ThrowsAsync<StudyOperationException>(() =>
            new GrrWorksheetService(a).AnalyzeAsync(id, token, version, default));

        Assert.Equal(Changed, error.Message);
        Assert.Equal(1, hook.Count);
        // Default Timeout=1: nếu còn giao dịch nào giữ khóa, thao tác ghi đã lỗi "database is locked" sau 1 s.
        Assert.True(elapsed < TimeSpan.FromMilliseconds(500), $"Ghi chen mất {elapsed.TotalMilliseconds:F0} ms");
        Assert.Equal((0, 0), await database.RunCountsAsync(id));
        var after = await database.StudyAsync(id);
        Assert.NotEqual(before.Token, after.Token);
        Assert.Equal(writer == Writer.Archive, after.Archived);
        Assert.NotEqual(StudyStatus.Analyzed, after.Status);
        if (writer == Writer.GrrSave)
        {
            await using var verify = database.Context();
            Assert.Equal(100m, (await new GrrWorksheetService(verify).LoadAsync(id)).Rows[0].Measurement);
        }
    }

    [Fact]
    public async Task Grr_WriteBetweenTwoReadsOfReadPhase_IsNotBlocked_AndAnalysisIsRejectedWithoutRun()
    {
        await using var database = await Task031Db.CreateAsync();
        var (id, token, version) = await database.SeedGrrAsync("T031-GRR");
        var elapsed = TimeSpan.Zero;
        // Sau lệnh đọc đầu tiên của pha đọc (Study + cấu hình), trước khi đọc số đo.
        var hook = new AfterReader(1, async () =>
        {
            var watch = Stopwatch.StartNew();
            await WriteAsync(database, id, token, Writer.GrrSave);
            elapsed = watch.Elapsed;
        });
        await using var a = database.Context(hook);
        var error = await Assert.ThrowsAsync<StudyOperationException>(() =>
            new GrrWorksheetService(a).AnalyzeAsync(id, token, version, default));
        Assert.True(hook.Fired);
        Assert.Equal(Changed, error.Message);
        Assert.True(elapsed < TimeSpan.FromMilliseconds(500), $"Ghi chen mất {elapsed.TotalMilliseconds:F0} ms");
        Assert.Equal((0, 0), await database.RunCountsAsync(id));
        await using var verify = database.Context();
        Assert.Equal(100m, (await new GrrWorksheetService(verify).LoadAsync(id)).Rows[0].Measurement);
    }

    [Fact]
    public async Task ReadPhase_SeesOneSnapshot_AndDoesNotBlockWriters()
    {
        await using var database = await Task031Db.CreateAsync();
        var (id, token, _) = await database.SeedGrrAsync("T031-GRR");
        await using var a = database.Context();
        var (first, second, writeMs) = await AnalysisTransactions.ReadSnapshotAsync(a, async () =>
        {
            // Đọc có theo dõi: pha đọc phải xóa bộ theo dõi khi đóng, để pha ghi không dùng giá trị cũ.
            Assert.Equal(token, (await a.AnalysisStudies.SingleAsync(s => s.Id == id)).ConcurrencyToken);
            Assert.Single(a.ChangeTracker.Entries());
            var x = await a.GrrObservations.AsNoTracking().Where(o => o.StudyId == id).OrderBy(o => o.PartId).ThenBy(o => o.OperatorId)
                .ThenBy(o => o.Trial).Select(o => o.Measurement).FirstAsync();
            var watch = Stopwatch.StartNew();
            await WriteAsync(database, id, token, Writer.GrrSave);
            var ms = watch.Elapsed.TotalMilliseconds;
            var y = await a.GrrObservations.AsNoTracking().Where(o => o.StudyId == id).OrderBy(o => o.PartId).ThenBy(o => o.OperatorId)
                .ThenBy(o => o.Trial).Select(o => o.Measurement).FirstAsync();
            return (x, y, ms);
        }, default);
        Assert.Equal(6.25m, first);
        Assert.Equal(first, second);
        Assert.True(writeMs < 500, $"Ghi trong lúc có giao dịch đọc mất {writeMs:F0} ms");
        Assert.Null(a.Database.CurrentTransaction);
        Assert.Empty(a.ChangeTracker.Entries());
        // Sau khi pha đọc đóng, context thấy dữ liệu mới.
        Assert.Equal(100m, await a.GrrObservations.AsNoTracking().Where(o => o.StudyId == id && o.PartId == "P01" &&
            o.OperatorId == "OP01" && o.Trial == 1).Select(o => o.Measurement).SingleAsync());
    }

    [Fact]
    public async Task ReadPhase_ClosesTransactionAndConnection_WhenReadThrows()
    {
        await using var database = await Task031Db.CreateAsync();
        await using var a = database.Context();
        await Assert.ThrowsAsync<StudyOperationException>(() => AnalysisTransactions.ReadSnapshotAsync<int>(a,
            () => throw new StudyOperationException("x"), default));
        Assert.Null(a.Database.CurrentTransaction);
        Assert.Equal(System.Data.ConnectionState.Closed, a.Database.GetDbConnection().State);
        // Không còn khóa: một giao dịch ghi khác vào được ngay.
        await using var b = database.Context();
        await new StudyService(b).CreateAsync(Task031Db.GrrRequest("T031-AFTER-THROW"));
    }

    [Fact]
    public async Task Arr_WriterIsNotBlockedDuringCompute_AndUnrelatedWriteKeepsResultCurrent()
    {
        await using var database = await Task031Db.CreateAsync();
        var (id, token, version) = await database.SeedArrAsync("T031-ARR");
        var elapsed = TimeSpan.Zero;
        var calculator = new HookedArrCalculator(() =>
        {
            // Mô phỏng bootstrap dài: người khác tạo Study trong lúc đang tính.
            var watch = Stopwatch.StartNew();
            using var other = database.Context();
            new StudyService(other).CreateAsync(Task031Db.GrrRequest("T031-DURING")).GetAwaiter().GetResult();
            elapsed = watch.Elapsed;
        });
        await using var a = database.Context();
        var runId = await new ArrAnalysisService(a, new ArrWorksheetService(a), calculator).AnalyzeAsync(id, token, version, default);

        Assert.Equal(1, calculator.Calls);
        Assert.True(elapsed < TimeSpan.FromMilliseconds(500), $"Ghi trong lúc tính mất {elapsed.TotalMilliseconds:F0} ms");
        Assert.Equal((0, 1), await database.RunCountsAsync(id));
        var study = await database.StudyAsync(id);
        Assert.Equal(token, study.Token);
        Assert.Equal(StudyStatus.Analyzed, study.Status);
        await using var verify = database.Context();
        var view = await new ArrAnalysisService(verify, new ArrWorksheetService(verify), new AttributeAgreementCalculator()).GetAsync(id, runId, default);
        Assert.False(view!.IsHistorical);
        Assert.Equal(token, view.Run.SnapshotToken);
        Assert.Equal(version, view.Run.DatasetVersion);
    }

    public enum ArrWriter { Save, Import, Archive }

    [Theory]
    [InlineData(ArrWriter.Save)]
    [InlineData(ArrWriter.Import)]
    [InlineData(ArrWriter.Archive)]
    public async Task Arr_InputChangedDuringCompute_IsRejectedWithoutRun_AndNewDataIsKept(ArrWriter writer)
    {
        await using var database = await Task031Db.CreateAsync();
        var (id, token, version) = await database.SeedArrAsync("T031-ARR");
        var elapsed = TimeSpan.Zero;
        var calculator = new HookedArrCalculator(() =>
        {
            var watch = Stopwatch.StartNew();
            using var other = database.Context();
            var worksheet = new ArrWorksheetService(other);
            switch (writer)
            {
                case ArrWriter.Save:
                    worksheet.SaveAsync(id, 1, token, Task031Db.ArrFields(4, (p, a, t) => !(p % 2 == 1)), default).GetAwaiter().GetResult();
                    break;
                case ArrWriter.Import:
                    var file = new ArrFileData([new ArrFileRow(2, new ArrFileKey(1, 1, 1), false)], []);
                    worksheet.ImportAsync(id, token, file, overwrite: true, default).GetAwaiter().GetResult();
                    break;
                case ArrWriter.Archive:
                    new StudyService(other).ArchiveAsync(id, token).GetAwaiter().GetResult();
                    break;
            }
            elapsed = watch.Elapsed;
        });
        await using var a = database.Context();
        var error = await Assert.ThrowsAsync<StudyOperationException>(() =>
            new ArrAnalysisService(a, new ArrWorksheetService(a), calculator).AnalyzeAsync(id, token, version, default));

        Assert.Equal(Changed, error.Message);
        Assert.True(elapsed < TimeSpan.FromMilliseconds(500), $"Ghi trong lúc tính mất {elapsed.TotalMilliseconds:F0} ms");
        Assert.Equal((0, 0), await database.RunCountsAsync(id));
        var study = await database.StudyAsync(id);
        Assert.NotEqual(token, study.Token);
        Assert.Equal(writer == ArrWriter.Archive, study.Archived);
        if (writer != ArrWriter.Archive)
        {
            await using var verify = database.Context();
            Assert.False(await verify.ArrAssessments.Where(x => x.StudyId == id && x.PartId == 1 && x.AppraiserId == 1 && x.Trial == 1)
                .Select(x => x.IsAccepted).SingleAsync());
        }
    }

    [Fact]
    public async Task Grr_TwoAnalysesOfSameSnapshot_ProduceExactlyOneRun_AndBothGetSameRunId()
    {
        await using var database = await Task031Db.CreateAsync(timeoutSeconds: 10);
        var (id, token, version) = await database.SeedGrrAsync("T031-GRR");
        // Cả hai đã đọc và tính xong (không thấy run nào) trước khi một bên vào pha ghi.
        var barrier = new Barrier(2);
        BeforeWriteTransaction Hook() => new(() => Task.Run(() => Assert.True(barrier.SignalAndWait(TimeSpan.FromSeconds(10)))));
        await using var a = database.Context(Hook());
        await using var b = database.Context(Hook());
        var results = await Task.WhenAll(
            Task.Run(() => new GrrWorksheetService(a).AnalyzeAsync(id, token, version, default)),
            Task.Run(() => new GrrWorksheetService(b).AnalyzeAsync(id, token, version, default)));
        Assert.Equal(results[0], results[1]);
        Assert.Equal((1, 0), await database.RunCountsAsync(id));
        Assert.Equal(StudyStatus.Analyzed, (await database.StudyAsync(id)).Status);
    }

    [Fact]
    public async Task Arr_TwoAnalysesOfSameSnapshot_ProduceExactlyOneRun_AndBothGetSameRunId()
    {
        await using var database = await Task031Db.CreateAsync(timeoutSeconds: 10);
        var (id, token, version) = await database.SeedArrAsync("T031-ARR");
        var barrier = new Barrier(2);
        var calculator = new HookedArrCalculator(() => Assert.True(barrier.SignalAndWait(TimeSpan.FromSeconds(10))));
        await using var a = database.Context();
        await using var b = database.Context();
        var results = await Task.WhenAll(
            Task.Run(() => new ArrAnalysisService(a, new ArrWorksheetService(a), calculator).AnalyzeAsync(id, token, version, default)),
            Task.Run(() => new ArrAnalysisService(b, new ArrWorksheetService(b), calculator).AnalyzeAsync(id, token, version, default)));
        Assert.Equal(2, calculator.Calls);
        Assert.Equal(results[0], results[1]);
        Assert.Equal((0, 1), await database.RunCountsAsync(id));
    }

    /// <summary>Chèn một run cùng snapshot trong cùng giao dịch ngay trước khi EF ghi run mới (mô phỏng vi phạm chỉ mục duy nhất).</summary>
    private sealed class ConflictingRunInserter(bool grr) : SaveChangesInterceptor
    {
        public Guid? InsertedId { get; private set; }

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
                var newId = InsertedId.Value.ToString().ToUpperInvariant();
                var studyId = run.StudyId.ToString().ToUpperInvariant();
                var snapshot = run.SnapshotToken.ToString().ToUpperInvariant();
                var algorithm = run.AlgorithmVersion;
                var version = run.DatasetVersion;
                await (grr
                    ? context.Database.ExecuteSqlAsync($"""
                        INSERT INTO GrrAnalysisRuns (Id, StudyId, DatasetVersion, SnapshotToken, AlgorithmVersion, ExecutedAtUtc, Payload)
                        VALUES ({newId}, {studyId}, {version}, {snapshot}, {algorithm}, {"2026-12-17 00:00:00"}, {"{}"})
                        """, cancellationToken)
                    : context.Database.ExecuteSqlAsync($"""
                        INSERT INTO ArrAnalysisRuns (Id, StudyId, DatasetVersion, SnapshotToken, AlgorithmVersion, ExecutedAtUtc, Payload)
                        VALUES ({newId}, {studyId}, {version}, {snapshot}, {algorithm}, {"2026-12-17 00:00:00"}, {"{}"})
                        """, cancellationToken));
            }
            return result;
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UniqueIndexViolationInWritePhase_ReturnsExistingRun(bool grr)
    {
        await using var database = await Task031Db.CreateAsync();
        var (id, token, version) = grr ? await database.SeedGrrAsync("T031-GRR") : await database.SeedArrAsync("T031-ARR");
        var inserter = new ConflictingRunInserter(grr);
        await using var a = database.Context(inserter);
        var runId = grr
            ? await new GrrWorksheetService(a).AnalyzeAsync(id, token, version, default)
            : await new ArrAnalysisService(a, new ArrWorksheetService(a), new AttributeAgreementCalculator()).AnalyzeAsync(id, token, version, default);
        Assert.NotNull(inserter.InsertedId);
        Assert.Equal(inserter.InsertedId, runId);
        Assert.Equal(grr ? (1, 0) : (0, 1), await database.RunCountsAsync(id));
        var study = await database.StudyAsync(id);
        Assert.Equal(StudyStatus.Analyzed, study.Status);
        Assert.False(study.Outdated);
        Assert.Equal(token, study.Token);
    }

    [Fact]
    public async Task Arr_CancelledDuringCompute_CreatesNoRun_LeavesStatus_AndReleasesNoLock()
    {
        await using var database = await Task031Db.CreateAsync();
        var (id, token, version) = await database.SeedArrAsync("T031-ARR");
        var before = await database.StudyAsync(id);
        using var cts = new CancellationTokenSource();
        var calculator = new HookedArrCalculator(cts.Cancel);
        var limiter = new AnalysisConcurrencyLimiter(1, TimeSpan.FromSeconds(5));
        await using var a = database.Context();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new ArrAnalysisService(a, new ArrWorksheetService(a), calculator, limiter).AnalyzeAsync(id, token, version, cts.Token));
        Assert.Equal(1, calculator.Calls);
        Assert.Equal(0, limiter.Running);
        Assert.Equal((0, 0), await database.RunCountsAsync(id));
        Assert.Equal(before, await database.StudyAsync(id));
        Assert.Null(a.Database.CurrentTransaction);
        var watch = Stopwatch.StartNew();
        await using var b = database.Context();
        await new StudyService(b).CreateAsync(Task031Db.GrrRequest("T031-AFTER-CANCEL"));
        Assert.True(watch.Elapsed < TimeSpan.FromMilliseconds(500));
        // Phân tích lại sau khi hủy vẫn được (bộ giới hạn đã nhả chỗ).
        await using var c = database.Context();
        await new ArrAnalysisService(c, new ArrWorksheetService(c), new AttributeAgreementCalculator(), limiter).AnalyzeAsync(id, token, version, default);
        Assert.Equal((0, 1), await database.RunCountsAsync(id));
    }

    [Fact]
    public async Task Grr_CancelledBeforeWritePhase_CreatesNoRun()
    {
        await using var database = await Task031Db.CreateAsync();
        var (id, token, version) = await database.SeedGrrAsync("T031-GRR");
        using var cts = new CancellationTokenSource();
        // Hủy ngay sau lệnh đọc đầu tiên: pha đọc dừng ở lệnh kế tiếp, không vào pha ghi.
        var hook = new AfterReader(1, () => { cts.Cancel(); return Task.CompletedTask; });
        var write = new BeforeWriteTransaction(() => Task.CompletedTask);
        await using var a = database.Context(hook, write);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new GrrWorksheetService(a).AnalyzeAsync(id, token, version, cts.Token));
        Assert.Equal(0, write.Count);
        Assert.Equal((0, 0), await database.RunCountsAsync(id));
        Assert.Equal(System.Data.ConnectionState.Closed, a.Database.GetDbConnection().State);
    }

    [Fact]
    public async Task ExistingRunOfSameSnapshot_IsReturnedWithoutRecomputing_AndMarksAnalyzed()
    {
        await using var database = await Task031Db.CreateAsync();
        var (id, token, version) = await database.SeedArrAsync("T031-ARR");
        var calculator = new HookedArrCalculator(() => { });
        await using var a = database.Context();
        var service = new ArrAnalysisService(a, new ArrWorksheetService(a), calculator);
        var first = await service.AnalyzeAsync(id, token, version, default);
        // Trạng thái bị đổi ngoài luồng (giả lập dữ liệu cũ BUG-011): phân tích lại cùng snapshot trả run cũ và sửa trạng thái.
        await using (var other = database.Context())
            await other.InWriteTransactionAsync(() => other.AnalysisStudies.Where(x => x.Id == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, StudyStatus.DataReady)
                .SetProperty(x => x.AnalysisOutdated, true)));
        Assert.Equal(first, await service.AnalyzeAsync(id, token, version, default));
        Assert.Equal(1, calculator.Calls);
        var study = await database.StudyAsync(id);
        Assert.Equal(StudyStatus.Analyzed, study.Status);
        Assert.False(study.Outdated);
        Assert.Equal((0, 1), await database.RunCountsAsync(id));
    }

    [Fact]
    public async Task Grr_WriteLockHeldOnlyByShortWritePhase()
    {
        // Thao tác ghi chen vào trong lúc INSERT run (pha ghi) vẫn phải chờ: pha ghi là giao dịch IMMEDIATE thật.
        // DEV-FIX-031A: kết nối ngoài cổng nhận "database is locked"; thao tác ghi của người dùng khác trong ứng dụng bị chặn
        // (chờ cổng ghi, hoặc thử lại SQLite khi cổng tắt) và chỉ hoàn tất sau khi pha ghi commit.
        await using var database = await Task031Db.CreateAsync();
        var (id, token, version) = await database.SeedGrrAsync("T031-GRR");
        Exception? blocked = null;
        Task? otherWriter = null;
        var inside = new InsideWritePhase(async () =>
        {
            blocked = await Record.ExceptionAsync(() => TestSqlite.BeginImmediateAsync(database.ConnectionString));
            otherWriter = OtherUser.Start(async () =>
            {
                await using var other = database.Context();
                await new StudyService(other).CreateAsync(Task031Db.GrrRequest("T031-BLOCKED"));
            });
            await OtherUser.AssertBlockedAsync(otherWriter);
        });
        await using var a = database.Context(inside);
        await new GrrWorksheetService(a).AnalyzeAsync(id, token, version, default);
        var sqlite = blocked as SqliteException ?? blocked?.InnerException as SqliteException;
        Assert.NotNull(sqlite);
        Assert.Contains(sqlite.SqliteErrorCode, new[] { 5, 6 });
        await otherWriter!;
        await using var check = database.Context();
        Assert.True(await check.AnalysisStudies.AnyAsync(x => x.Code == "T031-BLOCKED"));
    }

    private sealed class InsideWritePhase(Func<Task> action) : SaveChangesInterceptor
    {
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<GrrAnalysisRun>().Any(x => x.State == EntityState.Added)) await action();
            return result;
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task StaleTokenOrVersion_IsRejectedInReadPhase_WithoutComputeOrWriteTransaction(bool grr, bool staleVersion)
    {
        await using var database = await Task031Db.CreateAsync();
        var (id, token, version) = grr ? await database.SeedGrrAsync("T031-STALE") : await database.SeedArrAsync("T031-STALE");
        var write = new BeforeWriteTransaction(() => Task.CompletedTask);
        var calculator = new HookedArrCalculator(() => { });
        var limiter = new AnalysisConcurrencyLimiter(1, TimeSpan.FromSeconds(5));
        await using var a = database.Context(write);
        var staleToken = staleVersion ? token : Guid.NewGuid();
        var staleVer = staleVersion ? version + 1 : version;
        var error = await Assert.ThrowsAsync<StudyOperationException>(() => grr
            ? new GrrWorksheetService(a, limiter).AnalyzeAsync(id, staleToken, staleVer, default)
            : new ArrAnalysisService(a, new ArrWorksheetService(a), calculator, limiter).AnalyzeAsync(id, staleToken, staleVer, default));
        Assert.Equal(Changed, error.Message);
        Assert.Equal(0, write.Count);
        Assert.Equal(0, calculator.Calls);
        Assert.Equal(0, limiter.Peak);
        Assert.Equal((0, 0), await database.RunCountsAsync(id));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ArchivedStudyWithCurrentToken_IsRejectedInReadPhase_WithArchivedMessage(bool grr)
    {
        await using var database = await Task031Db.CreateAsync();
        var (id, token, version) = grr ? await database.SeedGrrAsync("T031-ARCH") : await database.SeedArrAsync("T031-ARCH");
        await using (var archive = database.Context())
            await new StudyService(archive).ArchiveAsync(id, token);
        var current = await database.StudyAsync(id);
        var write = new BeforeWriteTransaction(() => Task.CompletedTask);
        var calculator = new HookedArrCalculator(() => { });
        await using var a = database.Context(write);
        var error = await Assert.ThrowsAsync<StudyOperationException>(() => grr
            ? new GrrWorksheetService(a).AnalyzeAsync(id, current.Token, current.Version, default)
            : new ArrAnalysisService(a, new ArrWorksheetService(a), calculator).AnalyzeAsync(id, current.Token, current.Version, default));
        Assert.Equal("Nghiên cứu đã lưu trữ.", error.Message);
        Assert.Equal(0, write.Count);
        Assert.Equal(0, calculator.Calls);
        Assert.Equal((0, 0), await database.RunCountsAsync(id));
    }

    [Theory]
    [InlineData("version")]
    [InlineData("archived")]
    public async Task WritePhase_AlsoRechecksVersionAndArchived_EvenIfTokenUnchanged(string change)
    {
        // Phòng thủ (ADR-003 §4.1 bước 3): pha ghi đọc lại cả DatasetVersion và IsArchived, không chỉ token.
        // Ghi ngoài luồng ứng dụng (SQL trực tiếp, không đổi token) trong lúc tính vẫn làm phân tích bị từ chối.
        await using var database = await Task031Db.CreateAsync();
        var (id, token, version) = await database.SeedArrAsync("T031-DEFENSE");
        var calculator = new HookedArrCalculator(() =>
        {
            using var other = database.Context();
            var query = other.AnalysisStudies.Where(x => x.Id == id);
            var rows = other.InWriteTransaction(() => change == "version"
                ? query.ExecuteUpdate(s => s.SetProperty(x => x.DatasetVersion, x => x.DatasetVersion + 1))
                : query.ExecuteUpdate(s => s.SetProperty(x => x.IsArchived, true)));
            Assert.Equal(1, rows);
        });
        await using var a = database.Context();
        var error = await Assert.ThrowsAsync<StudyOperationException>(() =>
            new ArrAnalysisService(a, new ArrWorksheetService(a), calculator).AnalyzeAsync(id, token, version, default));
        Assert.Equal(Changed, error.Message);
        Assert.Equal((0, 0), await database.RunCountsAsync(id));
        Assert.Equal(token, (await database.StudyAsync(id)).Token);
    }

    [Fact]
    public async Task MigratedDatabase_UsesWalJournal()
    {
        await using var database = await Task031Db.CreateAsync();
        await using var context = database.Context();
        await context.Database.OpenConnectionAsync();
        await using var command = context.Database.GetDbConnection().CreateCommand();
        command.CommandText = "PRAGMA journal_mode";
        Assert.Equal("wal", (string?)await command.ExecuteScalarAsync());
    }
}
