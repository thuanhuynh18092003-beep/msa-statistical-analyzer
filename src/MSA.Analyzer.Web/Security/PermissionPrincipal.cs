using System.Security.Claims;
using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Infrastructure.Identity;

namespace MSA.Analyzer.Web.Security;

/// <summary>TASK-034: kiểm quyền của người dùng theo ma trận cố định <see cref="RolePermissions"/> (ADR-002 §4.3).</summary>
public static class PermissionPrincipal
{
    public static bool IsSignedIn(this ClaimsPrincipal user) => user.Identity?.IsAuthenticated == true;

    public static IEnumerable<string> RoleCodes(this ClaimsPrincipal user) =>
        user.IsSignedIn() ? user.FindAll(ClaimTypes.Role).Select(c => c.Value) : [];

    /// <summary>Người dùng có quyền này không (giả-quyền: <see cref="Permissions.Anonymous"/> luôn có, <see cref="Permissions.SignedIn"/> khi đã đăng nhập).</summary>
    public static bool HasPermission(this ClaimsPrincipal user, string permission) => permission switch
    {
        Permissions.Anonymous => true,
        Permissions.SignedIn => user.IsSignedIn(),
        _ => user.IsSignedIn() && RolePermissions.Grants(user.RoleCodes(), permission)
    };

    /// <summary>Có ít nhất một trong các quyền.</summary>
    public static bool HasAnyPermission(this ClaimsPrincipal user, IEnumerable<string> permissions) => permissions.Any(user.HasPermission);

    public static bool MustChangePassword(this ClaimsPrincipal user) =>
        user.IsSignedIn() && user.HasClaim(AnalyzerClaimTypes.MustChangePassword, "true");

    public static string DisplayName(this ClaimsPrincipal user) =>
        user.FindFirstValue(AnalyzerClaimTypes.DisplayName) is { Length: > 0 } name ? name : user.Identity?.Name ?? "";

    /// <summary>Tên hiển thị các vai trò, nối bằng dấu phẩy.</summary>
    public static string RoleDisplayNames(this ClaimsPrincipal user) =>
        string.Join(", ", Roles.All.Where(r => user.RoleCodes().Contains(r)).Select(Roles.DisplayName));
}

/// <summary>ADR-002 §4.4 mục 4: <see cref="ICurrentUser"/> đọc từ <c>HttpContext.User</c>.</summary>
public sealed class HttpContextCurrentUser(IHttpContextAccessor accessor) : ICurrentUser
{
    private ClaimsPrincipal? User => accessor.HttpContext?.User;
    public bool IsAuthenticated => User?.IsSignedIn() == true;
    public string? UserId => IsAuthenticated ? User!.FindFirstValue(ClaimTypes.NameIdentifier) : null;
    public string? UserName => IsAuthenticated ? User!.Identity!.Name : null;
    public string? DisplayName => IsAuthenticated ? User!.DisplayName() : null;
}

/// <summary>
/// TASK-035 (ADR-002 §4.6): IP máy khách và mã yêu cầu (trùng "Mã yêu cầu" trên trang lỗi và <c>CorrelationId</c> của log) cho nhật ký kiểm toán.
/// IP là địa chỉ kết nối; sau reverse proxy cần cấu hình Forwarded Headers (ADR-004) để lấy IP thật.
/// </summary>
public sealed class HttpContextAuditRequestContext(IHttpContextAccessor accessor) : MSA.Analyzer.Core.Auditing.IAuditRequestContext
{
    public string? ClientIp => accessor.HttpContext?.Connection.RemoteIpAddress?.ToString();
    public string? CorrelationId => accessor.HttpContext is { } http ? Hosting.FileLogging.CorrelationId(http) : null;
}
