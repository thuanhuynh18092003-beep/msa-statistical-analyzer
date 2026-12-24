using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Web.Hosting;
using MSA.Analyzer.Web.Security;

namespace MSA.Analyzer.Web.Pages.Account;

/// <summary>TASK-034 (ADR-002 §4.4 mục 5): đăng xuất chỉ bằng POST có antiforgery; GET hiện nút xác nhận.</summary>
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class LogoutModel(AnalyzerSignInManager signIn, MSA.Analyzer.Infrastructure.Auditing.AuditLog audit, ILogger<LogoutModel> logger) : PageModel
{
    [RequirePermission(Permissions.SignedIn)]
    public void OnGet() { }

    [RequirePermission(Permissions.SignedIn)]
    public async Task<IActionResult> OnPostAsync()
    {
        logger.LogInformation("Dang xuat: User={User}", RequestLimitLogger.Safe(User.Identity?.Name, 50));
        // TASK-035: ghi trước khi xóa cookie (người dùng hiện hành còn trong yêu cầu); lỗi ghi nhật ký không chặn đăng xuất.
        await audit.TryRecordSecurityAsync(MSA.Analyzer.Core.Auditing.AuditActions.AuthLogout, MSA.Analyzer.Core.Auditing.AuditOutcomes.Success, null);
        await signIn.SignOutAsync();
        return RedirectToPage("/Account/Login", new { LoggedOut = true });
    }
}
