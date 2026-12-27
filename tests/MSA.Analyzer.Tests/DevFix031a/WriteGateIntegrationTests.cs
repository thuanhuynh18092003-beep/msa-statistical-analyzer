using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using MSA.Analyzer.Core.ARR;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Data.WriteGate;
using MSA.Analyzer.Infrastructure.Entities;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Tests.Task026;
using MSA.Analyzer.Tests.Task031;

namespace MSA.Analyzer.Tests.DevFix031a;

/// <summary>
/// DEV-FIX-031A, ADR-003 §9.10, §9.11, §9.13(1): cổng ghi gắn vào EF. Mọi đường thoát của giao dịch ghi nhả cổng đúng một lần;
/// ghi đồng thời qua mọi dịch vụ ghi đều thành công (không SQLITE_BUSY); hết thời gian chờ không ghi gì;
/// khóa ghi bị tác nhân ngoài cổng giữ → vẫn ghi được (thử lại dự phòng) và log Warning.
/// </summary>
public sealed class WriteGateIntegrationTests
{
    private static async Task<(Guid Id, Guid Token)> SeedGrrAsync(GateDb database, string code, bool withData = true)
    {
        await using var context = database.Context();
        var id = await new StudyService(context).CreateAsync(Task031Db.GrrRequest(code));
        var service = new GrrWorksheetService(context);
        var (study, rows) = await service.LoadAsync(id);
        if (!withData) return (id, study.ConcurrencyToken);
        await service.SaveAsync(id, study.ConcurrencyToken, rows.Select((r, i) => r with { Measurement = Task031Db.Benchmark[i] }).ToList());
        return (id, (await service.GetReadinessAsync(id)).ConcurrencyToken);
    }

    private static async Task<(Guid Id, Guid Token)> SeedArrAsync(GateDb database, string code)
    {
        await using var context = database.Context();
        var id = await new StudyService(context).CreateAsync(Task031Db.ArrRequest(code));
        var worksheet = new ArrWorksheetService(context);
        var study = (await worksheet.LoadAsync(id, 1, default)).Study;
        await worksheet.SaveAsync(id, 1, study.ConcurrencyToken, Task031Db.ArrFields(4), default);
        return (id, (await worksheet.LoadAsync(id, 1, default)).Study.ConcurrencyToken);
    }

    private static long Acquired(GateDb database) => database.Gate.Snapshot().Acquired;

    private static async Task<int> VersionAsync(GateDb database, Guid id)
    {
        await using var c = database.Context();
        return await c.AnalysisStudies.Where(x => x.Id == id).Select(x => x.DatasetVersion).SingleAsync();
    }

    // ---------- §9.10: mỗi đường thoát nhả cổng ----------

    [Fact]
    public async Task Commit_ReleasesGate()
    {
        await using var database = await GateDb.CreateAsync();
        var before = Acquired(database);
        await using (var context = database.Context())
            await new StudyService(context).CreateAsync(Task031Db.GrrRequest("WG-COMMIT"));
        Assert.Equal(before + 1, Acquired(database));
        database.AssertGateFree();
    }

    [Fact]
    public async Task ExplicitRollback_ReleasesGate_AndWritesNothing()
    {
        await using var database = await GateDb.CreateAsync();
        await using var context = database.Context();
        await using (var transaction = await context.BeginWriteTransactionAsync())
        {
            Assert.True(database.Gate.Snapshot().IsHeld);
            context.AnalysisStudies.Add(NewStudy("WG-ROLLBACK"));
            await context.SaveChangesAsync();
            await transaction.RollbackAsync();
            database.AssertGateFree();
        }
        database.AssertGateFree();
        Assert.False(await context.AnalysisStudies.AnyAsync(x => x.Code == "WG-ROLLBACK"));
    }

    // Khi EF tự mở kết nối cho giao dịch, Commit/Rollback còn đóng kết nối (ClearTransaction) nên ConnectionClosed cũng nhả cổng.
    // Khi kết nối đã được mở trước (như AnalysisTransactions, ArrWorksheetFiles), kết nối vẫn mở sau Commit/Rollback:
    // chỉ nhánh commit/rollback/failed nhả cổng ngay — nếu thiếu, cổng bị giữ tới khi giao dịch được dispose.
    public enum EndKind { Commit, Rollback, FailedCommit }

    [Theory]
    [InlineData(EndKind.Commit)]
    [InlineData(EndKind.Rollback)]
    [InlineData(EndKind.FailedCommit)]
    public async Task OpenConnection_TransactionEnd_ReleasesGateImmediately_NotAtDispose(EndKind kind)
    {
        await using var database = await GateDb.CreateAsync();
        await using var context = kind == EndKind.FailedCommit ? database.Context(new FailingCommit()) : database.Context();
        await context.Database.OpenConnectionAsync();
        try
        {
            await using var transaction = await context.BeginWriteTransactionAsync();
            Assert.True(database.Gate.Snapshot().IsHeld);
            context.AnalysisStudies.Add(NewStudy("WG-END-" + kind));
            await context.SaveChangesAsync();
            switch (kind)
            {
                case EndKind.Commit: await transaction.CommitAsync(); break;
                case EndKind.Rollback: await transaction.RollbackAsync(); break;
                default: await Assert.ThrowsAsync<InvalidOperationException>(() => transaction.CommitAsync()); break;
            }
            Assert.Equal(System.Data.ConnectionState.Open, context.Database.GetDbConnection().State);
            // Chưa dispose giao dịch: cổng phải đã trống ngay khi giao dịch kết thúc.
            database.AssertGateFree();
        }
        finally { await context.Database.CloseConnectionAsync(); }
        database.AssertGateFree();
        await using var check = database.Context();
        Assert.Equal(kind == EndKind.Commit, await check.AnalysisStudies.AnyAsync(x => x.Code == "WG-END-" + kind));
    }

