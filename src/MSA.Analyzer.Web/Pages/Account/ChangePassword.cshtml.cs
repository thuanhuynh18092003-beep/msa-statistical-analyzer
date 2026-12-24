using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Infrastructure.Data.WriteGate;
using MSA.Analyzer.Infrastructure.Identity;
using MSA.Analyzer.Web.Hosting;
using MSA.Analyzer.Web.Security;

namespace MSA.Analyzer.Web.Pages.Account;

/// <summary>
/// TASK-034 (ADR-002 §4.5): người dùng tự đổi mật khẩu; bắt buộc khi đang dùng mật khẩu tạm (mọi trang khác chuyển về đây).
/// Sau khi đổi, cookie được cấp lại nhưng giữ thời điểm đăng nhập gốc (hạn tuyệt đối 12 giờ không kéo dài).
/// </summary>
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class ChangePasswordModel(UserAdministrationService accounts, AnalyzerSignInManager signIn, ILogger<ChangePasswordModel> logger) : PageModel
{
    [BindProperty] public string? CurrentPassword { get; set; }
    [BindProperty] public string? NewPassword { get; set; }
    [BindProperty] public string? ConfirmPassword { get; set; }
    [BindProperty(SupportsGet = true)] public string? ReturnUrl { get; set; }
    public bool Forced => User.MustChangePassword();
    public int MinLength => AnalyzerIdentity.PasswordMinLength;

    [RequirePermission(Permissions.SignedIn)]
    public void OnGet() { }

    [RequirePermission(Permissions.SignedIn)]
    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        if (string.IsNullOrEmpty(CurrentPassword)) ModelState.AddModelError("", "Nhập mật khẩu hiện tại.");
        if (string.IsNullOrEmpty(NewPassword)) ModelState.AddModelError("", "Nhập mật khẩu mới.");
        else if (!string.Equals(NewPassword, ConfirmPassword, StringComparison.Ordinal))
            ModelState.AddModelError("", "Mật khẩu nhập lại không khớp.");
        if (ModelState.ErrorCount > 0) return Page();
        try
        {
            var user = await accounts.ChangeOwnPasswordAsync(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "", CurrentPassword!, NewPassword!, ct);
            await signIn.RefreshKeepingAuthTimeAsync(user, User);
            TempData["Success"] = "Đã đổi mật khẩu.";
            return LocalRedirect(!string.IsNullOrEmpty(ReturnUrl) && Url.IsLocalUrl(ReturnUrl) ? ReturnUrl : "/");
        }
        catch (UserAdministrationException e) when (e.Kind == UserAdministrationErrorKind.LockedOut)
        {
            // DEV-FIX-034A: sai mật khẩu hiện tại đủ số lần khóa (hoặc tài khoản đang tạm khóa) → đăng xuất phiên này; service đã đổi
            // security stamp nên các phiên khác của tài khoản hết hiệu lực trong ≤ 1 phút.
            logger.LogWarning("Doi mat khau bi khoa, dang xuat: User={User}", RequestLimitLogger.Safe(User.Identity?.Name, 50));
            await signIn.SignOutAsync();
            return RedirectToPage("/Account/Login", new { LockedOut = true });
        }
        catch (UserAdministrationException e)
        {
            foreach (var error in e.Errors) ModelState.AddModelError("", error);
        }
        catch (WriteGateTimeoutException e) { ModelState.AddModelError("", e.Message); }
        return Page();
    }
}
