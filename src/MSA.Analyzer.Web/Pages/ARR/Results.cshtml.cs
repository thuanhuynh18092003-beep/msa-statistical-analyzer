using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using MSA.Analyzer.Infrastructure.Services;

namespace MSA.Analyzer.Web.Pages.ARR;

public sealed class ResultsModel(ArrAnalysisService analysis) : PageModel
{
    public ArrAnalysisView Analysis { get; private set; } = null!;
    public int PageNumber { get; private set; }

    public async Task<IActionResult> OnGetAsync(Guid studyId, Guid resultId, int pageNumber = 1, CancellationToken ct = default)
    {
        var result = await analysis.GetAsync(studyId, resultId, ct);
        if (result is null) return NotFound(); // BUG-017: trang 404 tiếng Việt có bố cục
        Analysis = result;
        PageNumber = pageNumber;
        return Page();
    }
}
