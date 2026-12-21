using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using MSA.Analyzer.Core.Dashboard;
using MSA.Analyzer.Core.Interfaces;
using MSA.Analyzer.Core.Studies;

using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Web.Security;

namespace MSA.Analyzer.Web.Pages.Dashboard;

public sealed class IndexModel(IDashboardService dashboardService) : PageModel
{
    [BindProperty(SupportsGet = true)]
    public string? Search { get; set; }

    [BindProperty(SupportsGet = true)]
    public StudyType? Type { get; set; }

    [BindProperty(SupportsGet = true)]
    public StudyStatus? Status { get; set; }

    public DashboardSnapshot Snapshot { get; private set; } = null!;

    [RequirePermission(Permissions.StudyRead)]
    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        Snapshot = await dashboardService.GetSnapshotAsync(Search, Type, Status, cancellationToken);
    }
}
