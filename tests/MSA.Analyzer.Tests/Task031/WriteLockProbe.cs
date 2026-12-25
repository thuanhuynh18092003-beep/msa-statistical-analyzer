using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace MSA.Analyzer.Tests.Task031;

/// <summary>
/// DEV-FIX-035A (BUG-052): đầu dò khóa ghi SQLite <b>không chờ</b>. Thay phép đo thời gian ("ghi chen mất &lt; 500 ms") bằng phép kiểm xác định:
/// tại đúng thời điểm thao tác ghi chen vào, không kết nối nào đang giữ khóa ghi của tệp CSDL. Đầu dò mở kết nối riêng, đặt
/// <c>sqlite3_busy_timeout = 0</c> và gọi thẳng <c>sqlite3_exec("BEGIN IMMEDIATE")</c> (bỏ qua vòng thử lại có hạn giờ của Microsoft.Data.Sqlite):
/// khóa đang bị giữ thì trả <c>SQLITE_BUSY</c> ngay, không phụ thuộc tải máy. Khóa rảnh thì rollback ngay.
/// </summary>
internal static class WriteLockProbe
{
    /// <summary>Mã kết quả của <c>BEGIN IMMEDIATE</c> không chờ: <c>SQLITE_OK</c> (0) nếu khóa ghi rảnh, <c>SQLITE_BUSY</c> (5) nếu bị giữ.</summary>
    public static int TryBeginImmediateNoWait(string connectionString)
    {
        var builder = new SqliteConnectionStringBuilder(connectionString) { Pooling = false };
        using var connection = new SqliteConnection(builder.ToString());
        connection.Open();
        raw.sqlite3_busy_timeout(connection.Handle, 0);
        var rc = raw.sqlite3_exec(connection.Handle, "BEGIN IMMEDIATE");
        if (rc == raw.SQLITE_OK) Assert.Equal(raw.SQLITE_OK, raw.sqlite3_exec(connection.Handle, "ROLLBACK"));
        return rc;
    }

    public static string Describe(int rc) => rc == raw.SQLITE_OK ? "khóa ghi rảnh" : $"khóa ghi đang bị giữ (mã SQLite {rc})";
}
