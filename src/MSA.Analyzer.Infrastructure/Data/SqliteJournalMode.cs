using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace MSA.Analyzer.Infrastructure.Data;

/// <summary>
/// DEV-FIX-067 (BUG-071, ADR-003 mục 4 "journal_mode | WAL (giữ)"): bảo đảm tệp CSDL ở chế độ WAL khi ứng dụng khởi động.
/// EF Core chỉ đặt WAL khi <b>tạo mới</b> tệp; CSDL có sẵn ở chế độ khác (bản sao bằng <c>VACUUM INTO</c>, tệp từ công cụ ngoài, CSDL cũ) trước đây
/// được migrate và dùng tiếp ở chế độ rollback journal (đọc chặn ghi; giả định của cổng ghi không còn đúng).
/// <list type="bullet">
/// <item>Chỉ đổi chế độ journal (byte phiên bản đọc/ghi trong header tệp); không đổi dữ liệu, lược đồ hay lịch sử migration.</item>
/// <item>Đã là WAL: chỉ đọc <c>PRAGMA journal_mode</c>, không ghi gì, không log.</item>
/// <item>Đổi được: log Information. Không đổi được (CSDL chỉ đọc, tiến trình khác đang giữ khóa…): log Warning, <b>không</b> chặn khởi động
/// (ứng dụng vẫn chạy được ở chế độ cũ như trước).</item>
/// <item>CSDL trong bộ nhớ hoặc không có Data Source: bỏ qua.</item>
/// </list>
/// Dùng kết nối riêng không qua EF (không qua cổng ghi/bộ canh lệnh ghi), không pool; gọi lúc khởi động, sau <c>MigrateAsync</c>, trước khi nhận yêu cầu.
/// </summary>
public static class SqliteJournalMode
{
    /// <summary>Category log (cùng nhóm với cổng ghi).</summary>
    public const string LoggerCategory = "MSA.Analyzer.Infrastructure.Data.SqliteJournalMode";

    /// <summary>Kết quả: chế độ trước, chế độ sau (null nếu bỏ qua hoặc lỗi), đã đổi hay không.</summary>
    public sealed record Outcome(string? Before, string? After, bool Changed);

    public static Outcome EnsureWal(string connectionString, ILogger logger)
    {
        SqliteConnectionStringBuilder builder;
        try { builder = new SqliteConnectionStringBuilder(connectionString); }
        catch (ArgumentException) { return new(null, null, false); }
        var source = builder.DataSource;
        if (string.IsNullOrWhiteSpace(source) || source == ":memory:" || builder.Mode == SqliteOpenMode.Memory)
            return new(null, null, false);
        builder.Pooling = false;
        string? before = null;
        try
        {
            using var connection = new SqliteConnection(builder.ToString());
            connection.Open();
            before = Pragma(connection, "PRAGMA journal_mode");
            if (string.Equals(before, "wal", StringComparison.OrdinalIgnoreCase)) return new(before, before, false);
            var after = Pragma(connection, "PRAGMA journal_mode = WAL");
            if (string.Equals(after, "wal", StringComparison.OrdinalIgnoreCase))
            {
                logger.LogInformation("CSDL {Database} đang ở chế độ journal '{Before}'; đã chuyển sang WAL (ADR-003). Dữ liệu không đổi.", source, before);
                return new(before, after, true);
            }
            logger.LogWarning("CSDL {Database} ở chế độ journal '{Before}' và không chuyển được sang WAL (SQLite trả '{After}'; thường do tệp chỉ đọc). " +
                "Ứng dụng chạy tiếp ở chế độ cũ: đọc có thể chặn ghi. Kiểm quyền Modify trên thư mục CSDL rồi khởi động lại (ADR-003).", source, before, after);
            return new(before, after, false);
        }
        catch (SqliteException e)
        {
            logger.LogWarning("Không kiểm/đặt được chế độ WAL cho CSDL {Database} (chế độ hiện tại '{Before}'; SQLite {Code}: {Error}). " +
                "Ứng dụng chạy tiếp; nếu lỗi do tiến trình khác đang mở CSDL, dừng tiến trình đó rồi khởi động lại (ADR-003).",
                source, before ?? "?", e.SqliteErrorCode, e.Message);
            return new(before, null, false);
        }
    }

    private static string? Pragma(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar() as string;
    }
}
