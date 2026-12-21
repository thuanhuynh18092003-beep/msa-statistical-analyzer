using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Infrastructure.Data.WriteGate;
using MSA.Analyzer.Infrastructure.Identity;
using MSA.Analyzer.Web.Security;

namespace MSA.Analyzer.Web.Pages.Admin.Users;

/// <summary>
/// TASK-034 (ADR-002 §4.1, §4.5): sửa tên hiển thị và vai trò, đặt lại mật khẩu tạm, vô hiệu hóa/kích hoạt, mở khóa đăng nhập sai.
/// Mọi POST gửi kèm <c>ConcurrencyStamp</c>: tài khoản đã đổi sau khi mở trang thì trả 409 với thông báo trên trang.
/// Thay đổi có hiệu lực với phiên đang mở của tài khoản đó trong ≤ 1 phút (security stamp).
/// </summary>
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class EditModel(UserAdministrationService accounts) : PageModel
{
    public UserAccountSummary? Account { get; private set; }
    [BindProperty] public string? ConcurrencyStamp { get; set; }
    [BindProperty] public string? DisplayName { get; set; }
    [BindProperty] public List<string> SelectedRoles { get; set; } = [];
    [BindProperty] public string? TemporaryPassword { get; set; }
    [BindProperty] public bool Active { get; set; }
    public bool IsSelf => Account?.Id == User.FindFirstValue(ClaimTypes.NameIdentifier);

    [RequirePermission(Permissions.UserManage)]
    public async Task<IActionResult> OnGetAsync(string id, CancellationToken ct)
    {
        if (!await LoadAsync(id, ct)) return NotFound();
        DisplayName = Account!.DisplayName;
        SelectedRoles = [.. Account.Roles];
        return Page();
    }

    [RequirePermission(Permissions.UserManage)]
    public Task<IActionResult> OnPostSaveAsync(string id, CancellationToken ct) =>
        RunAsync(id, () => accounts.UpdateAsync(id, ConcurrencyStamp ?? "", DisplayName ?? "", SelectedRoles, ct), "Đã lưu tên hiển thị và vai trò.", ct);

    [RequirePermission(Permissions.UserManage)]
    public Task<IActionResult> OnPostResetPasswordAsync(string id, CancellationToken ct) =>
        RunAsync(id, () => accounts.ResetPasswordAsync(id, ConcurrencyStamp ?? "", TemporaryPassword ?? "", ct),
            "Đã đặt mật khẩu tạm. Người dùng phải đổi mật khẩu ở lần đăng nhập kế tiếp.", ct);

    [RequirePermission(Permissions.UserManage)]
    public Task<IActionResult> OnPostSetActiveAsync(string id, CancellationToken ct) =>
        RunAsync(id, () => accounts.SetActiveAsync(id, ConcurrencyStamp ?? "", Active, ct),
            Active ? "Đã kích hoạt lại tài khoản." : "Đã vô hiệu hóa tài khoản. Phiên đang mở của tài khoản này hết hiệu lực trong vòng 1 phút.", ct);

    [RequirePermission(Permissions.UserManage)]
    public Task<IActionResult> OnPostUnlockAsync(string id, CancellationToken ct) =>
        RunAsync(id, () => accounts.UnlockAsync(id, ConcurrencyStamp ?? "", ct), "Đã mở khóa đăng nhập.", ct);

    private async Task<IActionResult> RunAsync(string id, Func<Task> action, string success, CancellationToken ct)
    {
        try
        {
            await action();
            TempData["Success"] = success;
            return RedirectToPage(new { id });
        }
        catch (UserAdministrationException e) when (e.Kind == UserAdministrationErrorKind.NotFound) { return NotFound(); }
        catch (UserAdministrationException e)
        {
            foreach (var error in e.Errors) ModelState.AddModelError("", error);
            if (e.Kind == UserAdministrationErrorKind.Conflict) Response.StatusCode = StatusCodes.Status409Conflict;
        }
        catch (WriteGateTimeoutException e) { ModelState.AddModelError("", e.Message); }
        if (!await LoadAsync(id, ct)) return NotFound();
        TemporaryPassword = null;
        // Sau 409 giữ giá trị người dùng vừa nhập, nhưng stamp mới để lần gửi lại dựa trên dữ liệu hiện tại.
        return Page();
    }

    private async Task<bool> LoadAsync(string id, CancellationToken ct)
    {
        Account = await accounts.GetAsync(id, ct);
        if (Account is null) return false;
        ConcurrencyStamp = Account.ConcurrencyStamp;
        ModelState.Remove(nameof(ConcurrencyStamp));
        return true;
    }
}
