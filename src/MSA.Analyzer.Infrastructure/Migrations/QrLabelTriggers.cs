namespace MSA.Analyzer.Infrastructure.Migrations;

/// <summary>
/// TASK-044 (ADR-007 §27.3, §28; mẫu <see cref="AnalysisRunTriggers"/> của TASK-041): 15 trigger chỉ thêm cho năm bảng tem QR, tạo trong migration
/// <see cref="MigrationId"/> ngay sau khi tạo bảng (Down gỡ trigger rồi mới xóa bảng). Mỗi bảng có ba trigger, đều <c>RAISE(ABORT)</c>
/// (SQLITE_CONSTRAINT, mã 19, mở rộng 1811) với một thông điệp tiếng Việt cố định, không phụ thuộc PRAGMA <c>recursive_triggers</c>/<c>foreign_keys</c>:
/// <list type="bullet">
/// <item><c>TR_&lt;Bảng&gt;_NoUpdate</c>: <c>BEFORE UPDATE</c> luôn chặn. Cả năm bảng không có cột cập nhật được, nên chặn luôn
/// <c>UPDATE OR REPLACE</c> đổi khóa/rowid và <c>INSERT … ON CONFLICT DO UPDATE</c> (bài học QS-41-2).</item>
/// <item><c>TR_&lt;Bảng&gt;_NoDelete</c>: <c>BEFORE DELETE</c> luôn chặn.</item>
/// <item><c>TR_&lt;Bảng&gt;_NoReplace</c>: <c>BEFORE INSERT</c> khi trùng <c>Id</c>, trùng <c>rowid</c> ghi tường minh (<c>NEW.rowid &lt;&gt; -1</c>,
/// kể cả 0 và số âm), hoặc trùng bất kỳ chỉ mục UNIQUE nào của bảng, mô phỏng đúng collation (BINARY) và điều kiện lọc của chỉ mục. Bước giải
/// quyết xung đột REPLACE xóa dòng cũ mà không chạy trigger DELETE khi <c>recursive_triggers</c> tắt, nên phải chặn trước khi chèn.</item>
/// </list>
/// Ứng dụng chỉ INSERT dòng mới (Id mới). Khi hai giao dịch đua (ví dụ hai lần phê duyệt cùng run), lỗi trigger là mã 19 như lỗi chỉ mục UNIQUE,
/// nên <c>QrApprovalService</c> nhận dạng bằng mã 19 như <c>AnalysisTransactions.IsConstraintViolation</c>. Người có quyền ghi tệp vẫn có thể
/// <c>DROP TRIGGER</c>: giới hạn đã biết (quyền NTFS, ADR-004 §7.3).
/// </summary>
public static class QrLabelTriggers
{
    public const string MigrationId = "20261227060220_AddQrLabels";

    public const string Message = "Hồ sơ tem QR là bản ghi bất biến, chỉ được thêm, không được sửa hoặc xóa.";

    public static readonly string[] Tables = ["QrEligibilityDecisions", "QrApprovalEvents", "Labels", "LabelRevocations", "LabelRenderEvents"];

    public static string NoUpdateName(string table) => $"TR_{table}_NoUpdate";

    public static string NoDeleteName(string table) => $"TR_{table}_NoDelete";

    public static string NoReplaceName(string table) => $"TR_{table}_NoReplace";

    /// <summary>15 trigger mới (3 × 5 bảng).</summary>
    public static readonly string[] NewNames =
        [.. Tables.SelectMany(table => new[] { NoUpdateName(table), NoDeleteName(table), NoReplaceName(table) })];

    /// <summary>
    /// Mọi trigger chỉ thêm/chống ghi đè phải có sau khi migrate tới bản hiện hành: 20 của <see cref="StudyGuardTriggers.AllGuardNames"/> và 15 của
    /// migration này (35). Migration sau này dựng lại bảng (làm mất trigger) thì test đối chiếu danh sách này đỏ.
    /// </summary>
    public static readonly string[] AllGuardNames = [.. StudyGuardTriggers.AllGuardNames, .. NewNames];

