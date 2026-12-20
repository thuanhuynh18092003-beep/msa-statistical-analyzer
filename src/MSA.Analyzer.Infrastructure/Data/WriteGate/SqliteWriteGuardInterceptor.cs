using System.Data.Common;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;

namespace MSA.Analyzer.Infrastructure.Data.WriteGate;

/// <summary>
/// ADR-003 §4.5.8(1): bộ canh lệnh ghi. Lệnh không phải đọc (<c>INSERT</c>, <c>UPDATE</c>, <c>DELETE</c>, <c>REPLACE</c>, <c>CREATE</c>,
/// <c>DROP</c>, <c>ALTER</c>, <c>PRAGMA</c> có gán…) chạy trên kết nối <b>không giữ cổng</b> — lệnh SQL thô hoặc cập nhật/xóa hàng loạt của EF
/// tự commit, hoặc ghi trong giao dịch đọc trì hoãn — thì: chế độ ném lỗi (Development/Testing) → lệnh lỗi
/// <see cref="InvalidOperationException"/> trước khi chạy; chế độ log (Production) → log Error + bộ đếm, không chặn
/// (thử lại của SQLite vẫn giữ dữ liệu đúng). Ngoại lệ: lệnh của migration/tạo lược đồ (<see cref="CommandSource.Migrations"/>).
/// </summary>
internal sealed partial class SqliteWriteGuardInterceptor(SqliteWriteGateOptions options, SqliteWriteGateRegistry registry, ILogger logger)
    : DbCommandInterceptor
{
    public const string ViolationMessage = "Lệnh ghi chạy ngoài cổng ghi (ADR-003 §4.5.8): ghi CSDL phải nằm trong giao dịch EF (BeginWriteTransactionAsync/SaveChangesAsync).";

    public SqliteWriteGateOptions Options { get; } = options;

    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        Check(command, eventData);
        return result;
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
        InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        Check(command, eventData);
        return ValueTask.FromResult(result);
    }

    public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
    {
        Check(command, eventData);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
        InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Check(command, eventData);
        return ValueTask.FromResult(result);
    }

    public override InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
    {
        Check(command, eventData);
        return result;
    }

    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command, CommandEventData eventData,
        InterceptionResult<object> result, CancellationToken cancellationToken = default)
    {
        Check(command, eventData);
        return ValueTask.FromResult(result);
    }

    private void Check(DbCommand command, CommandEventData eventData)
    {
        if (!Options.Enabled || eventData.CommandSource == CommandSource.Migrations) return;
        if ((command.Connection ?? eventData.Connection) is not SqliteConnection connection || WriteGateLeases.Holds(connection)) return;
        if (!IsWrite(command.CommandText)) return;
        registry.For(connection).RecordGuardViolation();
        var text = command.CommandText.Length > 160 ? command.CommandText[..160] + "…" : command.CommandText;
        if (Options.GuardThrows) throw new InvalidOperationException($"{ViolationMessage} Lệnh: {text}");
        logger.LogError("{Message} Thao tác {Operation}. Lệnh: {CommandText}", ViolationMessage, SqliteWriteGateInterceptor.OperationName(), text);
    }

    /// <summary>
    /// Lệnh có thay đổi CSDL không. Bỏ chú thích, chuỗi và tên trong dấu nháy trước khi tìm từ khóa, nên tên cột như <c>"UpdatedAtUtc"</c>
    /// hay hàm <c>replace(…)</c> không bị nhầm.
    /// </summary>
    public static bool IsWrite(string? sql)
    {
        if (string.IsNullOrWhiteSpace(sql)) return false;
        var bare = Quoted().Replace(sql, " ");
        return WriteKeyword().IsMatch(bare) || PragmaAssignment().IsMatch(bare);
    }

    [GeneratedRegex(@"--[^\n]*|/\*.*?\*/|'(?:[^']|'')*'|""(?:[^""]|"""")*""|\[[^\]]*\]|`(?:[^`]|``)*`", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex Quoted();

    [GeneratedRegex(@"\b(INSERT|UPDATE|DELETE|CREATE|DROP|ALTER|VACUUM|REINDEX|ANALYZE|ATTACH|DETACH)\b|\bREPLACE\b(?!\s*\()", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WriteKeyword();

    [GeneratedRegex(@"\bPRAGMA\s+[\w.]+\s*=", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PragmaAssignment();
}
