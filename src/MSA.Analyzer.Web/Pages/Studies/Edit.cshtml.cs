using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using MSA.Analyzer.Core.Interfaces;
using MSA.Analyzer.Core.Studies;

namespace MSA.Analyzer.Web.Pages.Studies;

public sealed class EditModel(IStudyService studyService, ILogger<EditModel> logger) : PageModel
{
    [BindProperty] public StudySaveRequest Input { get; set; } = new();
    [BindProperty] public Guid Id { get; set; }
    [BindProperty] public Guid ConcurrencyToken { get; set; }
    public StudyStatus CurrentStatus { get; private set; }

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken cancellationToken)
    {
        var study = await studyService.GetAsync(id, cancellationToken);
        if (study is null)
        {
            return NotFound();
        }

        if (study.IsArchived)
        {
            TempData["Error"] = "Không thể chỉnh sửa nghiên cứu đã lưu trữ.";
            return RedirectToPage("/Studies/Details", new { id });
        }

        Id = study.Id;
        ConcurrencyToken = study.ConcurrencyToken;
        CurrentStatus = study.Status;
        Input = Map(study);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        var current = await studyService.GetAsync(Id, cancellationToken);
        if (current is null)
        {
            return NotFound();
        }

        CurrentStatus = current.Status;
        if (!ModelState.IsValid)
        {
            return Page();
        }

        try
        {
            await studyService.UpdateAsync(Id, Input, ConcurrencyToken, cancellationToken);
            TempData["Success"] = "Đã cập nhật nghiên cứu thành công.";
            return RedirectToPage("/Studies/Details", new { id = Id });
        }
        catch (StudyOperationException exception)
        {
            logger.LogWarning(exception, "Không thể cập nhật nghiên cứu {StudyId}", Id);
            ModelState.AddModelError(nameof(Input), exception.Message);
            return Page();
        }
    }

    private static StudySaveRequest Map(StudyDetails study) => new()
    {
        Code = study.Code,
        Name = study.Name,
        ModelCode = study.ModelCode ?? "",
        ProcessCode = study.ProcessCode ?? "",
        ProcessName = study.ProcessName ?? study.Name,
        Type = study.Type,
        Description = study.Description,
        NumberOfParts = study.NumberOfParts,
        NumberOfAppraisers = study.NumberOfAppraisers,
        NumberOfTrials = study.NumberOfTrials,
        MeasurementUnit = study.MeasurementUnit,
        AnalysisMethod = study.AnalysisMethod,
        LowerSpecificationLimit = study.LowerSpecificationLimit,
        UpperSpecificationLimit = study.UpperSpecificationLimit
    };
}
