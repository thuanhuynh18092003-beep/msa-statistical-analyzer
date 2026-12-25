namespace MSA.Analyzer.Infrastructure.Migrations;

/// <summary>
/// TASK-026 §8: trigger SQLite giữ bảng phiên bản báo cáo ở chế độ chỉ thêm. Dùng trong migration
/// <c>AddReportVersionHistory</c> (Up tạo, Down xóa trước khi xóa bảng/cột). Các dạng DML bị chặn (đều <c>RAISE(ABORT)</c> với
/// <see cref="Message"/>, không phụ thuộc PRAGMA <c>recursive_triggers</c>/<c>foreign_keys</c> của kết nối):
/// <list type="bullet">
/// <item><c>UPDATE</c> mọi dạng (kể cả <c>UPDATE OR REPLACE</c>, <c>INSERT … ON CONFLICT DO UPDATE</c>) và <c>DELETE</c>: <see cref="Names"/>
/// (migration <c>AddReportVersionHistory</c>).</item>
/// <item>DEV-FIX-053 (BUG-053): <c>REPLACE INTO</c>, <c>INSERT OR REPLACE</c> và mọi <c>INSERT</c> trùng khóa của một dòng đã có. Bước
/// giải quyết xung đột REPLACE xóa dòng cũ mà không chạy trigger DELETE khi <c>recursive_triggers</c> tắt (mặc định), nên phải chặn trước khi
/// chèn: <see cref="InsertGuardNames"/> (<c>BEFORE INSERT</c>, migration <c>ReportVersionInsertGuard</c>). Trigger <c>BEFORE INSERT</c> chạy
/// trước bước kiểm ràng buộc/giải quyết xung đột, nên dòng cũ không bị đụng tới.</item>
/// </list>
/// Người có quyền ghi tệp vẫn có thể <c>DROP TRIGGER</c>: giới hạn đã biết của cách làm bằng trigger (TASK-026 §174).
/// </summary>
public static class ReportVersionTriggers
{
    public const string Message = "Phiên bản báo cáo đã phát hành chỉ được thêm, không được sửa hoặc xóa.";

    /// <summary>Trigger của migration <c>AddReportVersionHistory</c> (giữ nguyên; Up/Down của migration đó dùng đúng danh sách này).</summary>
    public static readonly string[] Names =
    [
        "TR_ReportRecords_NoUpdate", "TR_ReportRecords_NoDelete",
        "TR_ReportRecordContents_NoUpdate", "TR_ReportRecordContents_NoDelete"
    ];

    public static IEnumerable<string> Create =>
        from table in new[] { "ReportRecords", "ReportRecordContents" }
        from operation in new[] { "UPDATE", "DELETE" }
        select $"CREATE TRIGGER \"TR_{table}_No{(operation == "UPDATE" ? "Update" : "Delete")}\" BEFORE {operation} ON \"{table}\" " +
               $"BEGIN SELECT RAISE(ABORT, '{Message}'); END;";

    public static IEnumerable<string> Drop => Names.Select(name => $"DROP TRIGGER IF EXISTS \"{name}\";");

    // ---------- DEV-FIX-053 (BUG-053): chặn REPLACE / INSERT OR REPLACE ghi đè hoặc xóa phiên bản đã phát hành ----------

    public const string MigrationId = "20261214142632_AddReportVersionHistory";

    public const string InsertGuardMigrationId = "20261225150000_ReportVersionInsertGuard";

    public const string RecordsInsertGuardName = "TR_ReportRecords_NoReplace";

    public const string ContentsInsertGuardName = "TR_ReportRecordContents_NoReplace";

    public static readonly string[] InsertGuardNames = [RecordsInsertGuardName, ContentsInsertGuardName];

    /// <summary>Mọi trigger chỉ thêm của hai bảng phiên bản báo cáo từ DEV-FIX-053.</summary>
    public static readonly string[] AllNames = [.. Names, .. InsertGuardNames];

