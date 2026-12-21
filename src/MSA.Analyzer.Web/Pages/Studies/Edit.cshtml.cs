using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using MSA.Analyzer.Core.Interfaces;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Data.WriteGate;

using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Web.Security;

namespace MSA.Analyzer.Web.Pages.Studies;

public sealed class EditModel(IStudyService studyService, ILogger<EditModel> logger) : PageModel
{
    [BindProperty] public StudySaveRequest Input { get; set; } = new();
    [BindProperty] public Guid Id { get; set; }
    [BindProperty] public Guid ConcurrencyToken { get; set; }
    public StudyStatus CurrentStatus { get; private set; }
    /// <summary>Cấu hình đã lưu (LIM-025: giữ nguyên loại/a/b/r thì Study cũ ngoài giới hạn vẫn sửa được trường khác).</summary>
    public StoredStudyConfiguration? Stored { get; private set; }
    /// <summary>LIM-025: cảnh báo Study GR&amp;R cũ có cấu hình đã lưu ngoài giới hạn.</summary>
    public string? LimitsWarning { get; private set; }

    [RequirePermission(Permissions.StudyEdit)]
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
        SetCurrent(study);
        Input = Map(study);
        return Page();
    }

    [RequirePermission(Permissions.StudyEdit)]
    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        var current = await studyService.GetAsync(Id, cancellationToken);
        if (current is null)
        {
            return NotFound();
        }

        SetCurrent(current);
        // SPEC-GRR-LIMITS: hiện lỗi giới hạn GR&R cùng các lỗi khác; StudyService.UpdateAsync vẫn kiểm lại (LIM-010).
        StudyFormErrors.ApplyGrrLimits(ModelState, Input, Stored);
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
            StudyFormErrors.AddServiceErrors(ModelState, exception);
            return Page();
        }
        catch (WriteGateTimeoutException exception)
        {
            // ADR-003 §4.5.4: chưa ghi gì; giữ nguyên dữ liệu đã nhập trên form.
            ModelState.AddModelError(StudyFormErrors.Prefix, exception.Message);
            return Page();
        }
    }

    private void SetCurrent(StudyDetails study)
    {
        CurrentStatus = study.Status;
        Stored = new StoredStudyConfiguration(study.Type, study.NumberOfParts, study.NumberOfAppraisers, study.NumberOfTrials);
        if (GrrConfigurationLimits.IsOutsideLimits(study.Type, study.NumberOfParts, study.NumberOfAppraisers, study.NumberOfTrials))
        {
            LimitsWarning = GrrConfigurationLimits.LegacyMessage(study.NumberOfParts, study.NumberOfAppraisers, study.NumberOfTrials) +
                " Bạn vẫn có thể sửa các thông tin khác nếu giữ nguyên loại nghiên cứu, số chi tiết, số người đánh giá và số lần thử; " +
                "nếu đổi một trong các giá trị này thì cấu hình mới phải nằm trong giới hạn.";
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
