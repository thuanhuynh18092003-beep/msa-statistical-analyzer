using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Infrastructure.Data.WriteGate;
using MSA.Analyzer.Infrastructure.Identity;
using MSA.Analyzer.Web.Security;

namespace MSA.Analyzer.Web.Pages.Admin.Users;

/// <summary>TASK-034 (ADR-002 §4.1, §4.5): Quản trị tạo tài khoản với mật khẩu tạm (người dùng phải đổi khi đăng nhập lần đầu).</summary>
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class CreateModel(UserAdministrationService accounts) : PageModel
{
    [BindProperty] public string? UserName { get; set; }
    [BindProperty] public string? DisplayName { get; set; }
    [BindProperty] public List<string> SelectedRoles { get; set; } = [];
    [BindProperty] public string? TemporaryPassword { get; set; }
    [BindProperty] public string? ConfirmPassword { get; set; }

    [RequirePermission(Permissions.UserManage)]
    public void OnGet() { }

    [RequirePermission(Permissions.UserManage)]
    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        if (!string.Equals(TemporaryPassword, ConfirmPassword, StringComparison.Ordinal))
        {
            ModelState.AddModelError("", "Mật khẩu tạm nhập lại không khớp.");
            return Page();
        }
        try
        {
            await accounts.CreateAsync(UserName ?? "", DisplayName ?? "", SelectedRoles, TemporaryPassword ?? "", mustChangePassword: true, ct);
            TempData["Success"] = $"Đã tạo tài khoản {UserName?.Trim()}. Người dùng phải đổi mật khẩu tạm ở lần đăng nhập đầu.";
            return RedirectToPage("/Admin/Users/Index");
        }
        catch (UserAdministrationException e)
        {
            foreach (var error in e.Errors) ModelState.AddModelError("", error);
        }
        catch (WriteGateTimeoutException e) { ModelState.AddModelError("", e.Message); }
        TemporaryPassword = ConfirmPassword = null;
        return Page();
    }
}
