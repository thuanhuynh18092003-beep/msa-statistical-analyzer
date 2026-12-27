namespace MSA.Analyzer.Core.Auditing;

/// <summary>
/// TASK-035 (ADR-002 §4.6): mã hành động của nhật ký kiểm toán (cột <c>Action</c>, tối đa <see cref="MaxLength"/> ký tự) và tên hiển thị
/// tiếng Việt. Mã là hằng số ổn định (lọc, báo cáo); không đổi mã đã ghi.
/// </summary>
public static class AuditActions
{
    public const int MaxLength = 50;

    public const string StudyCreate = "Study.Create";
    public const string StudyEdit = "Study.Edit";
    public const string StudyDuplicate = "Study.Duplicate";
    public const string StudyArchive = "Study.Archive";
    /// <summary>TASK-039 mục 2 (R2-6): lệnh <c>recompute-study-status --apply</c> tính lại Status/AnalysisOutdated của Study cũ (hệ thống ghi).</summary>
    public const string StudyStatusRecompute = "Study.StatusRecompute";
    public const string WorksheetSave = "Worksheet.Save";
    public const string WorksheetImportConfirm = "Worksheet.ImportConfirm";
    public const string WorksheetExport = "Worksheet.Export";
    public const string AnalysisRun = "Analysis.Run";
    public const string AnalysisReuseRun = "Analysis.ReuseRun";
    public const string ReportExport = "Report.Export";
    public const string ReportDownload = "Report.Download";
    public const string AuthLogin = "Auth.Login";
    public const string AuthLoginFailed = "Auth.LoginFailed";
    public const string AuthLockout = "Auth.Lockout";
    public const string AuthLogout = "Auth.Logout";
    public const string AuthPasswordChange = "Auth.PasswordChange";
    public const string AuthPasswordChangeFailed = "Auth.PasswordChangeFailed";
    public const string UserCreate = "User.Create";
    public const string UserEdit = "User.Edit";
    public const string UserRoleChange = "User.RoleChange";
    public const string UserResetPassword = "User.ResetPassword";
    public const string UserLock = "User.Lock";
    public const string UserReactivate = "User.Reactivate";
    public const string UserUnlock = "User.Unlock";
    public const string AccessDenied = "Access.Denied";
    public const string SystemAuthEnabled = "System.AuthEnabled";
    /// <summary>TASK-044 (SPEC-QR-PRINT v1.1 §7): đề nghị phê duyệt tem QR.</summary>
    public const string QrApprovalRequest = "Qr.ApprovalRequest";
    public const string QrApprovalWithdraw = "Qr.ApprovalWithdraw";
    public const string QrApprove = "Qr.Approve";
    public const string QrReject = "Qr.Reject";
    /// <summary>TASK-046 (SPEC-QR-PRINT v1.1 §3.6, §7): thu hồi phê duyệt, kèm mọi tem của lần phê duyệt đó.</summary>
    public const string QrApprovalRevoke = "Qr.ApprovalRevoke";
    /// <summary>TASK-044: tạo tem (cùng giao dịch với <see cref="QrApprove"/>; in lại ở TASK-046). Mã tem chỉ ghi ở sự kiện này.</summary>
    public const string LabelCreate = "Label.Create";
    /// <summary>TASK-045 (SPEC-QR-PRINT v1.1 §7): mỗi lần mở trang tem hoặc tải PDF tem.</summary>
    public const string LabelRender = "Label.Render";
    /// <summary>TASK-046 (§3.5): in lại, tem mới thay tem cũ (cùng giao dịch với <see cref="LabelCreate"/>).</summary>
    public const string LabelReprint = "Label.Reprint";
    /// <summary>TASK-046 (§3.6): thu hồi một tem.</summary>
    public const string LabelRevoke = "Label.Revoke";

    /// <summary>Mọi mã hành động, theo thứ tự hiển thị trong bộ lọc.</summary>
    public static readonly IReadOnlyList<string> All =
    [
        StudyCreate, StudyEdit, StudyDuplicate, StudyArchive, StudyStatusRecompute, WorksheetSave, WorksheetImportConfirm, WorksheetExport,
        AnalysisRun, AnalysisReuseRun, ReportExport, ReportDownload,
        AuthLogin, AuthLoginFailed, AuthLockout, AuthLogout, AuthPasswordChange, AuthPasswordChangeFailed,
        UserCreate, UserEdit, UserRoleChange, UserResetPassword, UserLock, UserReactivate, UserUnlock,
        AccessDenied, SystemAuthEnabled,
        QrApprovalRequest, QrApprovalWithdraw, QrApprove, QrReject, QrApprovalRevoke, LabelCreate, LabelRender,
        LabelReprint, LabelRevoke
    ];

