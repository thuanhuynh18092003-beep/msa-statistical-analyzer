using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Web.ViewModels;

using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Web.Security;

namespace MSA.Analyzer.Web.Pages.ARR;

public sealed class ResultsModel(ArrAnalysisService analysis, ReportVersionService reports) : PageModel
{
    public ArrAnalysisView Analysis { get; private set; } = null!;
    public int PageNumber { get; private set; }
    /// <summary>TASK-026: 5 phiên bản báo cáo mới nhất lập từ run đang xem.</summary>
    public IssuedReportsBlock IssuedReports { get; private set; } = null!;

    [RequirePermission(Permissions.StudyRead)]
    public async Task<IActionResult> OnGetAsync(Guid studyId, Guid resultId, int pageNumber = 1, CancellationToken ct = default)
    {
        var result = await analysis.GetAsync(studyId, resultId, ct);
        if (result is null) return NotFound(); // BUG-017: trang 404 tiếng Việt có bố cục
        Analysis = result;
        PageNumber = pageNumber;
        IssuedReports = new(studyId, resultId, await reports.RecentAsync(studyId, resultId, IssuedReportsBlock.Size, ct));
        return Page();
    }
}