    [Fact]
    public async Task OpenConnection_DisposeWithoutCommit_ReleasesGate_WhileConnectionStaysOpen()
    {
        await using var database = await GateDb.CreateAsync();
        await using var context = database.Context();
        await context.Database.OpenConnectionAsync();
        try
        {
            await using (await context.BeginWriteTransactionAsync())
            {
                context.AnalysisStudies.Add(NewStudy("WG-OPEN-DISPOSE"));
                await context.SaveChangesAsync();
            }
            Assert.Equal(System.Data.ConnectionState.Open, context.Database.GetDbConnection().State);
            database.AssertGateFree();
            // Dispose đồng bộ (không await): nhánh Dispose() của giao dịch.
            var transaction = await context.BeginWriteTransactionAsync();
            Assert.True(database.Gate.Snapshot().IsHeld);
            transaction.Dispose();
            Assert.Equal(System.Data.ConnectionState.Open, context.Database.GetDbConnection().State);
            database.AssertGateFree();
        }
        finally { await context.Database.CloseConnectionAsync(); }
        await using var check = database.Context();
        Assert.False(await check.AnalysisStudies.AnyAsync(x => x.Code == "WG-OPEN-DISPOSE"));
    }

    // Lớp chặn cuối (ADR-003 §4.5.3): EF 10 luôn dispose giao dịch trước khi đóng/hủy kết nối nên qua API công khai nhánh
    // GatedRelationalTransaction nhả trước. Test gọi thẳng móc đóng/hủy kết nối của interceptor khi giao dịch còn mở (thứ tự
    // EF/provider khác) để giữ hợp đồng: kết nối đóng/hủy → cổng nhả ngay; dispose giao dịch sau đó không nhả lần hai.
    [Theory]
    [InlineData("closed", false)]
    [InlineData("closed", true)]
    [InlineData("disposed", false)]
    [InlineData("disposed", true)]
    public async Task ConnectionEndHook_WhileTransactionOpen_ReleasesGate_OnlyOnce(string hook, bool async)
    {
        // DEV-FIX-035A (BUG-052): BEGIN IMMEDIATE của người kế tiếp chờ khóa SQLite tới khi giao dịch cũ được dispose; Default Timeout 30 s
        // (thay 1 s) để dưới tải máy, khoảng giữa lúc họ lấy cổng và lúc dispose không làm BEGIN của họ lỗi SQLITE_BUSY. Điều được kiểm (cổng
        // nhả đúng một lần) không phụ thuộc giá trị này.
        await using var database = await GateDb.CreateAsync(defaultTimeoutSeconds: 30);
        await using var context = database.Context();
        var transaction = await context.BeginWriteTransactionAsync();
        Assert.True(database.Gate.Snapshot().IsHeld);
        var connection = context.Database.GetDbConnection();
        var data = new ConnectionEndEventData(null!, null!, connection, context, Guid.NewGuid(), async, DateTimeOffset.UtcNow, TimeSpan.Zero);
        IDbConnectionInterceptor interceptor = database.Setup.Gate;
        switch (hook, async)
        {
            case ("closed", false): interceptor.ConnectionClosed(connection, data); break;
            case ("closed", true): await interceptor.ConnectionClosedAsync(connection, data); break;
            case ("disposed", false): interceptor.ConnectionDisposed(connection, data); break;
            default: await interceptor.ConnectionDisposedAsync(connection, data); break;
        }
        database.AssertGateFree();
        // Người kế tiếp lấy cổng (BEGIN của họ chờ khóa SQLite mà giao dịch cũ còn giữ); dispose giao dịch cũ không được nhả cổng của họ.
        var acquired = database.Gate.Snapshot().Acquired;
        var began = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var other = OtherUser.Start(async () =>
        {
            await using var next = database.Context();
            await using var nextTx = await next.BeginWriteTransactionAsync();
            began.SetResult();
            await finish.Task;
            await nextTx.CommitAsync();
        });
        for (var i = 0; i < 6000 && database.Gate.Snapshot().Acquired == acquired; i++) await Task.Delay(10); // chờ có hạn mức 60 s
        Assert.Equal(acquired + 1, database.Gate.Snapshot().Acquired);
        await transaction.DisposeAsync();
        // Chờ tín hiệu "đã BEGIN" có hạn mức; nếu thao tác của người kế tiếp lỗi thì báo đúng lỗi đó (không chỉ TimeoutException).
        if (await Task.WhenAny(began.Task, other).WaitAsync(TimeSpan.FromSeconds(60)) == other) await other;
        await began.Task;
        Assert.True(database.Gate.Snapshot().IsHeld);
        finish.SetResult();
        await other;
        database.AssertGateFree();
    }

