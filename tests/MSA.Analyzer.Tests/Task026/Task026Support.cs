using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using MSA.Analyzer.Core.ARR;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Web.Reporting;

namespace MSA.Analyzer.Tests.Task026;

/// <summary>CSDL SQLite tệp tạm, cô lập, đã migrate đầy đủ (có trigger của TASK-026). Xóa khi dispose.</summary>
internal sealed class Task026Database : IAsyncDisposable
{
    public string Directory { get; } = Path.Combine(Path.GetTempPath(), "msa-task026-" + Guid.NewGuid().ToString("N"));
    public string FilePath => Path.Combine(Directory, "test.db");
    public string ConnectionString => $"Data Source={FilePath};Pooling=False";
    public List<string> Sql { get; } = [];
    public bool CaptureSql { get; set; }

    public static async Task<Task026Database> CreateAsync()
    {
        var database = new Task026Database();
        System.IO.Directory.CreateDirectory(database.Directory);
        await using var db = database.Context();
        await db.Database.MigrateAsync();
        return database;
    }

    public AnalyzerDbContext Context() => new(new DbContextOptionsBuilder<AnalyzerDbContext>().UseSqlite(ConnectionString)
        .LogTo(message => { if (CaptureSql) lock (Sql) Sql.Add(message); }, [DbLoggerCategory.Database.Command.Name], LogLevel.Information)
        .Options);

    public ValueTask DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        try { System.IO.Directory.Delete(Directory, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        return ValueTask.CompletedTask;
    }
}

internal sealed class FixedClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
}

internal sealed class CapturingLogger<T> : ILogger<T>
{
    public List<(LogLevel Level, string Message)> Entries { get; } = [];
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        lock (Entries) Entries.Add((logLevel, formatter(state, exception)));
    }
}

/// <summary>Renderer giả: gọi hàm tùy biến (mặc định: byte cố định kèm mã báo cáo) để kiểm luồng ghi mà không cần dựng PDF.</summary>
internal sealed class DelegateRenderer(Func<ReportSource, ReportStamp, string, byte[]>? render = null) : IReportDocumentRenderer
{
    public string LayoutVersion => "TEST-1";
    public int Calls;
    public byte[] Render(ReportSource source, ReportStamp stamp, string format)
    {
        Interlocked.Increment(ref Calls);
        return render?.Invoke(source, stamp, format) ?? System.Text.Encoding.UTF8.GetBytes($"{format}:{stamp.ReportCode}:{stamp.ReportVersion}");
    }
}

internal static class Task026Data
{
    public static readonly DateTimeOffset Now = new(2026, 12, 14, 8, 30, 15, TimeSpan.Zero);

    public static ReportVersionService Service(AnalyzerDbContext db, IReportDocumentRenderer? renderer = null, long? maxBytes = null,
        TimeProvider? clock = null, CapturingLogger<ReportVersionService>? logger = null)
    {
        var worksheet = new ArrWorksheetService(db);
        return new(db, new GrrWorksheetService(db), new ArrAnalysisService(db, worksheet, new AttributeAgreementCalculator()),
            renderer ?? new ReportDocumentRenderer(), new ReportStorageOptions(maxBytes ?? ReportStorageOptions.DefaultMaxStoredFileBytes),
            clock ?? new FixedClock(Now), logger ?? new CapturingLogger<ReportVersionService>());
    }

    public static StudySaveRequest GrrRequest(string code) => new()
    {
        Code = code, Name = "Báo cáo " + code, ModelCode = "T026", ProcessCode = "OP-026", ProcessName = "Lịch sử báo cáo",
        Type = StudyType.Grr, NumberOfParts = 2, NumberOfAppraisers = 2, NumberOfTrials = 2, MeasurementUnit = "mm",
        AnalysisMethod = AnalysisMethodCatalog.BalancedCrossedAnova, LowerSpecificationLimit = 0, UpperSpecificationLimit = 16
    };

