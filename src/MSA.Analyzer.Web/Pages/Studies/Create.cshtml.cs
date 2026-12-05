using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using MSA.Analyzer.Core.Interfaces;
using MSA.Analyzer.Core.Studies;

namespace MSA.Analyzer.Web.Pages.Studies;

public sealed class CreateModel(IStudyService studyService, ILogger<CreateModel> logger) : PageModel
{
    [BindProperty]
    public StudySaveRequest Input { get; set; } = new();

    public void OnGet(StudyType? type)
    {
        if (type.HasValue)
        {
            Input.Type = type.Value;
            Input.AnalysisMethod = AnalysisMethodCatalog.DefaultFor(type.Value);
            Input.MeasurementUnit = type == StudyType.Grr ? "mm" : null;
        }
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
        {
            return Page();
        }

        try
        {
            var id = await studyService.CreateAsync(Input, cancellationToken);
            TempData["Success"] = "Đã tạo nghiên cứu thành công.";
            return RedirectToPage("/Studies/Details", new { id });
        }
        catch (StudyOperationException exception)
        {
            logger.LogWarning(exception, "Không thể tạo nghiên cứu {StudyCode}", Input.Code);
            ModelState.AddModelError(string.Empty, exception.Message);
            return Page();
        }
    }
}
