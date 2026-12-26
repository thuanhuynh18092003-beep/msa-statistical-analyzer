using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MSA.Analyzer.Core.ARR;
using MSA.Analyzer.Core.Interfaces;
using MSA.Analyzer.Core.Models;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Services;

namespace MSA.Analyzer.Tests.Task031;

/// <summary>
/// TASK-031: CSDL SQLite tệp tạm (WAL, như bản chạy thật) để kiểm khóa ghi giữa nhiều kết nối.
/// <c>Default Timeout</c> nhỏ để một thao tác ghi bị chặn sẽ lỗi "database is locked" thay vì chờ 30 s.
/// </summary>
internal sealed class Task031Db : IAsyncDisposable
{
    private readonly DirectoryInfo directory;

    private Task031Db(DirectoryInfo directory, int timeoutSeconds)
    {
        this.directory = directory;
        ConnectionString = $"Data Source={Path.Combine(directory.FullName, "task031.db")};Default Timeout={timeoutSeconds};Pooling=False";
    }

    public string ConnectionString { get; }

    public static async Task<Task031Db> CreateAsync(int timeoutSeconds = 1)
    {
        var db = new Task031Db(Directory.CreateTempSubdirectory("msa-task031-"), timeoutSeconds);
        await using var context = db.Context();
        await context.Database.MigrateAsync();
        return db;
    }

    public AnalyzerDbContext Context(params IInterceptor[] interceptors)
    {
        var builder = new DbContextOptionsBuilder<AnalyzerDbContext>().UseSqlite(ConnectionString);
        if (interceptors.Length > 0) builder.AddInterceptors(interceptors);
        return new AnalyzerDbContext(builder.Options);
    }

    public async ValueTask DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        for (var i = 0; ; i++)
        {
            try { directory.Delete(true); return; }
            catch (IOException) when (i < 20) { await Task.Delay(50); }
        }
    }

    public static StudySaveRequest GrrRequest(string code, decimal? lsl = 0, decimal? usl = 16) => new()
    {
        Code = code, Type = StudyType.Grr, ModelCode = "T031", ProcessCode = "OP-031", ProcessName = "Phân tích ba pha",
        NumberOfParts = 2, NumberOfAppraisers = 2, NumberOfTrials = 2, MeasurementUnit = "mm",
        AnalysisMethod = "Balanced Crossed ANOVA", LowerSpecificationLimit = lsl, UpperSpecificationLimit = usl
    };

    public static StudySaveRequest ArrRequest(string code, int parts = 4) => new()
    {
        Code = code, Type = StudyType.Arr, ModelCode = "T031", ProcessCode = "OP-031", ProcessName = "Phân tích AR&R",
        NumberOfParts = parts, NumberOfAppraisers = 2, NumberOfTrials = 2, AnalysisMethod = AnalysisMethodCatalog.AttributeAgreement
    };

    public static readonly decimal[] Benchmark = [6.25m, 8.25m, 7.75m, 9.75m, 9.75m, 11.75m, 12.25m, 14.25m];

    /// <summary>Study GR&amp;R 2×2×2 đủ dữ liệu (bộ chuẩn của GrrWorksheetTests). Trả Id, token và phiên bản hiện hành.</summary>
    public async Task<(Guid Id, Guid Token, int Version)> SeedGrrAsync(string code)
    {
        await using var context = Context();
        var id = await new StudyService(context).CreateAsync(GrrRequest(code));
        var service = new GrrWorksheetService(context);
        var (study, rows) = await service.LoadAsync(id);
        await service.SaveAsync(id, study.ConcurrencyToken, rows.Select((r, i) => r with { Measurement = Benchmark[i] }).ToList());
        var ready = await service.GetReadinessAsync(id);
        return (id, ready.ConcurrencyToken, (int)ready.DatasetVersion);
    }

    public static Dictionary<string, string[]> ArrFields(int parts, Func<int, int, int, bool>? decision = null)
    {
        var fields = new Dictionary<string, string[]>();
        for (var p = 1; p <= parts; p++)
        {
            fields[$"reference.{p}"] = [p % 2 == 1 ? "OK" : "NG"];
            for (var a = 1; a <= 2; a++)
            for (var t = 1; t <= 2; t++)
                fields[$"assessment.{p}.{a}.{t}"] = [(decision?.Invoke(p, a, t) ?? (p % 2 == 1)) ? "OK" : "NG"];
        }
        return fields;
    }

    /// <summary>Study AR&amp;R đủ dữ liệu, 2 người × 2 lần. Trả Id, token và phiên bản hiện hành.</summary>
    public async Task<(Guid Id, Guid Token, int Version)> SeedArrAsync(string code, int parts = 4)
    {
        await using var context = Context();
        var id = await new StudyService(context).CreateAsync(ArrRequest(code, parts));
        var worksheet = new ArrWorksheetService(context);
        var study = (await worksheet.LoadAsync(id, 1, default)).Study;
        await worksheet.SaveAsync(id, 1, study.ConcurrencyToken, ArrFields(parts), default);
        study = (await worksheet.LoadAsync(id, 1, default)).Study;
        return (id, study.ConcurrencyToken, study.DatasetVersion);
    }

    public async Task<(int GrrRuns, int ArrRuns)> RunCountsAsync(Guid id)
    {
        await using var context = Context();
        return (await context.GrrAnalysisRuns.CountAsync(x => x.StudyId == id), await context.ArrAnalysisRuns.CountAsync(x => x.StudyId == id));
    }

    public async Task<(Guid Token, int Version, StudyStatus Status, bool Outdated, bool Archived)> StudyAsync(Guid id)
    {
        await using var context = Context();
        var s = await context.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == id);
        return (s.ConcurrencyToken, s.DatasetVersion, s.Status, s.AnalysisOutdated, s.IsArchived);
    }
}