    /// <summary>Study GR&amp;R 2×2×2 có một run hiện hành (bộ số benchmark của GrrWorksheetTests).</summary>
    public static async Task<(Guid StudyId, Guid RunId)> GrrWithRunAsync(AnalyzerDbContext db, string code, decimal first = 6.25m)
    {
        var id = await new StudyService(db).CreateAsync(GrrRequest(code));
        var runId = await AnalyzeGrrAsync(db, id, first);
        return (id, runId);
    }

    public static async Task<Guid> AnalyzeGrrAsync(AnalyzerDbContext db, Guid id, decimal first = 6.25m)
    {
        var service = new GrrWorksheetService(db);
        var (study, rows) = await service.LoadAsync(id);
        decimal[] values = [first, 8.25m, 7.75m, 9.75m, 9.75m, 11.75m, 12.25m, 14.25m];
        await service.SaveAsync(id, study.ConcurrencyToken, rows.Select((r, i) => r with { Measurement = values[i] }).ToList());
        db.ChangeTracker.Clear();
        var ready = await service.GetReadinessAsync(id);
        var run = await service.AnalyzeAsync(id, ready.ConcurrencyToken, ready.DatasetVersion, default);
        db.ChangeTracker.Clear();
        return run;
    }

    public static async Task<(Guid StudyId, Guid RunId)> ArrWithRunAsync(AnalyzerDbContext db, string code)
    {
        var id = await new StudyService(db).CreateAsync(new StudySaveRequest
        {
            Code = code, Name = "AR&R " + code, ModelCode = "T026", ProcessCode = "ARR-026", ProcessName = "Lịch sử báo cáo AR&R",
            Type = StudyType.Arr, AnalysisMethod = AnalysisMethodCatalog.AttributeAgreement, NumberOfParts = 2, NumberOfAppraisers = 2, NumberOfTrials = 1
        });
        var worksheet = new ArrWorksheetService(db);
        var initial = (await worksheet.LoadAsync(id, 1, default)).Study;
        await worksheet.SaveAsync(id, 1, initial.ConcurrencyToken, new Dictionary<string, string[]>
        {
            ["reference.1"] = ["OK"], ["reference.2"] = ["NG"], ["assessment.1.1.1"] = ["OK"],
            ["assessment.1.2.1"] = ["OK"], ["assessment.2.1.1"] = ["NG"], ["assessment.2.2.1"] = ["NG"]
        }, default);
        db.ChangeTracker.Clear();
        var current = (await worksheet.LoadAsync(id, 1, default)).Study;
        var run = await new ArrAnalysisService(db, worksheet, new AttributeAgreementCalculator())
            .AnalyzeAsync(id, current.ConcurrencyToken, current.DatasetVersion, default);
        db.ChangeTracker.Clear();
        return (id, run);
    }

    /// <summary>Toàn bộ nội dung một bảng dạng chuỗi (sắp xếp), để so trước/sau.</summary>
    public static async Task<List<string>> DumpAsync(SqliteConnection connection, string table)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT * FROM \"{table}\"";
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string>();
        while (await reader.ReadAsync())
            rows.Add(string.Join("|", Enumerable.Range(0, reader.FieldCount).Select(i =>
                reader.GetName(i) + "=" + (reader.IsDBNull(i) ? "NULL" : reader.GetValue(i) is byte[] b ? Convert.ToHexString(b) : Convert.ToString(reader.GetValue(i), System.Globalization.CultureInfo.InvariantCulture)))));
        rows.Sort(StringComparer.Ordinal);
        return rows;
    }

    public static async Task<long> ScalarAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
    }

    public static async Task<int> ExecuteAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return await command.ExecuteNonQueryAsync();
    }
}

/// <summary>
/// TASK-026: các test dựng nhiều PDF, chạy tương tranh và khởi động ứng dụng riêng. Chạy tuần tự sau pha song song
/// (DisableParallelization) để không làm lệch các test đo thời gian chạy song song (Task029ArrSlowClientTests, Task029DrainTimeoutTests).
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class Task026Collection : ICollectionFixture<MSA.Analyzer.Tests.Http.WebAppFixture>
{
    public const string Name = "TASK-026 phiên bản báo cáo (tuần tự)";
}
