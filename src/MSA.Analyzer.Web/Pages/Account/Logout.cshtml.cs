using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Web.Hosting;
using MSA.Analyzer.Web.Security;

namespace MSA.Analyzer.Web.Pages.Account;

/// <summary>TASK-034 (ADR-002 §4.4 mục 5): đăng xuất chỉ bằng POST có antiforgery; GET hiện nút xác nhận.</summary>
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class LogoutModel(AnalyzerSignInManager signIn, ILogger<LogoutModel> logger) : PageModel
{
    [RequirePermission(Permissions.SignedIn)]
    public void OnGet() { }

    [RequirePermission(Permissions.SignedIn)]
    public async Task<IActionResult> OnPostAsync()
    {
        logger.LogInformation("Dang xuat: User={User}", RequestLimitLogger.Safe(User.Identity?.Name, 50));
        await signIn.SignOutAsync();
        return RedirectToPage("/Account/Login", new { LoggedOut = true });
    }
}
