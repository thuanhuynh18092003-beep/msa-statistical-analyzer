namespace MSA.Analyzer.Infrastructure.Migrations;

/// <summary>
/// TASK-041 (QS-1, QS-2 của QC-DEV-FIX-053; <c>TASK-027-remaining-plan.md</c> mục TASK-041): bảo vệ chỉ thêm ở CSDL cho run phân tích và
/// chống <c>REPLACE</c> Study. Dùng trong migration <see cref="MigrationId"/> (Up tạo, Down chỉ gỡ trigger của migration này và trả
/// <c>TR_AuditEvents_NoReplace</c> về định nghĩa cũ). Mọi trigger <c>RAISE(ABORT)</c> (SQLITE_CONSTRAINT, mã 19), không phụ thuộc PRAGMA
/// <c>recursive_triggers</c>/<c>foreign_keys</c> của kết nối:
/// <list type="bullet">
/// <item><c>GrrAnalysisRuns</c>, <c>ArrAnalysisRuns</c>: <c>BEFORE UPDATE</c> (mọi dạng, kể cả <c>UPDATE OR REPLACE</c> và
/// <c>INSERT … ON CONFLICT DO UPDATE</c>), <c>BEFORE DELETE</c> (kể cả xóa dây chuyền <c>ON DELETE CASCADE</c> từ Study), và
/// <c>BEFORE INSERT</c> chặn chèn trùng khóa của dòng đã có — <c>Id</c>, <c>rowid</c> ghi tường minh, chỉ mục UNIQUE
/// <c>(StudyId, SnapshotToken, AlgorithmVersion)</c>. Bước giải quyết xung đột REPLACE xóa dòng cũ mà không chạy trigger DELETE khi
/// <c>recursive_triggers</c> tắt (mặc định), nên phải chặn trước khi chèn. Ứng dụng chỉ INSERT run (Id mới); khi hai phân tích cùng snapshot,
/// lỗi trigger cũng là mã 19 như lỗi chỉ mục UNIQUE trước đây nên <c>AnalysisTransactions.WriteRunAsync</c> vẫn trả run đã có.</item>
/// <item><c>AnalysisStudies</c>: chỉ <c>BEFORE INSERT</c> (ứng dụng sửa Study bằng UPDATE, lưu trữ mềm). Từ TASK-042, UPDATE đổi Id/rowid/Code trùng
/// và DELETE Study do <see cref="StudyGuardTriggers"/> chặn (migration riêng).
/// <see cref="StudiesInsertGuardName"/> chặn chèn trùng <c>Id</c> hoặc <c>rowid</c> ghi tường minh (REPLACE cùng Id xóa dây chuyền run và dữ
/// liệu đo). <see cref="StudiesCodeGuardName"/> chặn chèn trùng <c>Code</c> (collation NOCASE như chỉ mục <c>IX_AnalysisStudies_Code</c>) của
/// một Study <b>khác Id</b> — REPLACE khác Id trùng Code cũng xóa Study cũ. Thông điệp của trigger này đúng bằng thông điệp SQLite của chỉ mục
/// UNIQUE (<see cref="StudiesCodeMessage"/>), nên <c>StudyService</c> (nhận dạng theo chữ <c>UNIQUE</c>) vẫn trả "Mã nghiên cứu này đang được
/// sử dụng." như cũ khi hai yêu cầu tạo cùng mã.</item>
/// <item>QS-2: <c>TR_AuditEvents_NoReplace</c> dựng lại với điều kiện rowid <c>&lt;&gt; -1</c> (như DEV-FIX-053), để REPLACE theo rowid 0
/// hoặc âm của dòng do công cụ ngoài ghi cũng bị chặn.</item>
/// </list>
/// Không đổi bảng, cột, chỉ mục, khóa ngoại (<c>ON DELETE CASCADE</c> giữ nguyên), dữ liệu; mô hình EF không đổi. Người có quyền ghi tệp vẫn có
/// thể <c>DROP TRIGGER</c>: giới hạn đã biết của cách làm bằng trigger (cần quyền NTFS, ADR-004 §7.3).
/// </summary>
public static class AnalysisRunTriggers
{
    public const string MigrationId = "20261226090000_AnalysisRunAppendOnlyGuard";

    public const string RunMessage = "Lần chạy phân tích là bản ghi bất biến, chỉ được thêm, không được sửa hoặc xóa.";

    public const string StudyMessage = "Nghiên cứu đã có không được chèn đè (REPLACE, INSERT OR REPLACE, UPSERT); hãy sửa bằng ứng dụng.";

    /// <summary>Đúng thông điệp SQLite của chỉ mục UNIQUE <c>IX_AnalysisStudies_Code</c> (giữ hành vi của <c>StudyService</c>).</summary>
    public const string StudiesCodeMessage = "UNIQUE constraint failed: AnalysisStudies.Code";

    public static readonly string[] RunTables = ["GrrAnalysisRuns", "ArrAnalysisRuns"];

    public static string NoUpdateName(string table) => $"TR_{table}_NoUpdate";

    public static string NoDeleteName(string table) => $"TR_{table}_NoDelete";

    public static string NoReplaceName(string table) => $"TR_{table}_NoReplace";

    public const string StudiesInsertGuardName = "TR_AnalysisStudies_NoReplace";

    public const string StudiesCodeGuardName = "TR_AnalysisStudies_NoReplaceCode";

    /// <summary>Sáu trigger của hai bảng run.</summary>
    public static readonly string[] RunNames =
        [.. RunTables.SelectMany(table => new[] { NoUpdateName(table), NoDeleteName(table), NoReplaceName(table) })];

    public static readonly string[] StudyNames = [StudiesInsertGuardName, StudiesCodeGuardName];

