using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Web.ViewModels;

using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Web.Security;

namespace MSA.Analyzer.Web.Pages.GRR;

public sealed class ResultsModel(GrrWorksheetService service, ReportVersionService reports,
    MSA.Analyzer.Infrastructure.Auditing.AuditQueryService audit) : PageModel
{
    public Guid StudyId { get; private set; }
    public GrrAnalysisView? Analysis { get; private set; }
    public bool MissingRun { get; private set; }
    /// <summary>TASK-026: 5 phiên bản báo cáo mới nhất lập từ run đang xem.</summary>
    public IssuedReportsBlock? IssuedReports { get; private set; }
    /// <summary>TASK-035: người chạy phân tích của run đang xem.</summary>
    public string ExecutedBy { get; private set; } = ActorDisplay.Unknown;

    [RequirePermission(Permissions.StudyRead)]
    public async Task<IActionResult> OnGetAsync(Guid studyId, Guid? resultId, CancellationToken ct)
    {
        StudyId = studyId;
        Analysis = ModelState.IsValid ? await service.GetAnalysisAsync(studyId, resultId, ct) : null;
        MissingRun = Analysis is null && (resultId.HasValue || !ModelState.IsValid);
        if (MissingRun) Response.StatusCode = StatusCodes.Status404NotFound;
        if (Analysis is not null)
        {
            ExecutedBy = ActorDisplay.Of(Analysis.ExecutedByUserId, await audit.UserLabelsAsync([Analysis.ExecutedByUserId], ct));
            IssuedReports = new(studyId, Analysis.Id, await reports.RecentAsync(studyId, Analysis.Id, IssuedReportsBlock.Size, ct));
        }
        return Page();
    }
}
