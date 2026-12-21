using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using MSA.Analyzer.Core.Interfaces;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Web.ViewModels;

using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Web.Security;

namespace MSA.Analyzer.Web.Pages.Studies;

public sealed class DetailsModel(IStudyService studyService, ReportVersionService reports) : PageModel
{
    public StudyDetails Study { get; private set; } = null!;
    /// <summary>TASK-026: 5 phiên bản báo cáo mới nhất của Study.</summary>
    public IssuedReportsBlock IssuedReports { get; private set; } = null!;

    [RequirePermission(Permissions.StudyRead)]
    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken cancellationToken)
    {
        var study = await studyService.GetAsync(id, cancellationToken);
        if (study is null)
        {
            return NotFound();
        }

        Study = study;
        IssuedReports = new(id, null, await reports.RecentAsync(id, null, IssuedReportsBlock.Size, cancellationToken));
        return Page();
    }
}