    [Fact]
    public async Task BeginImmediateFails_ReleasesGate_WhileConnectionStaysOpen()
    {
        // Default Timeout=1 s; một kết nối ngoài cổng giữ BEGIN IMMEDIATE lâu hơn → BEGIN của ứng dụng lỗi SQLITE_BUSY sau khi đã lấy cổng.
        await using var database = await GateDb.CreateAsync(defaultTimeoutSeconds: 1);
        await using var outsider = new SqliteConnection(database.ConnectionString);
        await outsider.OpenAsync();
        await using (var hold = outsider.CreateCommand()) { hold.CommandText = "BEGIN IMMEDIATE"; await hold.ExecuteNonQueryAsync(); }
        await using var context = database.Context();
        await context.Database.OpenConnectionAsync();
        try
        {
            var error = await Assert.ThrowsAsync<SqliteException>(() => context.BeginWriteTransactionAsync());
            Assert.Equal(5, error.SqliteErrorCode);
            Assert.Equal(System.Data.ConnectionState.Open, context.Database.GetDbConnection().State);
            Assert.Null(context.Database.CurrentTransaction);
            database.AssertGateFree();
        }
        finally { await context.Database.CloseConnectionAsync(); }
        await using (var release = outsider.CreateCommand()) { release.CommandText = "ROLLBACK"; await release.ExecuteNonQueryAsync(); }
        await using (var after = database.Context())
            await new StudyService(after).CreateAsync(Task031Db.GrrRequest("WG-AFTER-BEGIN-FAIL"));
        database.AssertGateFree();
    }

    [Fact]
    public async Task ExceptionInsideTransaction_ReleasesGate()
    {
        await using var database = await GateDb.CreateAsync();
        var (id, token) = await SeedGrrAsync(database, "WG-EXCEPTION", withData: false);
        await using (var setup = database.Context())
            await setup.ExecuteSqlRawInWriteTransactionAsync(
                "CREATE TRIGGER WgReject BEFORE INSERT ON GrrObservations BEGIN SELECT RAISE(ABORT, 'wg failure'); END;");
        await using var context = database.Context();
        var service = new GrrWorksheetService(context);
        var (_, rows) = await service.LoadAsync(id);
        await Assert.ThrowsAnyAsync<Exception>(() => service.SaveAsync(id, token, rows.Select(r => r with { Measurement = 1m }).ToList()));
        database.AssertGateFree();
        await using var check = database.Context();
        Assert.Equal(0, await check.GrrObservations.CountAsync(x => x.StudyId == id));
    }

    [Fact]
    public async Task DisposeWithoutCommit_ReleasesGate()
    {
        await using var database = await GateDb.CreateAsync();
        await using var context = database.Context();
        await using (await context.BeginWriteTransactionAsync())
        {
            context.AnalysisStudies.Add(NewStudy("WG-DISPOSE"));
            await context.SaveChangesAsync();
            Assert.True(database.Gate.Snapshot().IsHeld);
        }
        database.AssertGateFree();
        Assert.False(await context.AnalysisStudies.AnyAsync(x => x.Code == "WG-DISPOSE"));
    }

    [Fact]
    public async Task ContextDisposedWithOpenTransaction_ReleasesGate()
    {
        await using var database = await GateDb.CreateAsync();
        var context = database.Context();
        var transaction = await context.BeginWriteTransactionAsync();
        Assert.True(database.Gate.Snapshot().IsHeld);
        await context.DisposeAsync();
        database.AssertGateFree();
        await transaction.DisposeAsync();
        database.AssertGateFree();
    }

    [Fact]
    public async Task ConnectionClosedWhileHolding_ReleasesGate()
    {
        await using var database = await GateDb.CreateAsync();
        await using var context = database.Context();
        var transaction = await context.BeginWriteTransactionAsync();
        Assert.True(database.Gate.Snapshot().IsHeld);
        // Lớp chặn cuối: đóng kết nối đang giữ cổng (ví dụ EF đóng kết nối khi giao dịch bị bỏ rơi).
        await context.Database.CloseConnectionAsync();
        database.AssertGateFree();
        await transaction.DisposeAsync();
        database.AssertGateFree();
    }

