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

    /// <summary>Người thực hiện của một sự kiện kiểm toán: tên hiển thị hiện tại kèm tên đăng nhập đã chụp lúc ghi.</summary>
    public static string Of(AuditEventRow row) =>
        row.UserId is null ? (row.UserName == AuditTrail.SystemUserName ? "Hệ thống" : $"{row.UserName} (không có tài khoản)")
        : Label(row.DisplayName, row.UserName);
}

/// <summary>Dữ liệu cho partial <c>_AuditEventTable</c>.</summary>
public sealed record AuditEventTable(IReadOnlyList<AuditEventRow> Rows, bool ShowStudy);
