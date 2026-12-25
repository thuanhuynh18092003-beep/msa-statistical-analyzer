using MSA.Analyzer.Infrastructure.Auditing;

namespace MSA.Analyzer.Web.ViewModels;

/// <summary>
/// TASK-035 (ADR-002 §4.6): cách hiển thị người thực hiện. Dữ liệu trước khi có đăng nhập (cột null) hiển thị
/// "Không xác định (trước khi có đăng nhập)"; không gán người thực hiện giả.
/// </summary>
public static class ActorDisplay
{
    public const string Unknown = "Không xác định (trước khi có đăng nhập)";

    /// <summary>"Tên hiển thị (tên đăng nhập)"; chỉ có một trong hai thì dùng cái có.</summary>
    public static string Label(string? displayName, string? userName)
    {
        var display = displayName?.Trim();
        var name = userName?.Trim();
        if (string.IsNullOrEmpty(display)) return string.IsNullOrEmpty(name) ? Unknown : name;
        return string.IsNullOrEmpty(name) || string.Equals(display, name, StringComparison.Ordinal) ? display : $"{display} ({name})";
    }

    /// <summary>Người thực hiện theo định danh; tra không được (không xảy ra vì tài khoản không bị xóa) thì hiện định danh.</summary>
    public static string Of(string? userId, IReadOnlyDictionary<string, UserLabel> labels) =>
        userId is null ? Unknown
        : labels.TryGetValue(userId, out var label) ? Label(label.DisplayName, label.UserName)
        : $"Tài khoản {userId}";

    /// <summary>Nhãn của sự kiện do hệ thống ghi thật (<see cref="AuditTrail.IsSystemEvent"/>).</summary>
    public const string SystemLabel = "Hệ thống";

    /// <summary>
    /// Người thực hiện của một sự kiện kiểm toán: tên hiển thị hiện tại kèm tên đăng nhập đã chụp lúc ghi. Không có tài khoản: "Hệ thống" chỉ cho
    /// sự kiện hệ thống thật (DEV-FIX-035A); còn lại (vd đăng nhập sai với tên gõ là <c>system</c>) hiện "&lt;tên đã gõ&gt; (không có tài khoản)".
    /// </summary>
    public static string Of(AuditEventRow row) =>
        row.UserId is not null ? Label(row.DisplayName, row.UserName)
        : AuditTrail.IsSystemEvent(row.UserId, row.UserName, row.ClientIp, row.Action) ? SystemLabel
        : $"{row.UserName} (không có tài khoản)";
}

/// <summary>Dữ liệu cho partial <c>_AuditEventTable</c>.</summary>
public sealed record AuditEventTable(IReadOnlyList<AuditEventRow> Rows, bool ShowStudy);
