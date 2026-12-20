using System.Data;
using System.Data.Common;
using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;

namespace MSA.Analyzer.Infrastructure.Data.WriteGate;

/// <summary>
/// ADR-003 §4.5.3(2): gắn cổng ghi vào EF. Mọi giao dịch EF trên SQLite (<c>Database.BeginTransactionAsync</c> và giao dịch ngầm của
/// <c>SaveChangesAsync</c>) lấy cổng trước khi phát <c>BEGIN IMMEDIATE</c>. Thứ tự: lấy cổng → BEGIN IMMEDIATE → … → COMMIT → nhả cổng.
/// Nhả cổng ở: commit, rollback, lỗi commit/rollback, BEGIN lỗi, giao dịch bị dispose khi chưa commit (<see cref="GatedRelationalTransaction"/>),
/// và lớp chặn cuối: đóng hoặc hủy kết nối đang giữ. Mỗi lần giữ chỉ nhả một lần.
/// Giao dịch đọc trì hoãn (<c>SqliteConnection.BeginTransaction(deferred: true)</c> + <c>UseTransaction</c>) không qua cổng.
/// </summary>
internal sealed class SqliteWriteGateInterceptor(SqliteWriteGateOptions options, SqliteWriteGateRegistry registry, ILogger logger)
    : DbTransactionInterceptor, IDbConnectionInterceptor
{
    public SqliteWriteGateOptions Options { get; } = options;
    internal SqliteWriteGateRegistry Registry { get; } = registry;

    public override async ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(DbConnection connection,
        TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
    {
        if (!Options.Enabled || result.HasResult || connection is not SqliteConnection sqlite) return result;
        var lease = await AcquireAsync(sqlite, cancellationToken).ConfigureAwait(false);
        var started = Stopwatch.GetTimestamp();
        DbTransaction transaction;
        try
        {
            transaction = await sqlite.BeginTransactionAsync(eventData.IsolationLevel, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            WriteGateLeases.Release(sqlite, "begin-failed");
            throw;
        }
        WriteGateLeases.Bind(transaction, sqlite);
        CheckBeginDuration(lease, Stopwatch.GetElapsedTime(started));
        return InterceptionResult<DbTransaction>.SuppressWithResult(transaction);
    }

    /// <summary>Nhánh đồng bộ: giữ cho đủ hợp đồng; mã ứng dụng không dùng API ghi đồng bộ (dây báo §4.5.8(3)).</summary>
    public override InterceptionResult<DbTransaction> TransactionStarting(DbConnection connection,
        TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result)
    {
        if (!Options.Enabled || result.HasResult || connection is not SqliteConnection sqlite) return result;
        var lease = AcquireAsync(sqlite, CancellationToken.None).GetAwaiter().GetResult();
        var started = Stopwatch.GetTimestamp();
        DbTransaction transaction;
        try
        {
            transaction = sqlite.BeginTransaction(eventData.IsolationLevel);
        }
        catch
        {
            WriteGateLeases.Release(sqlite, "begin-failed");
            throw;
        }
        WriteGateLeases.Bind(transaction, sqlite);
        CheckBeginDuration(lease, Stopwatch.GetElapsedTime(started));
        return InterceptionResult<DbTransaction>.SuppressWithResult(transaction);
    }

    private async Task<WriteGateLease> AcquireAsync(SqliteConnection connection, CancellationToken ct)
    {
        // Cùng kết nối còn giữ cổng (giao dịch trước kết thúc mà không qua điểm nhả nào): dùng lại, không tự chờ chính mình.
        if (WriteGateLeases.Get(connection) is { } current)
        {
            logger.LogWarning("Kết nối bắt đầu giao dịch ghi mới khi vẫn giữ cổng ghi của giao dịch trước (lần giữ {LeaseId}); dùng lại cổng.", current.Id);
            return current;
        }
        var gate = Registry.For(connection);
        // BUG-038: tên thao tác lấy ngay khi xin cổng, trên ngăn xếp đồng bộ của nơi gọi (sau await, ngăn xếp không còn khung của
        // dịch vụ ứng dụng). Cổng gắn tên vào lần giữ ngay khi cấp, để Warning "Hết thời gian chờ cổng ghi" của người khác và
        // Snapshot().CurrentOperation đọc được.
        var operation = OperationName() is var name && name != UnknownOperation ? name : null;
        WriteGateLease lease;
        try
        {
            lease = await gate.AcquireCoreAsync(WriteGateFlow.Current, connection, Options.Timeout, ct, operation).ConfigureAwait(false);
        }
        catch (WriteGateTimeoutException)
        {
            var s = gate.Snapshot();
            logger.LogWarning("Hết thời gian chờ cổng ghi ({TimeoutSeconds} s): {Waiting} yêu cầu đang chờ, cổng đang được giữ {HeldMs} ms bởi {Operation}. Không ghi gì.",
                Options.Timeout.TotalSeconds, s.Waiting, (long)s.CurrentHold.TotalMilliseconds, s.CurrentOperation ?? UnknownOperation);
            throw;
        }
        WriteGateLeases.Set(connection, lease, this);
        return lease;
    }

    private void CheckBeginDuration(WriteGateLease lease, TimeSpan elapsed)
    {
        if (elapsed <= Options.OutsideLockWarning) return;
        lease.Gate.RecordOutsideLock();
        logger.LogWarning("Khóa ghi SQLite đang bị giữ bởi tác nhân ngoài cổng ghi (tiến trình khác, công cụ bên ngoài hoặc đường ghi lách cổng): " +
            "BEGIN IMMEDIATE chờ {ElapsedMs} ms sau khi đã có cổng (CSDL {Database}).", (long)elapsed.TotalMilliseconds, lease.Gate.Key);
    }

    /// <summary>Ghi nhận việc nhả cổng (gọi từ <see cref="WriteGateLeases.Release"/>).</summary>
    internal void OnRelease(WriteGateLease lease, string exitPath)
    {
        var held = lease.Held;
        if (!lease.Release()) return;
        if (held <= Options.HoldWarning) return;
        lease.Gate.RecordHoldWarning();
        logger.LogWarning("Giữ cổng ghi {HeldMs} ms (ngưỡng {ThresholdMs} ms), thao tác {Operation}, kết thúc qua {ExitPath}.",
            (long)held.TotalMilliseconds, (long)Options.HoldWarning.TotalMilliseconds, lease.Operation ?? OperationName(), exitPath);
    }

    /// <summary>Tên thao tác khi không tìm được khung của ứng dụng trên ngăn xếp.</summary>
    internal const string UnknownOperation = "(không rõ)";

    /// <summary>Tên thao tác gần nhất của ứng dụng trên ngăn xếp (tính khi xin cổng, BUG-038, và khi ghi cảnh báo).</summary>
    internal static string OperationName()
    {
        foreach (var frame in new StackTrace(false).GetFrames())
        {
            var type = frame.GetMethod()?.DeclaringType;
            if (type?.Namespace is not { } ns || !ns.StartsWith("MSA.Analyzer", StringComparison.Ordinal) ||
                ns.EndsWith(".WriteGate", StringComparison.Ordinal)) continue;
            var outer = type;
            var method = frame.GetMethod()!.Name;
            // Máy trạng thái async: <SaveAsync>d__12.MoveNext → SaveAsync trên lớp chứa.
            if (outer.Name.StartsWith('<') && outer.DeclaringType is not null)
            {
                method = outer.Name[1..outer.Name.IndexOf('>', StringComparison.Ordinal)];
                outer = outer.DeclaringType;
            }
            if (outer.Name == nameof(AnalyzerDbContext)) continue;
            return $"{outer.Name}.{method}";
        }
        return UnknownOperation;
    }

    public override void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData) =>
        ReleaseFor(transaction, "commit");

    public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
        CancellationToken cancellationToken = default)
    {
        ReleaseFor(transaction, "commit");
        return Task.CompletedTask;
    }

    public override void TransactionRolledBack(DbTransaction transaction, TransactionEndEventData eventData) =>
        ReleaseFor(transaction, "rollback");

    public override Task TransactionRolledBackAsync(DbTransaction transaction, TransactionEndEventData eventData,
        CancellationToken cancellationToken = default)
    {
        ReleaseFor(transaction, "rollback");
        return Task.CompletedTask;
    }

    public override void TransactionFailed(DbTransaction transaction, TransactionErrorEventData eventData)
    {
        if (IsEndAction(eventData.Action)) ReleaseFor(transaction, "failed:" + eventData.Action);
    }

    public override Task TransactionFailedAsync(DbTransaction transaction, TransactionErrorEventData eventData,
        CancellationToken cancellationToken = default)
    {
        if (IsEndAction(eventData.Action)) ReleaseFor(transaction, "failed:" + eventData.Action);
        return Task.CompletedTask;
    }

    /// <summary>Lỗi khi commit/rollback kết thúc giao dịch; lỗi savepoint thì giao dịch vẫn mở nên chưa nhả.</summary>
    private static bool IsEndAction(string action) =>
        action.Equals("Commit", StringComparison.OrdinalIgnoreCase) || action.Equals("Rollback", StringComparison.OrdinalIgnoreCase);

    void IDbConnectionInterceptor.ConnectionClosed(DbConnection connection, ConnectionEndEventData eventData) =>
        Release(connection, "connection-closed");

    Task IDbConnectionInterceptor.ConnectionClosedAsync(DbConnection connection, ConnectionEndEventData eventData)
    {
        Release(connection, "connection-closed");
        return Task.CompletedTask;
    }

    void IDbConnectionInterceptor.ConnectionDisposed(DbConnection connection, ConnectionEndEventData eventData) =>
        Release(connection, "connection-disposed");

    Task IDbConnectionInterceptor.ConnectionDisposedAsync(DbConnection connection, ConnectionEndEventData eventData)
    {
        Release(connection, "connection-disposed");
        return Task.CompletedTask;
    }

    private static void ReleaseFor(DbTransaction transaction, string exitPath) => WriteGateLeases.ReleaseTransaction(transaction, exitPath);

    private static void Release(DbConnection? connection, string exitPath)
    {
        if (connection is not null) WriteGateLeases.Release(connection, exitPath);
    }

}