    [Fact]
    public async Task CancelWhileHolding_RollsBack_AndReleasesGate()
    {
        await using var database = await GateDb.CreateAsync();
        await using var context = database.Context();
        using var cts = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await using var transaction = await context.BeginWriteTransactionAsync(cts.Token);
            context.AnalysisStudies.Add(NewStudy("WG-CANCEL"));
            cts.Cancel();
            await context.SaveChangesAsync(cts.Token);
            await transaction.CommitAsync(cts.Token);
        });
        database.AssertGateFree();
        await using var check = database.Context();
        Assert.False(await check.AnalysisStudies.AnyAsync(x => x.Code == "WG-CANCEL"));
    }

    [Fact]
    public async Task CancelWhileWaitingForGate_LeavesQueue_AndWritesNothing()
    {
        await using var database = await GateDb.CreateAsync();
        using (var holder = await database.HoldGateAsync())
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
            await using var context = database.Context();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                new StudyService(context).CreateAsync(Task031Db.GrrRequest("WG-CANCEL-WAIT"), cts.Token));
            Assert.Equal(0, database.Gate.Snapshot().Waiting);
        }
        database.AssertGateFree();
        await using var check = database.Context();
        Assert.False(await check.AnalysisStudies.AnyAsync(x => x.Code == "WG-CANCEL-WAIT"));
    }

    [Fact]
    public async Task UniqueIndexViolation_ReleasesGate()
    {
        await using var database = await GateDb.CreateAsync();
        await using (var context = database.Context())
            await new StudyService(context).CreateAsync(Task031Db.GrrRequest("WG-UNIQUE"));
        await using (var context = database.Context())
        {
            context.AnalysisStudies.Add(NewStudy("WG-UNIQUE"));
            var error = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
            Assert.Equal(19, Assert.IsType<SqliteException>(error.InnerException).SqliteErrorCode);
        }
        database.AssertGateFree();
    }

    [Fact]
    public async Task AnalysisUniqueRunViolation_ReturnsExistingRun_AndReleasesGate()
    {
        await using var database = await GateDb.CreateAsync();
        var (id, token) = await SeedGrrAsync(database, "WG-RUN");
        var inserter = new ConflictingGrrRun();
        await using var context = database.Context(inserter);
        var runId = await new GrrWorksheetService(context).AnalyzeAsync(id, token, await VersionAsync(database, id), default);
        Assert.Equal(inserter.InsertedId, runId);
        database.AssertGateFree();
    }

    [Fact]
    public async Task ReportIssue_EarlyReturnNull_ThenRetry_ReleasesGateEachTime()
    {
        await using var database = await GateDb.CreateAsync();
        Guid study, run;
        await using (var seed = database.Context()) (study, run) = await Task026Data.GrrWithRunAsync(seed, "WG-REPORT");
        var injected = false;
        var renderer = new DelegateRenderer((source, stamp, format) =>
        {
            if (!injected)
            {
                injected = true;
                // Người dùng khác phát hành trước (số phiên bản đổi): TryCommitAsync trả null sớm trong giao dịch, rồi thử lại.
                OtherUser.Start(async () =>
                {
                    await using var other = database.Context();
                    await other.InWriteTransactionAsync(() => other.Database.ExecuteSqlRawAsync(
                        "INSERT INTO \"ReportRecords\" (\"Id\", \"StudyId\", \"AnalysisResultVersion\", \"ReportVersion\", \"GeneratedAtUtc\") VALUES ({0}, {1}, 1, 1, {2})",
                        Guid.NewGuid(), source.StudyId, DateTime.UtcNow));
                }).GetAwaiter().GetResult();
            }
            return System.Text.Encoding.UTF8.GetBytes($"{format}:{stamp.ReportCode}");
        });
        var before = Acquired(database);
        await using var context = database.Context();
        var issued = await Task026Data.Service(context, renderer).IssueAsync("grr", study, run, "pdf", default);
        Assert.NotNull(issued);
        Assert.Equal(2, issued.ReportVersion);
        Assert.Equal(2, renderer.Calls);
        // 1 lần của người dùng khác + 2 lần thử của lần phát hành.
        Assert.Equal(before + 3, Acquired(database));
        database.AssertGateFree();
    }

    [Fact]
    public async Task LateDisposeOfFinishedTransaction_DoesNotReleaseNextHolder()
    {
        await using var database = await GateDb.CreateAsync();
        await using var first = database.Context();
        var transaction = await first.BeginWriteTransactionAsync();
        first.AnalysisStudies.Add(NewStudy("WG-ONCE-1"));
        await first.SaveChangesAsync();
        await transaction.CommitAsync();
        database.AssertGateFree();

        await using var second = database.Context();
        var secondTx = await OtherUserBegin(second);
        Assert.True(database.Gate.Snapshot().IsHeld);
        await transaction.DisposeAsync(); // nhả lặp của giao dịch đã commit: không được nhả cổng của người giữ hiện tại
        Assert.True(database.Gate.Snapshot().IsHeld);
        var third = database.Gate.AcquireCoreAsync(null, null, TimeSpan.FromSeconds(5), default);
        await Task.Delay(100);
        Assert.False(third.IsCompleted);
        await secondTx.CommitAsync();
        (await third).Release();
        await secondTx.DisposeAsync();
        database.AssertGateFree();
    }

    private static async Task<Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction> OtherUserBegin(AnalyzerDbContext context)
    {
        Task<Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction> pending;
        using (ExecutionContext.SuppressFlow())
            pending = Task.Run(() => context.BeginWriteTransactionAsync());
        return await pending;
    }

    [Fact]
    public async Task NestedWriteTransactions_OnTwoContexts_FailImmediately()
    {
        await using var database = await GateDb.CreateAsync();
        await using var outer = database.Context();
        await using var inner = database.Context();
        await using (var transaction = await outer.BeginWriteTransactionAsync())
        {
            var started = System.Diagnostics.Stopwatch.StartNew();
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => inner.BeginWriteTransactionAsync());
            Assert.Equal(SqliteWriteGate.NestedMessage, error.Message);
            Assert.True(started.Elapsed < TimeSpan.FromSeconds(1));
            // SaveChanges trên DbContext thứ hai (giao dịch ngầm) cũng bị phát hiện.
            inner.AnalysisStudies.Add(NewStudy("WG-NESTED"));
            await Assert.ThrowsAsync<InvalidOperationException>(() => inner.SaveChangesAsync());
            await transaction.CommitAsync();
        }
        database.AssertGateFree();
    }

    // ---------- §9.11: ghi đồng thời qua cổng, hết thời gian chờ ----------

    [Fact]
    public async Task ConcurrentWriters_OnEveryWritePath_AllSucceed_WithoutBusy()
    {
        // Default Timeout=1: không có cổng, 30+ người ghi cùng lúc sẽ gặp "database is locked".
        // BUG-082: pooling như ứng dụng, và một kết nối giữ mở suốt ca (ClearAllPools của ca khác chạy song song có thể đóng kết nối trong pool), nên
        // không có lần "đóng kết nối cuối" nào kéo theo checkpoint WAL ngoài cổng. Ca này kiểm việc xếp hàng, không đo tốc độ đĩa. Hạn cổng 15 s giữ nguyên.
        await using var database = await GateDb.CreateAsync(pooling: true);
        await using var keeper = new SqliteConnection(database.ConnectionString);
        await keeper.OpenAsync();
        const int each = 4;
        var grr = new List<(Guid, Guid)>(); var arr = new List<(Guid, Guid)>(); var analysisGrr = new List<(Guid, Guid)>();
        var analysisArr = new List<(Guid, Guid)>(); var reports = new List<(Guid, Guid)>(); var edits = new List<(Guid, Guid)>();
        for (var i = 0; i < each; i++)
        {
            grr.Add(await SeedGrrAsync(database, $"WG-C-GRR{i}", withData: false));
            arr.Add(await SeedArrAsync(database, $"WG-C-ARR{i}"));
            analysisGrr.Add(await SeedGrrAsync(database, $"WG-C-AG{i}"));
            analysisArr.Add(await SeedArrAsync(database, $"WG-C-AA{i}"));
            edits.Add(await SeedGrrAsync(database, $"WG-C-ED{i}", withData: false));
            await using var seed = database.Context();
            reports.Add(await Task026Data.GrrWithRunAsync(seed, $"WG-C-RP{i}"));
        }
        var writers = new List<Func<Task>>();
        for (var i = 0; i < each; i++)
        {
            var n = i;
            writers.Add(async () =>
            {
                await using var c = database.Context();
                var s = new GrrWorksheetService(c);
                var (_, rows) = await s.LoadAsync(grr[n].Item1);
                await s.SaveAsync(grr[n].Item1, grr[n].Item2, rows.Select((r, k) => r with { Measurement = Task031Db.Benchmark[k] }).ToList());
            });
            writers.Add(async () =>
            {
                await using var c = database.Context();
                await new ArrWorksheetService(c).SaveAsync(arr[n].Item1, 1, arr[n].Item2, Task031Db.ArrFields(4, (p, a, t) => p % 2 == 0), default);
            });
            writers.Add(async () =>
            {
                await using var c = database.Context();
                await new GrrWorksheetService(c).AnalyzeAsync(analysisGrr[n].Item1, analysisGrr[n].Item2, await VersionAsync(database, analysisGrr[n].Item1), default);
            });
            writers.Add(async () =>
            {
                await using var c = database.Context();
                var a = await c.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == analysisArr[n].Item1);
                await new ArrAnalysisService(c, new ArrWorksheetService(c), new AttributeAgreementCalculator())
                    .AnalyzeAsync(a.Id, a.ConcurrencyToken, a.DatasetVersion, default);
            });
            writers.Add(async () =>
            {
                await using var c = database.Context();
                await new StudyService(c).CreateAsync(Task031Db.GrrRequest($"WG-C-NEW{n}"));
            });
            writers.Add(async () =>
            {
                await using var c = database.Context();
                var request = Task031Db.GrrRequest($"WG-C-ED{n}");
                request.Description = "Sửa đồng thời";
                await new StudyService(c).UpdateAsync(edits[n].Item1, request, edits[n].Item2);
            });
            writers.Add(async () =>
            {
                await using var c = database.Context();
                await new StudyService(c).DuplicateAsync(edits[n].Item1);
            });
            writers.Add(async () =>
            {
                await using var c = database.Context();
                await Task026Data.Service(c, new DelegateRenderer()).IssueAsync("grr", reports[n].Item1, reports[n].Item2, "pdf", default);
            });
        }
        // ARR import đi qua giao dịch tường minh của ArrWorksheetFiles.
        var import = await SeedArrAsync(database, "WG-C-IMPORT");
        writers.Add(async () =>
        {
            await using var c = database.Context();
            var file = new ArrFileData([new(2, new ArrFileKey(1), false)], []);
            await new ArrWorksheetService(c).ImportAsync(import.Item1, import.Item2, file, true, default);
        });
        var archive = await SeedGrrAsync(database, "WG-C-ARCHIVE", withData: false);
        writers.Add(async () =>
        {
            await using var c = database.Context();
            await new StudyService(c).ArchiveAsync(archive.Item1, archive.Item2);
        });

        // DEV-FIX-063 (BUG-064): bảo đảm có tranh chấp mà không dựa vào thread pool còn luồng rảnh. Giữ cổng trước, cho mọi người ghi
        // xuất phát, chờ (có hạn) tới khi ít nhất 2 người đang xếp hàng ở cổng rồi mới nhả. Nếu cổng hỏng (cho vào ngay khi đang bị giữ,
        // hoặc không xếp hàng) thì không bao giờ có 2 người chờ và ca đỏ.
        var tasks = new List<Task>();
        using (var holder = await database.HoldGateAsync())
        {
            tasks.AddRange(writers.Select(w => OtherUser.Start(w)));
            var deadline = Environment.TickCount64 + 60_000;
            while (database.Gate.Snapshot().Waiting < 2 && Environment.TickCount64 < deadline && !tasks.Any(t => t.IsFaulted))
                await Task.Delay(10);
            Assert.True(database.Gate.Snapshot().Waiting >= 2,
                $"Không có 2 người ghi cùng chờ cổng (Waiting = {database.Gate.Snapshot().Waiting}, lỗi: {tasks.FirstOrDefault(t => t.IsFaulted)?.Exception?.GetBaseException().Message}).");
        }
        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromMinutes(5));

        await using var check = database.Context();
        Assert.Equal(each, await check.GrrObservations.Where(x => grr.Select(g => g.Item1).Contains(x.StudyId)).Select(x => x.StudyId).Distinct().CountAsync());
        Assert.Equal(each, await check.GrrAnalysisRuns.CountAsync(x => analysisGrr.Select(g => g.Item1).Contains(x.StudyId)));
        Assert.Equal(each, await check.ArrAnalysisRuns.CountAsync(x => analysisArr.Select(g => g.Item1).Contains(x.StudyId)));
        Assert.Equal(each, await check.ReportRecords.CountAsync(x => reports.Select(g => g.Item1).Contains(x.StudyId) && x.ReportCode != null));
        Assert.Equal(each, await check.AnalysisStudies.CountAsync(x => x.Code.StartsWith("WG-C-NEW")));
        // BUG-040: đếm đúng 4 Study gốc theo Id. Bản nhân bản (DuplicateAsync chạy cùng lúc với UpdateAsync trên cùng Study) chép mô tả
        // của nguồn tại lúc đọc, nên có thể mang "Sửa đồng thời" hoặc mô tả cũ tùy thứ tự — cả hai đều đúng, không đưa vào phép đếm này.
        var editIds = edits.Select(e => e.Item1).ToList();
        Assert.Equal(each, await check.AnalysisStudies.CountAsync(x => editIds.Contains(x.Id) && x.Description == "Sửa đồng thời"));
        // Mỗi Study gốc có đúng một bản nhân bản (đường ghi DuplicateAsync thành công, không bận).
        foreach (var (editId, n) in editIds.Select((id, n) => (id, n)))
            Assert.Equal(1, await check.AnalysisStudies.CountAsync(x => x.Id != editId && x.Code.StartsWith($"WG-C-ED{n}-SAO-")));
        Assert.True((await check.AnalysisStudies.SingleAsync(x => x.Id == archive.Item1)).IsArchived);
        Assert.False((await check.ArrReferences.SingleAsync(x => x.StudyId == import.Item1 && x.PartId == 1)).IsAccepted);
        var s = database.Gate.Snapshot();
        Assert.True(s.MaxQueue >= 2, $"Không có tranh chấp cổng (MaxQueue = {s.MaxQueue}).");
        Assert.Equal((0, 0), (s.Timeouts, s.GuardViolations)); // không ai hết hạn chờ, không lệnh ghi nào ngoài cổng
        database.AssertGateFree();
    }

    [Fact]
    public async Task GateTimeout_OnEveryWritePath_WritesNothing()
    {
        await using var database = await GateDb.CreateAsync(timeout: TimeSpan.FromMilliseconds(300));
        var (grrId, grrToken) = await SeedGrrAsync(database, "WG-T-GRR", withData: false);
        var (analysisId, analysisToken) = await SeedGrrAsync(database, "WG-T-AG");
        var analysisVersion = await VersionAsync(database, analysisId);
        var (arrId, arrToken) = await SeedArrAsync(database, "WG-T-ARR");
        Guid reportStudy, reportRun;
        await using (var seed = database.Context()) (reportStudy, reportRun) = await Task026Data.GrrWithRunAsync(seed, "WG-T-RP");
        var snapshot = await SnapshotAsync(database);

        using (await database.HoldGateAsync())
        {
            async Task Busy(Func<AnalyzerDbContext, Task> write)
            {
                await using var c = database.Context();
                var error = await Assert.ThrowsAsync<WriteGateTimeoutException>(() => write(c));
                Assert.Equal(WriteGateTimeoutException.BusyMessage, error.Message);
            }
            await Busy(async c =>
            {
                var s = new GrrWorksheetService(c);
                var (_, rows) = await s.LoadAsync(grrId);
                await s.SaveAsync(grrId, grrToken, rows.Select(r => r with { Measurement = 1m }).ToList());
            });
            await Busy(c => new ArrWorksheetService(c).SaveAsync(arrId, 1, arrToken, Task031Db.ArrFields(4, (p, a, t) => false), default));
            await Busy(c => new ArrWorksheetService(c).ImportAsync(arrId, arrToken, new ArrFileData([new(2, new ArrFileKey(1), false)], []), true, default));
            await Busy(c => new StudyService(c).CreateAsync(Task031Db.GrrRequest("WG-T-NEW")));
            await Busy(c => new StudyService(c).UpdateAsync(grrId, Task031Db.GrrRequest("WG-T-GRR"), grrToken));
            await Busy(c => new StudyService(c).DuplicateAsync(grrId));
            await Busy(c => new StudyService(c).ArchiveAsync(grrId, grrToken));
            await Busy(c => new GrrWorksheetService(c).AnalyzeAsync(analysisId, analysisToken, analysisVersion, default));
            await Busy(async c =>
            {
                var a = await c.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == arrId);
                await new ArrAnalysisService(c, new ArrWorksheetService(c), new AttributeAgreementCalculator()).AnalyzeAsync(arrId, a.ConcurrencyToken, a.DatasetVersion, default);
            });
            // Phát hành báo cáo: thông điệp và mã lỗi bận của TASK-026 (HTTP 503).
            await using (var c = database.Context())
            {
                var error = await Assert.ThrowsAsync<ReportIssueException>(() =>
                    Task026Data.Service(c, new DelegateRenderer()).IssueAsync("grr", reportStudy, reportRun, "pdf", default));
                Assert.Equal(ReportIssueFailure.Busy, error.Failure);
                Assert.Equal(ReportVersionService.BusyMessage, error.Message);
                Assert.IsType<WriteGateTimeoutException>(error.InnerException);
            }
            Assert.Equal(0, database.Gate.Snapshot().Waiting);
            Assert.Equal(10, database.Gate.Snapshot().Timeouts);
        }
        Assert.Equal(snapshot, await SnapshotAsync(database));
        Assert.Contains(database.Logs.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("Hết thời gian chờ cổng ghi"));
        database.AssertGateFree();
    }

    private static async Task<string> SnapshotAsync(GateDb database)
    {
        await using var c = database.Context();
        return await Task030.LegacyStudies.SnapshotAsync(c);
    }

    // ---------- §9.13(1), §4.5.6: tác nhân ngoài cổng giữ khóa ghi ----------

    [Fact]
    public async Task OutsideLockHolder_WriteStillSucceeds_ViaSqliteRetry_AndLogsWarning()
    {
        await using var database = await GateDb.CreateAsync(defaultTimeoutSeconds: 60); // DEV-FIX-073: đủ dài để tiếp tục sau Delay(300) trễ khi thread pool bị chiếm
        // DEV-FIX-073 (BUG-073 mục 3): đo theo hiệu sau CreateAsync (migration không được tính vào ca này dù máy tải nặng).
        var before = database.Gate.Snapshot().OutsideLockWarnings;
        var logged = database.Logs.Entries.Count;
        await using var outsider = new SqliteConnection(database.ConnectionString);
        await outsider.OpenAsync();
        var transaction = (SqliteTransaction)await outsider.BeginTransactionAsync(); // BEGIN IMMEDIATE ngoài cổng
        // DEV-FIX-073: đồng bộ tường minh thay cho "nhả sau 500 ms" — chỉ nhả khóa ngoài sau khi lệnh ghi ĐÃ có cổng (đang chờ BEGIN IMMEDIATE)
        // và thêm 300 ms (> ngưỡng 200 ms). Trước đây máy tải nặng làm lệnh ghi tới BEGIN muộn, cửa sổ 500 ms hết trước → 0 cảnh báo.
        var writer = Task.Run(async () =>
        {
            await using var context = database.Context();
            await new StudyService(context).CreateAsync(Task031Db.GrrRequest("WG-OUTSIDE"));
        });
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!database.Gate.Snapshot().IsHeld && !writer.IsCompleted)
        {
            Assert.True(DateTime.UtcNow < deadline, "Lệnh ghi không xin được cổng trong 30 s.");
            await Task.Delay(5);
        }
        Assert.False(writer.IsCompleted, "Lệnh ghi phải còn chờ khóa của tác nhân ngoài cổng.");
        await Task.Delay(300);
        transaction.Rollback();
        await writer;
        Assert.Equal(before + 1, database.Gate.Snapshot().OutsideLockWarnings);
        var warning = Assert.Single(database.Logs.Entries.Skip(logged), e => e.Message.Contains("tác nhân ngoài cổng ghi"));
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Equal(SqliteWriteGateSetup.LoggerCategory, warning.Category);
        database.AssertGateFree();
    }

    [Fact]
    public async Task LongHold_LogsWarningWithOperation()
    {
        await using var database = await GateDb.CreateAsync(holdWarning: TimeSpan.FromMilliseconds(100));
        // DEV-FIX-073 (BUG-073): MigrateAsync trong CreateAsync cũng đi qua cổng có ngưỡng 100 ms và có thể vượt ngưỡng khi máy tải nặng.
        // CreateAsync đã chờ xong (mọi lần nhả cổng của migration đã ghi nhận) → đo theo HIỆU từ đây và lọc cảnh báo theo đúng thao tác của test.
        var before = database.Gate.Snapshot().HoldWarnings;
        var logged = database.Logs.Entries.Count;
        await using (var context = database.Context())
        await using (var transaction = await context.BeginWriteTransactionAsync())
        {
            await Task.Delay(250); // thời gian giữ ≥ 250 ms > ngưỡng 100 ms ở mọi mức tải (Task.Delay không kết thúc sớm)
            await transaction.CommitAsync();
        }
        Assert.Equal(before + 1, database.Gate.Snapshot().HoldWarnings);
        var expected = $"thao tác {nameof(WriteGateIntegrationTests)}.{nameof(LongHold_LogsWarningWithOperation)}, kết thúc qua commit";
        var warning = Assert.Single(database.Logs.Entries.Skip(logged), e => e.Message.Contains("Giữ cổng ghi"));
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Contains(expected, warning.Message);
    }

    // ---------- WG-D6: ArrWorksheetFiles.ExportAsync giải phóng wrapper giao dịch, đóng kết nối ngay ----------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ArrExport_ClosesConnection_WhenEnumerationEnds(bool stopEarly)
    {
        await using var database = await GateDb.CreateAsync();
        var (id, _) = await SeedArrAsync(database, "WG-EXPORT");
        await using var context = database.Context();
        var service = new ArrWorksheetService(context);
        var rows = 0;
        await foreach (var row in service.ExportAsync(id, default))
        {
            rows++;
            Assert.Equal(System.Data.ConnectionState.Open, context.Database.GetDbConnection().State);
            if (stopEarly) break;
        }
        Assert.Equal(stopEarly ? 1 : 4 + 4 * 2 * 2, rows);
        Assert.Equal(System.Data.ConnectionState.Closed, context.Database.GetDbConnection().State);
        Assert.Null(context.Database.CurrentTransaction);
        // Kết nối dùng lại được bình thường, và ghi sau đó vẫn qua cổng.
        await new StudyService(context).CreateAsync(Task031Db.GrrRequest("WG-EXPORT-NEXT"));
        Assert.Equal(System.Data.ConnectionState.Closed, context.Database.GetDbConnection().State);
        database.AssertGateFree();
    }

    private static AnalysisStudy NewStudy(string code) => new()
    {
        Id = Guid.NewGuid(), Code = code, Name = code, Type = StudyType.Grr, ModelCode = "WG", ProcessCode = "WG", ProcessName = "WG",
        CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow, ConcurrencyToken = Guid.NewGuid(),
        Configuration = new StudyConfiguration
        {
            NumberOfParts = 2, NumberOfAppraisers = 2, NumberOfTrials = 2, AnalysisMethod = AnalysisMethodCatalog.BalancedCrossedAnova
        }
    };

    /// <summary>Commit thất bại sau khi lệnh ghi đã chạy: EF gọi TransactionFailed, không gọi ClearTransaction.</summary>
    private sealed class FailingCommit : DbTransactionInterceptor
    {
        public override ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction, TransactionEventData eventData,
            InterceptionResult result, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("wg commit failure");
    }

    /// <summary>Chèn run cùng snapshot ngay trước khi EF ghi run mới, trong cùng giao dịch (kết nối đang giữ cổng).</summary>
    private sealed class ConflictingGrrRun : SaveChangesInterceptor
    {
        public Guid? InsertedId { get; private set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var context = (AnalyzerDbContext)eventData.Context!;
            var added = context.ChangeTracker.Entries<GrrAnalysisRun>().Where(x => x.State == EntityState.Added).Select(x => x.Entity).ToList();
            if (InsertedId is null && added.Count == 1)
            {
                var run = added[0];
                InsertedId = Guid.NewGuid();
                await context.Database.ExecuteSqlAsync($"""
                    INSERT INTO GrrAnalysisRuns (Id, StudyId, DatasetVersion, SnapshotToken, AlgorithmVersion, ExecutedAtUtc, Payload)
                    VALUES ({InsertedId.Value.ToString().ToUpperInvariant()}, {run.StudyId.ToString().ToUpperInvariant()}, {run.DatasetVersion},
                            {run.SnapshotToken.ToString().ToUpperInvariant()}, {run.AlgorithmVersion}, {"2026-12-20 00:00:00"}, {"{}"})
                    """, cancellationToken);
            }
            return result;
        }
    }
}