    /// <summary>Điều kiện trùng chỉ mục UNIQUE của từng bảng (ngoài <c>Id</c> và rowid), mô phỏng đúng chỉ mục EF tạo trong migration.</summary>
    public static IReadOnlyList<string> UniqueClashes(string table) => table switch
    {
        "QrApprovalEvents" =>
        [
            // IX_QrApprovalEvents_GrrRunId_Sequence: (GrrRunId, Sequence) WHERE "GrrRunId" IS NOT NULL
            "(NEW.\"GrrRunId\" IS NOT NULL AND EXISTS (SELECT 1 FROM \"QrApprovalEvents\" WHERE \"GrrRunId\" = NEW.\"GrrRunId\" AND \"Sequence\" = NEW.\"Sequence\"))",
            // IX_QrApprovalEvents_ArrRunId_Sequence: (ArrRunId, Sequence) WHERE "ArrRunId" IS NOT NULL
            "(NEW.\"ArrRunId\" IS NOT NULL AND EXISTS (SELECT 1 FROM \"QrApprovalEvents\" WHERE \"ArrRunId\" = NEW.\"ArrRunId\" AND \"Sequence\" = NEW.\"Sequence\"))"
        ],
        "Labels" =>
        [
            // IX_Labels_LookupCode
            "EXISTS (SELECT 1 FROM \"Labels\" WHERE \"LookupCode\" = NEW.\"LookupCode\")",
            // IX_Labels_SupersedesLabelId: WHERE "SupersedesLabelId" IS NOT NULL
            "(NEW.\"SupersedesLabelId\" IS NOT NULL AND EXISTS (SELECT 1 FROM \"Labels\" WHERE \"SupersedesLabelId\" = NEW.\"SupersedesLabelId\"))",
            // IX_Labels_ApprovalEventId_Initial: WHERE "SupersedesLabelId" IS NULL
            "(NEW.\"SupersedesLabelId\" IS NULL AND EXISTS (SELECT 1 FROM \"Labels\" WHERE \"ApprovalEventId\" = NEW.\"ApprovalEventId\" AND \"SupersedesLabelId\" IS NULL))"
        ],
        // IX_LabelRevocations_LabelId
        "LabelRevocations" => ["EXISTS (SELECT 1 FROM \"LabelRevocations\" WHERE \"LabelId\" = NEW.\"LabelId\")"],
        "QrEligibilityDecisions" or "LabelRenderEvents" => [],
        _ => throw new ArgumentOutOfRangeException(nameof(table), table, null)
    };

    public static string CreateNoUpdate(string table) =>
        $"CREATE TRIGGER \"{NoUpdateName(table)}\" BEFORE UPDATE ON \"{table}\" BEGIN SELECT RAISE(ABORT, '{Message}'); END;";

    public static string CreateNoDelete(string table) =>
        $"CREATE TRIGGER \"{NoDeleteName(table)}\" BEFORE DELETE ON \"{table}\" BEGIN SELECT RAISE(ABORT, '{Message}'); END;";

    public static string CreateNoReplace(string table) =>
        $"CREATE TRIGGER \"{NoReplaceName(table)}\" BEFORE INSERT ON \"{table}\" " +
        $"WHEN EXISTS (SELECT 1 FROM \"{table}\" WHERE \"Id\" = NEW.\"Id\") " +
        $"OR (NEW.rowid <> -1 AND EXISTS (SELECT 1 FROM \"{table}\" WHERE rowid = NEW.rowid))" +
        string.Concat(UniqueClashes(table).Select(clash => " OR " + clash)) + " " +
        $"BEGIN SELECT RAISE(ABORT, '{Message}'); END;";

    public static IEnumerable<string> Up =>
        Tables.SelectMany(table => new[] { CreateNoUpdate(table), CreateNoDelete(table), CreateNoReplace(table) });

    /// <summary>Chỉ gỡ 15 trigger của migration này (trước khi xóa bảng).</summary>
    public static IEnumerable<string> Down => NewNames.Select(name => $"DROP TRIGGER IF EXISTS \"{name}\";");
}
