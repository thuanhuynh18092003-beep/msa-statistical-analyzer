using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Infrastructure.Data;

namespace MSA.Analyzer.Tests;

/// <summary>
/// DEV-FIX-031A (ADR-003 §4.5.8): ghi chuẩn bị dữ liệu của test bằng SQL trực tiếp phải nằm trong giao dịch ghi (qua cổng ghi),
/// giống mã ứng dụng. Bộ canh lệnh ghi ở chế độ ném lỗi làm lệnh ghi tự commit ngoài cổng thất bại.
/// </summary>
internal static class TestWrites
{
    public static async Task<T> InWriteTransactionAsync<T>(this AnalyzerDbContext db, Func<Task<T>> write)
    {
        await using var transaction = await db.BeginWriteTransactionAsync();
        var result = await write();
        await transaction.CommitAsync();
        return result;
    }

    public static Task InWriteTransactionAsync(this AnalyzerDbContext db, Func<Task> write) =>
        db.InWriteTransactionAsync(async () => { await write(); return 0; });

    public static T InWriteTransaction<T>(this AnalyzerDbContext db, Func<T> write)
    {
        using var transaction = db.Database.BeginTransaction();
        var result = write();
        transaction.Commit();
        return result;
    }

    public static Task<int> ExecuteSqlRawInWriteTransactionAsync(this AnalyzerDbContext db, string sql, params object[] parameters) =>
        db.InWriteTransactionAsync(() => db.Database.ExecuteSqlRawAsync(sql, parameters));

    public static Task<int> ExecuteSqlInterpolatedInWriteTransactionAsync(this AnalyzerDbContext db, FormattableString sql) =>
        db.InWriteTransactionAsync(() => db.Database.ExecuteSqlInterpolatedAsync(sql));
}

/// <summary>
/// DEV-FIX-031A: chạy một thao tác ghi như của <b>người dùng khác</b> (luồng logic riêng, không kế thừa dấu "đang giữ cổng" của nơi gọi).
/// Dùng trong test chen ghi khi một giao dịch ghi khác đang mở: thao tác phải chờ (cổng ghi hoặc khóa SQLite) tới khi giao dịch kia kết thúc.
/// </summary>
internal static class OtherUser
{
    public static Task Start(Func<Task> write)
    {
        using (ExecutionContext.SuppressFlow())
            return Task.Run(write);
    }

    /// <summary>Khẳng định <paramref name="task"/> còn bị chặn sau <paramref name="milliseconds"/> ms.</summary>
    public static async Task AssertBlockedAsync(Task task, int milliseconds = 300)
    {
        var winner = await Task.WhenAny(task, Task.Delay(milliseconds));
        Assert.NotSame(task, winner);
    }
}

/// <summary>Kết nối SQLite riêng ngoài EF (mô phỏng tiến trình/công cụ khác): không qua cổng ghi, không qua bộ canh.</summary>
internal static class TestSqlite
{
    /// <summary>Thử lấy khóa ghi (<c>BEGIN IMMEDIATE</c>) rồi rollback ngay; ném <see cref="Microsoft.Data.Sqlite.SqliteException"/> nếu khóa đang bị giữ.</summary>
    public static async Task BeginImmediateAsync(string connectionString)
    {
        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection(connectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await transaction.RollbackAsync();
    }
}
