using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using MSA.Analyzer.Core.Interfaces;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Data.WriteGate;

using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Web.Security;

namespace MSA.Analyzer.Web.Pages.Studies;

public sealed class CreateModel(IStudyService studyService, ILogger<CreateModel> logger) : PageModel
{
    [BindProperty]
    public StudySaveRequest Input { get; set; } = new();

    [RequirePermission(Permissions.StudyCreate)]
    public void OnGet(StudyType? type)
    {
        if (type.HasValue)
        {
            Input.Type = type.Value;
            Input.AnalysisMethod = AnalysisMethodCatalog.DefaultFor(type.Value);
            Input.MeasurementUnit = type == StudyType.Grr ? "mm" : null;
        }
    }

    [RequirePermission(Permissions.StudyCreate)]
    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        // SPEC-GRR-LIMITS: hiện lỗi giới hạn GR&R cùng các lỗi khác; StudyService.CreateAsync vẫn kiểm lại (LIM-010).
        StudyFormErrors.ApplyGrrLimits(ModelState, Input, stored: null);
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
            // SR-032-03: Input.Code là đầu vào chưa qua kiểm (lỗi xảy ra đúng lúc kiểm thất bại) → thoát ký tự xuống dòng, cắt độ dài.
            logger.LogWarning(exception, "Không thể tạo nghiên cứu {StudyCode}", MSA.Analyzer.Web.Hosting.LogText.Safe(Input.Code, 64));
            // TASK-030: khóa "Input" (tiền tố của partial _StudyForm) để thông báo hiện trong tóm tắt lỗi đầu form.
            StudyFormErrors.AddServiceErrors(ModelState, exception);
            return Page();
        }
        catch (WriteGateTimeoutException exception)
        {
            // ADR-003 §4.5.4: chưa tạo gì; giữ nguyên dữ liệu đã nhập trên form.
            ModelState.AddModelError(StudyFormErrors.Prefix, exception.Message);
            return Page();
        }
    }
}
