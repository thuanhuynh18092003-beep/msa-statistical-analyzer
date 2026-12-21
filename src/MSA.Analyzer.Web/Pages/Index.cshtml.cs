using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Web.Security;

namespace MSA.Analyzer.Web.Pages;

/// <summary>
/// Trang gốc: chuyển tới trang đầu theo quyền (TASK-034). Người có quyền xem nghiên cứu vào Bảng điều khiển; Quản trị (chỉ quản lý
/// người dùng) vào danh sách người dùng; còn lại vào trang đổi mật khẩu. Là đích mặc định sau đăng nhập và sau đổi mật khẩu.
/// </summary>
public sealed class IndexModel : PageModel
{
    [RequirePermission(Permissions.SignedIn)]
    public IActionResult OnGet() =>
        User.HasPermission(Permissions.StudyRead) ? RedirectToPage("/Dashboard/Index")
        : User.HasPermission(Permissions.UserManage) ? RedirectToPage("/Admin/Users/Index")
        : RedirectToPage("/Account/ChangePassword");
}
