namespace MSA.Analyzer.Core.Security;

/// <summary>
/// TASK-034 (ADR-002 §4.3): mã quyền. Ánh xạ vai trò → quyền cố định trong mã (<see cref="RolePermissions"/>), có test, theo Git.
/// </summary>
public static class Permissions
{
    public const string StudyRead = "study.read";
    public const string StudyCreate = "study.create";
    public const string StudyEdit = "study.edit";
    public const string StudyArchive = "study.archive";
    public const string WorksheetEdit = "worksheet.edit";
    public const string WorksheetImport = "worksheet.import";
    public const string WorksheetExport = "worksheet.export";
    public const string AnalysisRun = "analysis.run";
    public const string ReportExport = "report.export";
    /// <summary>TASK-044 (bốn mắt, PO-A6): phê duyệt hoặc từ chối đề nghị tạo tem QR. Chỉ Approver. Handler: trang Kết quả GR&amp;R.</summary>
    public const string ResultApprove = "result.approve";
    /// <summary>TASK-045, TASK-046 (ADR-007): mở, tải PDF và in lại tem QR. Handler: trang tem <c>/Labels/{id}</c> và trang Kết quả GR&amp;R.</summary>
    public const string QrPrint = "qr.print";
    /// <summary>TASK-043 (SPEC-QR-PRINT v1.1 §2, PO-QR-23): thu hồi tem, thu hồi phê duyệt. Chỉ Approver. Handler: trang Kết quả GR&amp;R (TASK-046).</summary>
    public const string QrRevoke = "qr.revoke";
    public const string UserManage = "user.manage";
    /// <summary>Xem nhật ký kiểm toán: trang <c>/Audit</c> và thẻ Lịch sử thao tác của Study (TASK-035).</summary>
    public const string AuditRead = "audit.read";

    /// <summary>
    /// Giả-quyền: mọi người dùng đã đăng nhập (đăng xuất, đổi mật khẩu). Không gán cho vai trò; bộ lọc chỉ kiểm đã xác thực.
    /// </summary>
    public const string SignedIn = "auth.signed-in";

    /// <summary>
    /// Giả-quyền: trang ẩn danh (đăng nhập, trang lỗi). Chỉ hợp lệ trên trang có <c>[AllowAnonymous]</c> nằm trong danh sách cho phép
    /// của test quét handler.
    /// </summary>
    public const string Anonymous = "auth.anonymous";

    /// <summary>Mọi quyền nghiệp vụ/quản trị thật (không gồm giả-quyền).</summary>
    public static readonly IReadOnlyList<string> All =
    [
        StudyRead, StudyCreate, StudyEdit, StudyArchive, WorksheetEdit, WorksheetImport, WorksheetExport, AnalysisRun,
        ReportExport, ResultApprove, QrPrint, QrRevoke, UserManage, AuditRead
    ];

    public static bool IsPseudo(string permission) => permission is SignedIn or Anonymous;
}

/// <summary>TASK-034 (ADR-002 §4.2): mã vai trò và tên hiển thị tiếng Việt.</summary>
public static class Roles
{
    public const string Admin = "Admin";
    public const string MsaEngineer = "MsaEngineer";
    public const string DataEntry = "DataEntry";
    public const string Approver = "Approver";
    public const string Viewer = "Viewer";

    public static readonly IReadOnlyList<string> All = [Admin, MsaEngineer, DataEntry, Approver, Viewer];

    public static string DisplayName(string role) => role switch
    {
        Admin => "Quản trị",
        MsaEngineer => "Kỹ sư MSA",
        DataEntry => "Nhập liệu",
        Approver => "Người phê duyệt",
        Viewer => "Người xem",
        _ => role
    };

    public static string Description(string role) => role switch
    {
        Admin => "Quản lý tài khoản, vai trò, mở khóa. Không tự có quyền nghiệp vụ MSA.",
        MsaEngineer => "Tạo/sửa/nhân bản/lưu trữ nghiên cứu, nhập dữ liệu, chạy phân tích, xuất báo cáo; đề nghị phê duyệt tem QR, in và in lại tem.",
        DataEntry => "Nhập/lưu Worksheet và nhập tệp cho nghiên cứu đang mở; xem.",
        Approver => "Xem, xuất báo cáo, xem nhật ký; phê duyệt kết quả để tạo tem QR, in, in lại và thu hồi tem.",
        Viewer => "Chỉ xem và in từ trang xem trước.",
        _ => ""
    };

    public static bool IsKnown(string role) => All.Contains(role, StringComparer.Ordinal);
}

/// <summary>
/// TASK-034 (ADR-002 §4.3): ma trận vai trò → quyền. Một người nhiều vai trò thì quyền là hợp của các vai trò.
/// PO-A3: <see cref="Roles.Viewer"/> không có <see cref="Permissions.ReportExport"/>. Admin không tự có quyền nghiệp vụ (tách nhiệm).
/// </summary>
public static class RolePermissions
{
    private static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> Map = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
    {
        [Roles.Admin] = new HashSet<string> { Permissions.StudyRead, Permissions.UserManage, Permissions.AuditRead },
        [Roles.MsaEngineer] = new HashSet<string>
        {
            Permissions.StudyRead, Permissions.StudyCreate, Permissions.StudyEdit, Permissions.StudyArchive, Permissions.WorksheetEdit,
            Permissions.WorksheetImport, Permissions.WorksheetExport, Permissions.AnalysisRun, Permissions.ReportExport, Permissions.QrPrint
        },
        [Roles.DataEntry] = new HashSet<string>
        {
            Permissions.StudyRead, Permissions.WorksheetEdit, Permissions.WorksheetImport, Permissions.WorksheetExport
        },
        [Roles.Approver] = new HashSet<string>
        {
            Permissions.StudyRead, Permissions.WorksheetExport, Permissions.ReportExport, Permissions.ResultApprove, Permissions.QrPrint,
            Permissions.QrRevoke, Permissions.AuditRead
        },
        [Roles.Viewer] = new HashSet<string> { Permissions.StudyRead }
    };

    /// <summary>Quyền của một vai trò (vai trò lạ: rỗng).</summary>
    public static IReadOnlySet<string> Of(string role) => Map.TryGetValue(role, out var set) ? set : new HashSet<string>();

    /// <summary>Hợp quyền của các vai trò có quyền <paramref name="permission"/> thật (giả-quyền luôn trả false ở đây).</summary>
    public static bool Grants(IEnumerable<string> roles, string permission) => roles.Any(role => Of(role).Contains(permission));

    /// <summary>Các vai trò có quyền này.</summary>
    public static IReadOnlyList<string> RolesWith(string permission) => Roles.All.Where(role => Of(role).Contains(permission)).ToArray();
}
