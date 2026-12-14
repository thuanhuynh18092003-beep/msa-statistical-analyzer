namespace MSA.Analyzer.Infrastructure.Migrations;

/// <summary>
/// TASK-026 §8: trigger SQLite giữ bảng phiên bản báo cáo ở chế độ chỉ thêm. Dùng trong migration
/// <c>AddReportVersionHistory</c> (Up tạo, Down xóa trước khi xóa bảng/cột).
/// </summary>
public static class ReportVersionTriggers
{
    public const string Message = "Phiên bản báo cáo đã phát hành chỉ được thêm, không được sửa hoặc xóa.";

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
}
