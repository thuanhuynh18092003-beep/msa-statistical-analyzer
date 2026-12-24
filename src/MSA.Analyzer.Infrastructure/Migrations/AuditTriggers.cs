namespace MSA.Analyzer.Infrastructure.Migrations;

/// <summary>
/// TASK-035 (ADR-002 §4.6 quy tắc 2): trigger SQLite giữ bảng <c>AuditEvents</c> ở chế độ chỉ thêm (UPDATE/DELETE → <c>RAISE(ABORT)</c>),
/// và sự kiện hệ thống <c>System.AuthEnabled</c> đánh dấu mốc từ đó dữ liệu có người thực hiện. Dùng trong migration <c>AddAuditTrail</c>.
/// </summary>
public static class AuditTriggers
{
    public const string Message = "Nhật ký kiểm toán chỉ được thêm, không được sửa hoặc xóa.";

    public static readonly string[] Names = ["TR_AuditEvents_NoUpdate", "TR_AuditEvents_NoDelete"];

    /// <summary>Id cố định của sự kiện <c>System.AuthEnabled</c> (mỗi CSDL đúng một dòng, do migration ghi).</summary>
    public static readonly Guid AuthEnabledEventId = new("5a1d0c35-7e2b-4c8f-9d35-000000000035");

    public const string MigrationId = "20261224233123_AddAuditTrail";

    public static IEnumerable<string> Create =>
    [
        $"CREATE TRIGGER \"{Names[0]}\" BEFORE UPDATE ON \"AuditEvents\" BEGIN SELECT RAISE(ABORT, '{Message}'); END;",
        $"CREATE TRIGGER \"{Names[1]}\" BEFORE DELETE ON \"AuditEvents\" BEGIN SELECT RAISE(ABORT, '{Message}'); END;"
    ];

    /// <summary>
    /// Sự kiện mốc: thời điểm là lúc migration chạy (UTC, cùng định dạng văn bản EF Core dùng cho <c>DateTime</c> trên SQLite),
    /// <c>UserId</c> null, tên <c>system</c>. Guid ghi dạng chữ hoa như EF Core.
    /// </summary>
    public static string InsertAuthEnabled =>
        "INSERT INTO \"AuditEvents\" (\"Id\", \"OccurredAtUtc\", \"UserId\", \"UserName\", \"Action\", \"Outcome\", \"StudyId\", \"RunId\", " +
        "\"DatasetVersion\", \"Details\", \"ClientIp\", \"CorrelationId\") VALUES (" +
        $"'{AuthEnabledEventId.ToString().ToUpperInvariant()}', strftime('%Y-%m-%d %H:%M:%f', 'now'), NULL, 'system', 'System.AuthEnabled', " +
        $"'Success', NULL, NULL, NULL, '{{\"migration\":\"{MigrationId}\"}}', NULL, 'migration');";

    public static IEnumerable<string> Drop => Names.Select(name => $"DROP TRIGGER IF EXISTS \"{name}\";");
}
