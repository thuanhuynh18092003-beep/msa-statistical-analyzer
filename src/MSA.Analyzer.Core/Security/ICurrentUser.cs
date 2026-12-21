namespace MSA.Analyzer.Core.Security;

/// <summary>
/// TASK-034 (ADR-002 §4.4 mục 4): người dùng hiện hành. Tầng Web hiện thực từ <c>HttpContext.User</c>; Infrastructure nhận qua DI
/// (ghi người thực hiện/kiểm toán ở TASK-035). Không truyền <c>ClaimsPrincipal</c> vào Infrastructure.
/// </summary>
public interface ICurrentUser
{
    /// <summary>Định danh bền vững (chuỗi, ADR-002 §6: đổi scheme xác thực sau này vẫn giữ). Null khi chưa đăng nhập.</summary>
    string? UserId { get; }
    string? UserName { get; }
    string? DisplayName { get; }
    bool IsAuthenticated { get; }
}
