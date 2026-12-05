using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using MSA.Analyzer.Core.Interfaces;
using MSA.Analyzer.Core.Studies;

namespace MSA.Analyzer.Web.Pages.Studies;

public sealed class DetailsModel(IStudyService studyService) : PageModel
{
    public StudyDetails Study { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken cancellationToken)
    {
        var study = await studyService.GetAsync(id, cancellationToken);
        if (study is null)
        {
            return NotFound();
        }

        Study = study;
        return Page();
    }
}
