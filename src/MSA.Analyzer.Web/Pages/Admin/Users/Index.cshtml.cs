using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Infrastructure.Identity;
using MSA.Analyzer.Web.Security;

namespace MSA.Analyzer.Web.Pages.Admin.Users;

/// <summary>TASK-034 (ADR-002 §4.1, §4.3 <c>user.manage</c>): danh sách tài khoản.</summary>
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class IndexModel(UserAdministrationService accounts) : PageModel
{
    public IReadOnlyList<UserAccountSummary> Accounts { get; private set; } = [];
    public int ActiveAdmins { get; private set; }

    [RequirePermission(Permissions.UserManage)]
    public async Task OnGetAsync(CancellationToken ct)
    {
        Accounts = await accounts.ListAsync(ct);
        ActiveAdmins = await accounts.CountActiveAdminsAsync(ct);
    }
}
