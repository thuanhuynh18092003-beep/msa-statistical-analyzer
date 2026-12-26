namespace MSA.Analyzer.Infrastructure.Migrations;

/// <summary>
/// TASK-042 (QS-41-2, QS-41-4 của QC-TASK-041; <c>TASK-027-remaining-plan.md</c> mục TASK-042): chặn ở CSDL các đường làm mất Study và dữ liệu
/// đo mà trigger <c>BEFORE INSERT</c> của TASK-041 chưa phủ. Dùng trong migration <see cref="MigrationId"/> (Up tạo, Down chỉ gỡ ba trigger
/// này). Mọi trigger <c>RAISE(ABORT)</c> (SQLITE_CONSTRAINT, mã 19), chạy trước bước giải quyết xung đột của <c>UPDATE OR REPLACE</c>, không
/// phụ thuộc PRAGMA <c>recursive_triggers</c>/<c>foreign_keys</c> của kết nối:
/// <list type="bullet">
/// <item><see cref="KeyChangeGuardName"/>: <c>BEFORE UPDATE</c> khi <c>Id</c> hoặc <c>rowid</c> đổi. Ứng dụng không bao giờ đổi khóa của
/// Study; <c>UPDATE OR REPLACE … SET Id/rowid = &lt;của Study khác&gt;</c> từng xóa (hoặc thay) Study kia cùng dây chuyền cấu hình và dữ liệu đo.
/// Thông điệp là thông điệp Study của TASK-041 (<see cref="AnalysisRunTriggers.StudyMessage"/>).</item>
/// <item><see cref="CodeClashGuardName"/>: <c>BEFORE UPDATE OF Code</c> khi có Study <b>khác</b> trùng <c>Code</c> (NOCASE như chỉ mục
/// <c>IX_AnalysisStudies_Code</c>) và khóa không đổi (điều kiện loại trừ với <see cref="KeyChangeGuardName"/>, thông điệp không phụ thuộc thứ tự
/// chạy trigger). Thông điệp đúng bằng chữ SQLite của chỉ mục (<see cref="AnalysisRunTriggers.StudiesCodeMessage"/>), nên <c>StudyService</c>
/// (nhận dạng theo chữ <c>UNIQUE</c>) vẫn trả "Mã nghiên cứu này đang được sử dụng." khi đua sửa mã — cùng cách quyết định (1) của TASK-041.
/// <c>UPDATE</c> thường của ứng dụng (đổi tên, đổi mã sang mã chưa dùng, lưu trữ) không bị chặn.</item>
/// <item><see cref="DeleteGuardName"/>: <c>BEFORE DELETE</c> luôn từ chối. Ứng dụng, <c>MSA.Backup</c> và công cụ vận hành không xóa Study
/// (lưu trữ mềm, CLAUDE.md quy tắc 4). Không chặn bảng con (<c>StudyConfigurations</c>, <c>GrrObservations</c>, <c>ArrAssessments</c>,
/// <c>ArrReferences</c>): ứng dụng xóa/ghi lại các dòng này khi lưu worksheet.</item>
/// </list>
/// Không đổi bảng, cột, chỉ mục, khóa ngoại (<c>ON DELETE CASCADE</c> giữ nguyên), dữ liệu; mô hình EF không đổi. Người có quyền ghi tệp vẫn có
/// thể <c>DROP TRIGGER</c>: giới hạn đã biết của cách làm bằng trigger (cần quyền NTFS, ADR-004 §7.3).
/// </summary>
public static class StudyGuardTriggers
{
    public const string MigrationId = "20261226150000_AnalysisStudyDeleteAndKeyGuard";

    public const string DeleteMessage = "Nghiên cứu không được xóa; hãy dùng Lưu trữ trong ứng dụng.";

    public const string KeyChangeGuardName = "TR_AnalysisStudies_NoKeyChange";

    public const string CodeClashGuardName = "TR_AnalysisStudies_NoCodeClash";

    public const string DeleteGuardName = "TR_AnalysisStudies_NoDelete";

    /// <summary>Ba trigger mới của migration.</summary>
    public static readonly string[] NewNames = [KeyChangeGuardName, CodeClashGuardName, DeleteGuardName];

    /// <summary>
    /// Mọi trigger chỉ thêm/chống ghi đè phải có sau khi migrate tới bản hiện hành: 17 của <see cref="AnalysisRunTriggers.AllGuardNames"/>
    /// và 3 của migration này (20). Migration sau này dựng lại bảng (làm mất trigger) thì test đối chiếu danh sách này đỏ.
    /// </summary>
    public static readonly string[] AllGuardNames = [.. AnalysisRunTriggers.AllGuardNames, .. NewNames];

    public static string CreateKeyChangeGuard =>
        $"CREATE TRIGGER \"{KeyChangeGuardName}\" BEFORE UPDATE ON \"AnalysisStudies\" " +
        "WHEN NEW.\"Id\" IS NOT OLD.\"Id\" OR NEW.rowid IS NOT OLD.rowid " +
        $"BEGIN SELECT RAISE(ABORT, '{AnalysisRunTriggers.StudyMessage}'); END;";

    public static string CreateCodeClashGuard =>
        $"CREATE TRIGGER \"{CodeClashGuardName}\" BEFORE UPDATE OF \"Code\" ON \"AnalysisStudies\" " +
        "WHEN NEW.\"Id\" IS OLD.\"Id\" AND NEW.rowid IS OLD.rowid " +
        "AND EXISTS (SELECT 1 FROM \"AnalysisStudies\" WHERE \"Code\" = NEW.\"Code\" COLLATE NOCASE AND \"Id\" IS NOT OLD.\"Id\") " +
        $"BEGIN SELECT RAISE(ABORT, '{AnalysisRunTriggers.StudiesCodeMessage}'); END;";

    public static string CreateDeleteGuard =>
        $"CREATE TRIGGER \"{DeleteGuardName}\" BEFORE DELETE ON \"AnalysisStudies\" BEGIN SELECT RAISE(ABORT, '{DeleteMessage}'); END;";

    public static IEnumerable<string> Up => [CreateKeyChangeGuard, CreateCodeClashGuard, CreateDeleteGuard];

    /// <summary>Chỉ gỡ ba trigger của migration này.</summary>
    public static IEnumerable<string> Down => NewNames.Select(name => $"DROP TRIGGER IF EXISTS \"{name}\";");
}
