using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MSA.Analyzer.Infrastructure.Data.WriteGate;

/// <summary>
/// Bộ cổng ghi của một cấu hình: tùy chọn, interceptor giao dịch/kết nối và bộ canh lệnh ghi. DI đăng ký một thể hiện singleton
/// (<c>AddAnalyzerInfrastructure</c>); <see cref="AnalyzerDbContext"/> tạo ngoài DI dùng <see cref="Default"/>. Mọi thể hiện dùng chung
/// <see cref="SqliteWriteGateRegistry.Shared"/>, nên một tệp CSDL chỉ có một cổng trong tiến trình.
/// </summary>
public sealed class SqliteWriteGateSetup
{
    public const string LoggerCategory = "MSA.Analyzer.Infrastructure.Data.SqliteWriteGate";
    private static readonly Lazy<SqliteWriteGateSetup> DefaultSetup =
        new(() => new SqliteWriteGateSetup(SqliteWriteGateOptions.FromEnvironmentVariables(), NullLoggerFactory.Instance));

    public SqliteWriteGateSetup(SqliteWriteGateOptions options, ILoggerFactory? loggerFactory)
        : this(options, loggerFactory, SqliteWriteGateRegistry.Shared)
    {
    }

    internal SqliteWriteGateSetup(SqliteWriteGateOptions options, ILoggerFactory? loggerFactory, SqliteWriteGateRegistry registry)
    {
        Options = options;
        Registry = registry;
        var logger = (loggerFactory ?? NullLoggerFactory.Instance).CreateLogger(LoggerCategory);
        Gate = new SqliteWriteGateInterceptor(options, registry, logger);
        Guard = new SqliteWriteGuardInterceptor(options, registry, logger);
    }

    /// <summary>Cấu hình cho <see cref="AnalyzerDbContext"/> tạo ngoài DI (đọc biến môi trường <c>Database__WriteGate__*</c>).</summary>
    public static SqliteWriteGateSetup Default => DefaultSetup.Value;

    public SqliteWriteGateOptions Options { get; }
    internal SqliteWriteGateRegistry Registry { get; }
    internal SqliteWriteGateInterceptor Gate { get; }
    internal SqliteWriteGuardInterceptor Guard { get; }

    /// <summary>Số liệu các cổng của các tệp CSDL trong tiến trình (log, health check ADR-004).</summary>
    public IReadOnlyList<SqliteWriteGateSnapshot> Snapshots() => Registry.Snapshots();

    /// <summary>Tùy chọn của cổng đã gắn vào <paramref name="options"/> (null nếu chưa gắn).</summary>
    internal static SqliteWriteGateOptions? OptionsIn(DbContextOptions options) =>
        options.FindExtension<CoreOptionsExtension>()?.Interceptors?.OfType<SqliteWriteGateInterceptor>().FirstOrDefault()?.Options;

    internal void Apply(DbContextOptionsBuilder builder)
    {
        builder.AddInterceptors(Gate, Guard)
            .ReplaceService<IRelationalTransactionFactory, GatedRelationalTransactionFactory>();
    }
}

public static class SqliteWriteGateExtensions
{
    /// <summary>ADR-003 §4.5.3(2): gắn cổng ghi FIFO và bộ canh lệnh ghi vào một <see cref="DbContext"/> SQLite.</summary>
    public static DbContextOptionsBuilder UseSqliteWriteGate(this DbContextOptionsBuilder builder, SqliteWriteGateSetup setup)
    {
        ArgumentNullException.ThrowIfNull(setup);
        setup.Apply(builder);
        return builder;
    }

    public static DbContextOptionsBuilder<TContext> UseSqliteWriteGate<TContext>(this DbContextOptionsBuilder<TContext> builder,
        SqliteWriteGateSetup setup) where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(setup);
        setup.Apply(builder);
        return builder;
    }
}
