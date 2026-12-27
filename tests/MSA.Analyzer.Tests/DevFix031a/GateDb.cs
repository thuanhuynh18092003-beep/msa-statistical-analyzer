using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Data.WriteGate;

namespace MSA.Analyzer.Tests.DevFix031a;

/// <summary>
/// DEV-FIX-031A: CSDL SQLite tệp tạm (WAL) với cổng ghi <b>bật tường minh</b> (không phụ thuộc biến môi trường
/// <c>Database__WriteGate__Enabled</c>), để các test về cổng chạy đúng ở cả hai lượt hồi quy (<c>Enabled=true/false</c>).
/// <c>Default Timeout</c> nhỏ: nếu cổng không xếp hàng, ghi đồng thời sẽ lỗi "database is locked".
/// TASK-045 (BUG-082): <c>Pooling=False</c> làm mỗi người ghi mở/đóng kết nối thật; kết nối cuối đóng lại thì SQLite checkpoint WAL ngoài cổng ghi, chậm
/// theo tốc độ đĩa. Ca nào đo tranh chấp của nhiều người ghi thì dùng <c>pooling: true</c> (như ứng dụng, chuỗi kết nối mặc định có pooling).
/// </summary>
internal sealed class GateDb : IAsyncDisposable
{
    private readonly DirectoryInfo directory;

    private GateDb(DirectoryInfo directory, int defaultTimeoutSeconds, bool pooling, SqliteWriteGateOptions options)
    {
        this.directory = directory;
        FilePath = Path.Combine(directory.FullName, "gate.db");
        ConnectionString = $"Data Source={FilePath};Default Timeout={defaultTimeoutSeconds};Pooling={pooling}";
        Options = options;
        Setup = new SqliteWriteGateSetup(options, Logs);
    }

    public string FilePath { get; }
    public string ConnectionString { get; }
    public SqliteWriteGateOptions Options { get; }
    public SqliteWriteGateSetup Setup { get; }
    public CapturingLoggerFactory Logs { get; } = new();

    /// <summary>Cổng ghi của tệp CSDL này trong tiến trình.</summary>
    public SqliteWriteGate Gate => SqliteWriteGateRegistry.Shared.For(new SqliteConnection(ConnectionString));

    public static async Task<GateDb> CreateAsync(TimeSpan? timeout = null, int defaultTimeoutSeconds = 1, bool guardThrows = true,
        TimeSpan? holdWarning = null, bool pooling = false)
    {
        var db = new GateDb(Directory.CreateTempSubdirectory("msa-devfix031a-"), defaultTimeoutSeconds, pooling, new SqliteWriteGateOptions
        {
            Enabled = true, Timeout = timeout ?? TimeSpan.FromSeconds(15), GuardThrows = guardThrows,
            HoldWarning = holdWarning ?? SqliteWriteGateOptions.DefaultHoldWarning
        });
        await using var context = db.Context();
        await context.Database.MigrateAsync();
        return db;
    }

    public AnalyzerDbContext Context(params IInterceptor[] interceptors)
    {
        var builder = new DbContextOptionsBuilder<AnalyzerDbContext>().UseSqlite(ConnectionString).UseSqliteWriteGate(Setup);
        if (interceptors.Length > 0) builder.AddInterceptors(interceptors);
        return new AnalyzerDbContext(builder.Options);
    }

    /// <summary>Giữ cổng từ một luồng logic khác (như một request khác đang ghi) tới khi dispose.</summary>
    public async Task<WriteGateLease> HoldGateAsync()
    {
        Task<WriteGateLease> pending;
        using (ExecutionContext.SuppressFlow())
            pending = Task.Run(() => Gate.AcquireAsync(TimeSpan.FromSeconds(30), default));
        return await pending;
    }

    public void AssertGateFree()
    {
        var s = Gate.Snapshot();
        Assert.False(s.IsHeld, $"Cổng ghi vẫn bị giữ ({s.CurrentOperation}).");
        Assert.Equal(0, s.Waiting);
        // Lần xin kế tiếp được ngay.
        var next = Gate.AcquireCoreAsync(null, null, TimeSpan.FromSeconds(1), default);
        Assert.True(next.IsCompletedSuccessfully);
        next.Result.Release();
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
}

/// <summary>Ghi lại log (mức, danh mục, nội dung) để kiểm cảnh báo của cổng ghi.</summary>
internal sealed class CapturingLoggerFactory : ILoggerFactory
{
    public sealed record Entry(LogLevel Level, string Category, string Message);
    private readonly List<Entry> entries = [];

    public IReadOnlyList<Entry> Entries { get { lock (entries) return entries.ToList(); } }
    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);
    public void AddProvider(ILoggerProvider provider) { }
    public void Dispose() { }

    private sealed class Logger(CapturingLoggerFactory owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (owner.entries) owner.entries.Add(new(logLevel, category, formatter(state, exception)));
        }
    }
}
