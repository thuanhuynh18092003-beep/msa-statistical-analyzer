namespace MSA.Analyzer.Infrastructure.Migrations;

/// <summary>
/// TASK-035 (ADR-002 §4.6 quy tắc 2): trigger SQLite giữ bảng <c>AuditEvents</c> ở chế độ chỉ thêm, và sự kiện hệ thống
/// <c>System.AuthEnabled</c> đánh dấu mốc từ đó dữ liệu có người thực hiện. Các dạng DML bị chặn (đều <c>RAISE(ABORT)</c> với
/// <see cref="Message"/>, không phụ thuộc PRAGMA của kết nối):
/// <list type="bullet">
/// <item><c>UPDATE</c> mọi dạng (kể cả <c>UPDATE OR REPLACE</c>, <c>INSERT … ON CONFLICT DO UPDATE</c>): <c>TR_AuditEvents_NoUpdate</c>
/// (migration <c>AddAuditTrail</c>).</item>
/// <item><c>DELETE</c>: <c>TR_AuditEvents_NoDelete</c> (migration <c>AddAuditTrail</c>).</item>
/// <item>DEV-FIX-035A (BUG-051): <c>REPLACE INTO</c>, <c>INSERT OR REPLACE</c> và mọi <c>INSERT</c> trùng khóa của một dòng đã có — trùng
/// <c>Id</c> (khóa chính, ràng buộc UNIQUE duy nhất của bảng) hoặc trùng <c>rowid</c> ghi tường minh. Bước giải quyết xung đột REPLACE
/// xóa dòng cũ mà không chạy trigger DELETE khi <c>recursive_triggers</c> tắt (mặc định), nên phải chặn trước khi chèn:
/// <see cref="InsertGuardName"/> (<c>BEFORE INSERT</c>, migration <c>AuditEventsInsertGuard</c>). Trigger <c>BEFORE INSERT</c> chạy trước
/// bước kiểm ràng buộc/giải quyết xung đột, nên dòng cũ không bị đụng tới. INSERT dòng mới (Id mới, rowid tự cấp) vẫn được.</item>
/// </list>
/// Người có quyền ghi tệp vẫn có thể <c>DROP TRIGGER</c>: giới hạn đã biết của cách làm bằng trigger.
/// </summary>
public static class AuditTriggers
{
    public const string Message = "Nhật ký kiểm toán chỉ được thêm, không được sửa hoặc xóa.";

    /// <summary>Trigger của migration <c>AddAuditTrail</c> (giữ nguyên; Up/Down của migration đó dùng đúng danh sách này).</summary>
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

    // ---------- DEV-FIX-035A (BUG-051): chặn REPLACE / INSERT OR REPLACE ghi đè sự kiện đã có ----------

    public const string InsertGuardName = "TR_AuditEvents_NoReplace";

    public const string InsertGuardMigrationId = "20261225103000_AuditEventsInsertGuard";

    /// <summary>Mọi trigger chỉ thêm của bảng từ DEV-FIX-035A.</summary>
    public static readonly string[] AllNames = [.. Names, InsertGuardName];

    /// <summary>
    /// Chặn chèn khi đã có dòng cùng <c>Id</c>, hoặc cùng <c>rowid</c> ghi tường minh (<c>REPLACE INTO AuditEvents(rowid, …)</c>).
    /// Khi rowid không ghi tường minh (mọi INSERT của ứng dụng), SQLite đặt <c>NEW.rowid</c> = -1 trong trigger BEFORE INSERT;
    /// điều kiện <c>NEW.rowid &gt; 0</c> loại trường hợp này (rowid tự cấp luôn dương).
    /// </summary>
    public static string CreateInsertGuard =>
        $"CREATE TRIGGER \"{InsertGuardName}\" BEFORE INSERT ON \"AuditEvents\" " +
        "WHEN EXISTS (SELECT 1 FROM \"AuditEvents\" WHERE \"Id\" = NEW.\"Id\") " +
        "OR (NEW.rowid > 0 AND EXISTS (SELECT 1 FROM \"AuditEvents\" WHERE rowid = NEW.rowid)) " +
        $"BEGIN SELECT RAISE(ABORT, '{Message}'); END;";

    public static string DropInsertGuard => $"DROP TRIGGER IF EXISTS \"{InsertGuardName}\";";
}
