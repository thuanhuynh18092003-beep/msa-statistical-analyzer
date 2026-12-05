using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using MSA.Analyzer.Infrastructure.Services;

namespace MSA.Analyzer.Web.Pages.GRR;

public sealed class ResultsModel(GrrWorksheetService service) : PageModel
{
    public Guid StudyId { get; private set; }
    public GrrAnalysisView? Analysis { get; private set; }
    public bool MissingRun { get; private set; }

    public async Task<IActionResult> OnGetAsync(Guid studyId, Guid? resultId, CancellationToken ct)
    {
        StudyId = studyId;
        Analysis = ModelState.IsValid ? await service.GetAnalysisAsync(studyId, resultId, ct) : null;
        MissingRun = Analysis is null && (resultId.HasValue || !ModelState.IsValid);
        if (MissingRun) Response.StatusCode = StatusCodes.Status404NotFound;
        return Page();
    }
}
