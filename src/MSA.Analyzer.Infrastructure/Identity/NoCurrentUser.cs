using MSA.Analyzer.Core.Security;

namespace MSA.Analyzer.Infrastructure.Identity;

/// <summary>
/// Người dùng hiện hành khi không có yêu cầu HTTP (lệnh dòng lệnh, công cụ, kiểm thử Infrastructure). Tầng Web đăng ký bản đọc từ
/// <c>HttpContext.User</c> thay thế.
/// </summary>
public sealed class NoCurrentUser : ICurrentUser
{
    public string? UserId => null;
    public string? UserName => null;
    public string? DisplayName => null;
    public bool IsAuthenticated => false;
}
