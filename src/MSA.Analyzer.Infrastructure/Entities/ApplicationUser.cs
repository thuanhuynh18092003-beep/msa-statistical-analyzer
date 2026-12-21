using Microsoft.AspNetCore.Identity;

namespace MSA.Analyzer.Infrastructure.Entities;

/// <summary>
/// TASK-034 (ADR-002 §4.1, §4.5): tài khoản Identity cục bộ. Không xóa tài khoản (nhật ký kiểm toán tham chiếu tới):
/// vô hiệu hóa bằng <see cref="IsActive"/> = false (khóa mềm).
/// </summary>
public sealed class ApplicationUser : IdentityUser
{
    public const int DisplayNameMaxLength = 100;
    public const int UserNameMaxLength = 50;

    /// <summary>Tên hiển thị (họ tên) trên thanh trên cùng và trang quản trị.</summary>
    public string DisplayName { get; set; } = "";

    /// <summary>False: tài khoản bị vô hiệu hóa, không đăng nhập được; phiên đang mở hết hiệu lực trong ≤ 1 phút.</summary>
    public bool IsActive { get; set; } = true;

    /// <summary>Mật khẩu tạm (Admin đặt lại hoặc tạo tài khoản): phải đổi ở lần đăng nhập kế tiếp (ADR-002 §4.5).</summary>
    public bool MustChangePassword { get; set; }

    public DateTime CreatedAtUtc { get; set; }
}
