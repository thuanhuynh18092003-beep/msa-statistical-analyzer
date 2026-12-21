using MSA.Analyzer.Core.Security;

namespace MSA.Analyzer.Web.Security;

/// <summary>
/// TASK-034 (ADR-002 §4.4 mục 2): khai báo quyền của một handler Razor Pages (<c>OnGet*</c>/<c>OnPost*</c>), hoặc của cả trang khi
/// trang không có handler cho GET (ví dụ trang không có PageModel: <c>@attribute [RequirePermission(...)]</c>).
/// Razor Pages bỏ qua <c>[Authorize]</c> trên handler, nên quyền được thực thi bởi <see cref="PagePermissionAuthorizationFilter"/>
/// (trước <c>UploadRequestGuard</c>) và <see cref="HandlerPermissionPageFilter"/> (sau khi chọn handler).
/// Nhiều mã quyền nghĩa là <b>một trong các quyền</b>. Handler không có thuộc tính này bị từ chối (mặc định từ chối) và test quét FAIL.
/// </summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class RequirePermissionAttribute : Attribute
{
    public RequirePermissionAttribute(params string[] permissions)
    {
        if (permissions is null || permissions.Length == 0) throw new ArgumentException("Cần ít nhất một mã quyền.", nameof(permissions));
        foreach (var permission in permissions)
            if (!Core.Security.Permissions.All.Contains(permission) && !Core.Security.Permissions.IsPseudo(permission))
                throw new ArgumentException($"Mã quyền không tồn tại: {permission}", nameof(permissions));
        Permissions = permissions;
    }

    public IReadOnlyList<string> Permissions { get; }
}