    public static bool IsKnown(string? action) => action is not null && All.Contains(action, StringComparer.Ordinal);

    /// <summary>
    /// DEV-FIX-035A: hành động mà cột <c>UserName</c> là <b>chuỗi người dùng gõ vào</b> ở trang đăng nhập (có thể không ứng với tài khoản nào,
    /// kể cả chuỗi trùng tên ghi cho hệ thống). Sự kiện của các hành động này không bao giờ là sự kiện do hệ thống ghi.
    /// </summary>
    public static readonly IReadOnlyList<string> TypedUserNameActions = [AuthLogin, AuthLoginFailed, AuthLockout];

    public static bool RecordsTypedUserName(string? action) => action is not null && TypedUserNameActions.Contains(action, StringComparer.Ordinal);

    public static string DisplayName(string action) => action switch
    {
        StudyCreate => "Tạo nghiên cứu",
        StudyEdit => "Sửa nghiên cứu",
        StudyDuplicate => "Nhân bản nghiên cứu",
        StudyArchive => "Lưu trữ nghiên cứu",
        StudyStatusRecompute => "Tính lại trạng thái nghiên cứu (công cụ)",
        WorksheetSave => "Lưu bảng dữ liệu",
        WorksheetImportConfirm => "Xác nhận nhập tệp",
        WorksheetExport => "Xuất bảng dữ liệu / tải mẫu",
        AnalysisRun => "Chạy phân tích",
        AnalysisReuseRun => "Phân tích dùng lại kết quả đã có",
        ReportExport => "Phát hành báo cáo",
        ReportDownload => "Tải lại báo cáo đã phát hành",
        AuthLogin => "Đăng nhập",
        AuthLoginFailed => "Đăng nhập không thành công",
        AuthLockout => "Tài khoản bị tạm khóa",
        AuthLogout => "Đăng xuất",
        AuthPasswordChange => "Đổi mật khẩu",
        AuthPasswordChangeFailed => "Đổi mật khẩu không thành công",
        UserCreate => "Tạo tài khoản",
        UserEdit => "Sửa tài khoản",
        UserRoleChange => "Đổi vai trò tài khoản",
        UserResetPassword => "Đặt lại mật khẩu tạm",
        UserLock => "Vô hiệu hóa tài khoản",
        UserReactivate => "Kích hoạt lại tài khoản",
        UserUnlock => "Mở khóa đăng nhập",
        AccessDenied => "Từ chối truy cập",
        SystemAuthEnabled => "Bật đăng nhập và nhật ký kiểm toán",
        QrApprovalRequest => "Đề nghị phê duyệt tem QR",
        QrApprovalWithdraw => "Rút đề nghị phê duyệt tem QR",
        QrApprove => "Phê duyệt tem QR",
        QrReject => "Từ chối đề nghị tem QR",
        QrApprovalRevoke => "Thu hồi phê duyệt tem QR",
        LabelCreate => "Tạo tem QR",
        LabelRender => "Mở hoặc tải tem QR",
        LabelReprint => "In lại tem QR (tem mới)",
        LabelRevoke => "Thu hồi tem QR",
        _ => action
    };
}

/// <summary>TASK-035 (ADR-002 §4.6): kết quả của sự kiện kiểm toán (cột <c>Outcome</c>).</summary>
public static class AuditOutcomes
{
    public const string Success = "Success";
    public const string Denied = "Denied";
    public const string Failed = "Failed";

    public static readonly IReadOnlyList<string> All = [Success, Denied, Failed];

    public static bool IsKnown(string? outcome) => outcome is Success or Denied or Failed;

    public static string DisplayName(string outcome) => outcome switch
    {
        Success => "Thành công",
        Denied => "Bị từ chối",
        Failed => "Không thành công",
        _ => outcome
    };
}

/// <summary>
/// TASK-035 (ADR-002 §4.4 mục 4, §4.6): nguồn gốc yêu cầu cho sự kiện kiểm toán. Tầng Web hiện thực từ <c>HttpContext</c>
/// (IP máy khách, mã yêu cầu trùng "Mã yêu cầu" trên trang lỗi); Infrastructure nhận qua DI, không đọc <c>HttpContext</c>.
/// </summary>
public interface IAuditRequestContext
{
    /// <summary>IP máy khách (sau proxy cần cấu hình Forwarded Headers, ADR-004). Null khi không có yêu cầu HTTP.</summary>
    string? ClientIp { get; }

    /// <summary>Mã tương quan của yêu cầu. Null khi không có yêu cầu HTTP (lệnh dòng lệnh, công cụ).</summary>
    string? CorrelationId { get; }
}