    /// <summary>
    /// Điều kiện "trùng rowid ghi tường minh". Khi rowid không ghi tường minh (mọi INSERT của ứng dụng) hoặc ghi NULL, SQLite đặt
    /// <c>NEW.rowid</c> = -1 trong trigger BEFORE INSERT; rowid ghi tường minh đã được đổi sang số nguyên (affinity) trước khi trigger chạy.
    /// Loại đúng giá trị -1 (không phải mọi giá trị ≤ 0) để vẫn chặn REPLACE theo rowid 0 hoặc âm của dòng do công cụ ngoài ghi.
    /// </summary>
    private const string ExplicitRowidClash = "(NEW.rowid <> -1 AND EXISTS (SELECT 1 FROM \"{0}\" WHERE rowid = NEW.rowid))";

    /// <summary>
    /// <c>ReportRecords</c>: chặn chèn khi trùng một trong các khóa có thể kích hoạt REPLACE — khóa chính <c>Id</c>; <c>rowid</c> ghi tường
    /// minh; chỉ mục UNIQUE có lọc <c>IX_ReportRecords_ReportCode</c> (chỉ khi <c>ReportCode</c> khác NULL, đúng điều kiện lọc của chỉ mục);
    /// chỉ mục UNIQUE <c>IX_ReportRecords_StudyId_ReportVersion</c>. So sánh dùng collation BINARY của cột, cùng quy tắc với chỉ mục.
    /// Phát hành của ứng dụng không bị ảnh hưởng: số phiên bản và mã báo cáo đã được kiểm trong giao dịch ghi; khi tiến trình khác ghi trước
    /// (đua), lỗi trigger cũng là SQLITE_CONSTRAINT (19) như lỗi chỉ mục UNIQUE trước đây nên service vẫn thử lại / trả 409 như cũ.
    /// </summary>
    public static string CreateRecordsInsertGuard =>
        $"CREATE TRIGGER \"{RecordsInsertGuardName}\" BEFORE INSERT ON \"ReportRecords\" " +
        "WHEN EXISTS (SELECT 1 FROM \"ReportRecords\" WHERE \"Id\" = NEW.\"Id\") " +
        "OR " + string.Format(System.Globalization.CultureInfo.InvariantCulture, ExplicitRowidClash, "ReportRecords") + " " +
        "OR (NEW.\"ReportCode\" IS NOT NULL AND EXISTS (SELECT 1 FROM \"ReportRecords\" WHERE \"ReportCode\" IS NOT NULL AND \"ReportCode\" = NEW.\"ReportCode\")) " +
        "OR EXISTS (SELECT 1 FROM \"ReportRecords\" WHERE \"StudyId\" = NEW.\"StudyId\" AND \"ReportVersion\" = NEW.\"ReportVersion\") " +
        $"BEGIN SELECT RAISE(ABORT, '{Message}'); END;";

    /// <summary><c>ReportRecordContents</c>: chặn chèn khi trùng khóa chính <c>ReportRecordId</c> hoặc <c>rowid</c> ghi tường minh.</summary>
    public static string CreateContentsInsertGuard =>
        $"CREATE TRIGGER \"{ContentsInsertGuardName}\" BEFORE INSERT ON \"ReportRecordContents\" " +
        "WHEN EXISTS (SELECT 1 FROM \"ReportRecordContents\" WHERE \"ReportRecordId\" = NEW.\"ReportRecordId\") " +
        "OR " + string.Format(System.Globalization.CultureInfo.InvariantCulture, ExplicitRowidClash, "ReportRecordContents") + " " +
        $"BEGIN SELECT RAISE(ABORT, '{Message}'); END;";

    public static IEnumerable<string> CreateInsertGuards => [CreateRecordsInsertGuard, CreateContentsInsertGuard];

    public static IEnumerable<string> DropInsertGuards => InsertGuardNames.Select(name => $"DROP TRIGGER IF EXISTS \"{name}\";");
}