    /// <summary>Tám trigger mới của migration (không gồm <c>TR_AuditEvents_NoReplace</c> dựng lại).</summary>
    public static readonly string[] NewNames = [.. RunNames, .. StudyNames];

    /// <summary>
    /// Mọi trigger chỉ thêm/chống ghi đè có sau khi migrate tới migration TASK-041 (AuditEvents 3, phiên bản báo cáo 6, run 6, Study 2).
    /// Từ TASK-042 tập của bản hiện hành là <see cref="StudyGuardTriggers.AllGuardNames"/> (thêm 3, tổng 20).
    /// </summary>
    public static readonly string[] AllGuardNames = [.. AuditTriggers.AllNames, .. ReportVersionTriggers.AllNames, .. NewNames];

    /// <summary>"Trùng rowid ghi tường minh": rowid không ghi (hoặc ghi NULL) thì <c>NEW.rowid</c> = -1 trong trigger BEFORE INSERT.</summary>
    private static string ExplicitRowidClash(string table) => $"(NEW.rowid <> -1 AND EXISTS (SELECT 1 FROM \"{table}\" WHERE rowid = NEW.rowid))";

    public static string CreateRunNoUpdate(string table) =>
        $"CREATE TRIGGER \"{NoUpdateName(table)}\" BEFORE UPDATE ON \"{table}\" BEGIN SELECT RAISE(ABORT, '{RunMessage}'); END;";

    public static string CreateRunNoDelete(string table) =>
        $"CREATE TRIGGER \"{NoDeleteName(table)}\" BEFORE DELETE ON \"{table}\" BEGIN SELECT RAISE(ABORT, '{RunMessage}'); END;";

    /// <summary>Chèn trùng khóa chính <c>Id</c>, <c>rowid</c> tường minh, hoặc chỉ mục UNIQUE <c>(StudyId, SnapshotToken, AlgorithmVersion)</c> (BINARY).</summary>
    public static string CreateRunNoReplace(string table) =>
        $"CREATE TRIGGER \"{NoReplaceName(table)}\" BEFORE INSERT ON \"{table}\" " +
        $"WHEN EXISTS (SELECT 1 FROM \"{table}\" WHERE \"Id\" = NEW.\"Id\") " +
        "OR " + ExplicitRowidClash(table) + " " +
        $"OR EXISTS (SELECT 1 FROM \"{table}\" WHERE \"StudyId\" = NEW.\"StudyId\" AND \"SnapshotToken\" = NEW.\"SnapshotToken\" " +
        "AND \"AlgorithmVersion\" = NEW.\"AlgorithmVersion\") " +
        $"BEGIN SELECT RAISE(ABORT, '{RunMessage}'); END;";

    /// <summary><c>AnalysisStudies</c>: chèn trùng khóa chính <c>Id</c> hoặc <c>rowid</c> ghi tường minh.</summary>
    public static string CreateStudiesInsertGuard =>
        $"CREATE TRIGGER \"{StudiesInsertGuardName}\" BEFORE INSERT ON \"AnalysisStudies\" " +
        "WHEN EXISTS (SELECT 1 FROM \"AnalysisStudies\" WHERE \"Id\" = NEW.\"Id\") " +
        "OR " + ExplicitRowidClash("AnalysisStudies") + " " +
        $"BEGIN SELECT RAISE(ABORT, '{StudyMessage}'); END;";

    /// <summary>
    /// <c>AnalysisStudies</c>: chèn trùng <c>Code</c> (NOCASE, như chỉ mục) của Study khác Id. Trùng cả Id thì <see cref="StudiesInsertGuardName"/>
    /// bắt (điều kiện loại trừ nhau, thông điệp không phụ thuộc thứ tự chạy trigger).
    /// </summary>
    public static string CreateStudiesCodeGuard =>
        $"CREATE TRIGGER \"{StudiesCodeGuardName}\" BEFORE INSERT ON \"AnalysisStudies\" " +
        "WHEN EXISTS (SELECT 1 FROM \"AnalysisStudies\" WHERE \"Code\" = NEW.\"Code\" COLLATE NOCASE AND \"Id\" IS NOT NEW.\"Id\") " +
        $"BEGIN SELECT RAISE(ABORT, '{StudiesCodeMessage}'); END;";

    /// <summary>QS-2: <c>TR_AuditEvents_NoReplace</c> với điều kiện rowid <c>&lt;&gt; -1</c>.</summary>
    public static string CreateAuditInsertGuardV2 =>
        $"CREATE TRIGGER \"{AuditTriggers.InsertGuardName}\" BEFORE INSERT ON \"AuditEvents\" " +
        "WHEN EXISTS (SELECT 1 FROM \"AuditEvents\" WHERE \"Id\" = NEW.\"Id\") " +
        "OR " + ExplicitRowidClash("AuditEvents") + " " +
        $"BEGIN SELECT RAISE(ABORT, '{AuditTriggers.Message}'); END;";

    public static IEnumerable<string> Up =>
    [
        .. RunTables.SelectMany(table => new[] { CreateRunNoUpdate(table), CreateRunNoDelete(table), CreateRunNoReplace(table) }),
        CreateStudiesInsertGuard,
        CreateStudiesCodeGuard,
        AuditTriggers.DropInsertGuard,
        CreateAuditInsertGuardV2
    ];

    /// <summary>Chỉ gỡ tám trigger mới và trả <c>TR_AuditEvents_NoReplace</c> về định nghĩa của <c>AuditEventsInsertGuard</c>.</summary>
    public static IEnumerable<string> Down =>
    [
        .. NewNames.Select(name => $"DROP TRIGGER IF EXISTS \"{name}\";"),
        AuditTriggers.DropInsertGuard,
        AuditTriggers.CreateInsertGuard
    ];
}