/// <summary>Chạy một hành động ngay trước khi pha ghi mở giao dịch <c>BEGIN IMMEDIATE</c> (tức là sau pha đọc và pha tính).</summary>
internal sealed class BeforeWriteTransaction(Func<Task> action) : DbTransactionInterceptor
{
    public int Count { get; private set; }

    public override async ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(DbConnection connection,
        TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
    {
        Count++;
        await action();
        return result;
    }
}

/// <summary>Chạy một hành động sau lệnh đọc thứ <paramref name="afterReader"/> của context (một lần).</summary>
internal sealed class AfterReader(int afterReader, Func<Task> action) : DbCommandInterceptor
{
    private int readers;
    public bool Fired { get; private set; }

    public override async ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
        DbDataReader result, CancellationToken cancellationToken = default)
    {
        if (++readers == afterReader && !Fired)
        {
            Fired = true;
            await action();
        }
        return result;
    }
}

/// <summary>
/// DEV-FIX-062 (BUG-062): điểm hẹn của hai phân tích đồng thời trong test. Hạn chờ chỉ để test không treo khi mã sai
/// (một bên không tới được điểm hẹn), nên đặt rộng (60 s): bên tới sau cần thread pool để chạy tiếp, và khi pool đang bị
/// các test khác chiếm thì có thể chậm hơn 10 s. Chờ trên luồng riêng để bên tới trước không chiếm thêm luồng pool.
/// </summary>
internal static class TestRendezvous
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    /// <summary>Chờ <paramref name="barrier"/> trên luồng riêng (không dùng thread pool); không hẹn được trong <see cref="Timeout"/> thì test đỏ.</summary>
    public static Task SignalAndWaitOnOwnThread(Barrier barrier) => Task.Factory.StartNew(
        () => Assert.True(barrier.SignalAndWait(Timeout), "Hai phân tích không cùng tới điểm hẹn."),
        CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
}

/// <summary>Bộ tính AR&amp;R thật, gọi thêm <paramref name="during"/> trong lúc "tính" (mô phỏng bootstrap dài).</summary>
internal sealed class HookedArrCalculator(Action during) : IAttributeAgreementCalculator
{
    private readonly AttributeAgreementCalculator inner = new();
    public int Calls;

    public AttributeResult Calculate(IReadOnlyCollection<AttributeAssessment> assessments)
    {
        Interlocked.Increment(ref Calls);
        during();
        return inner.Calculate(assessments);
    }
}
