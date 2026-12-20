using System.Collections.Concurrent;
using System.Data.Common;
using System.Runtime.CompilerServices;
using Microsoft.Data.Sqlite;

namespace MSA.Analyzer.Infrastructure.Data.WriteGate;

/// <summary>
/// Một cổng ghi cho mỗi tệp CSDL trong tiến trình (khóa theo đường dẫn tuyệt đối đã chuẩn hóa của <c>Data Source</c>, §4.5.3(1)).
/// Dùng chung cho mọi <see cref="AnalyzerDbContext"/> của tiến trình, tạo qua DI hay không. CSDL bộ nhớ riêng (<c>:memory:</c>)
/// chỉ thấy được từ đúng một kết nối nên có cổng riêng theo kết nối.
/// </summary>
internal sealed class SqliteWriteGateRegistry
{
    public static SqliteWriteGateRegistry Shared { get; } = new();

    private readonly ConcurrentDictionary<string, SqliteWriteGate> files = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConditionalWeakTable<DbConnection, SqliteWriteGate> privateMemory = new();

    public SqliteWriteGate For(SqliteConnection connection)
    {
        var key = KeyOf(connection);
        return key is null
            ? privateMemory.GetValue(connection, static c => new SqliteWriteGate($"memory:{RuntimeHelpers.GetHashCode(c)}"))
            : files.GetOrAdd(key, static k => new SqliteWriteGate(k));
    }

    public IReadOnlyList<SqliteWriteGateSnapshot> Snapshots() => files.Values.Select(x => x.Snapshot()).ToList();

    /// <summary>Khóa cổng; <c>null</c> nếu là CSDL bộ nhớ riêng của kết nối.</summary>
    internal static string? KeyOf(SqliteConnection connection)
    {
        var options = new SqliteConnectionStringBuilder(connection.ConnectionString);
        var source = options.DataSource;
        var memory = options.Mode == SqliteOpenMode.Memory || string.IsNullOrEmpty(source) ||
            string.Equals(source, ":memory:", StringComparison.OrdinalIgnoreCase);
        if (memory)
            return options.Cache == SqliteCacheMode.Shared && !string.IsNullOrEmpty(source) && source != ":memory:" ? $"memory-shared:{source}" : null;
        // Khi kết nối đã mở, DataSource là tên tệp SQLite thực dùng (đường dẫn tuyệt đối).
        var path = connection.State == System.Data.ConnectionState.Open && !string.IsNullOrEmpty(connection.DataSource)
            ? connection.DataSource : source;
        return NormalizePath(path);
    }

    internal static string NormalizePath(string path)
    {
        if (path.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            path = path[5..];
            var query = path.IndexOf('?', StringComparison.Ordinal);
            if (query >= 0) path = path[..query];
            path = Uri.UnescapeDataString(path);
        }
        return Path.GetFullPath(path);
    }
}

/// <summary>Kết nối nào đang giữ cổng (dùng chung cho interceptor giao dịch, bộ canh lệnh ghi và giao dịch EF khi dispose).</summary>
internal static class WriteGateLeases
{
    private sealed class Entry(WriteGateLease lease, SqliteWriteGateInterceptor owner)
    {
        public WriteGateLease Lease { get; } = lease;
        public SqliteWriteGateInterceptor Owner { get; } = owner;
    }

    private static readonly ConditionalWeakTable<DbConnection, Entry> Table = new();
    // SqliteTransaction.Connection trở thành null sau commit/rollback, nên giữ ánh xạ giao dịch → kết nối riêng.
    private static readonly ConditionalWeakTable<DbTransaction, DbConnection> Transactions = new();

    public static void Bind(DbTransaction transaction, DbConnection connection) => Transactions.AddOrUpdate(transaction, connection);

    /// <summary>Nhả cổng của kết nối đã mở <paramref name="transaction"/> (nếu giao dịch đó do cổng mở).</summary>
    public static void ReleaseTransaction(DbTransaction transaction, string exitPath)
    {
        if (!Transactions.TryGetValue(transaction, out var connection)) return;
        Transactions.Remove(transaction);
        Release(connection, exitPath);
    }

    public static void Set(DbConnection connection, WriteGateLease lease, SqliteWriteGateInterceptor owner) =>
        Table.AddOrUpdate(connection, new Entry(lease, owner));

    public static WriteGateLease? Get(DbConnection connection) =>
        Table.TryGetValue(connection, out var entry) && !entry.Lease.IsReleased ? entry.Lease : null;

    public static bool Holds(DbConnection connection) => Get(connection) is not null;

    /// <summary>Nhả cổng mà <paramref name="connection"/> đang giữ (nếu có). An toàn khi gọi nhiều lần.</summary>
    public static void Release(DbConnection connection, string exitPath)
    {
        if (!Table.TryGetValue(connection, out var entry)) return;
        Table.Remove(connection);
        entry.Owner.OnRelease(entry.Lease, exitPath);
    }
}
