using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using MSA.Analyzer.Core.Interfaces;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Data.WriteGate;

using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Web.Security;

namespace MSA.Analyzer.Web.Pages.Studies;

public sealed class IndexModel(IStudyService studyService, ILogger<IndexModel> logger) : PageModel
{
    [BindProperty(SupportsGet = true)] public string? Search { get; set; }
    [BindProperty(SupportsGet = true)] public StudyType? Type { get; set; }
    [BindProperty(SupportsGet = true)] public StudyStatus? Status { get; set; }
    [BindProperty(SupportsGet = true)] public bool IncludeArchived { get; set; }
    [BindProperty(SupportsGet = true)] public int PageNumber { get; set; } = 1;
    public PagedResult<StudySummary> Studies { get; private set; } = null!;

    [RequirePermission(Permissions.StudyRead)]
    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        Studies = await studyService.SearchAsync(
            new StudyQuery(Search, Type, Status, IncludeArchived, PageNumber, 10),
            cancellationToken);
    }

    [RequirePermission(Permissions.StudyCreate)]
    public async Task<IActionResult> OnPostDuplicateAsync(Guid id, CancellationToken cancellationToken)
    {
        try
        {
            var duplicateId = await studyService.DuplicateAsync(id, cancellationToken);
            TempData["Success"] = "Đã nhân bản nghiên cứu thành một bản nháp mới.";
            return RedirectToPage("/Studies/Edit", new { id = duplicateId });
        }
        catch (StudyOperationException exception)
        {
            logger.LogWarning(exception, "Không thể nhân bản nghiên cứu {StudyId}", id);
            TempData["Error"] = exception.Message;
            return RedirectToPage();
        }
        catch (WriteGateTimeoutException exception)
        {
            TempData["Error"] = exception.Message;
            return RedirectToPage();
        }
    }

    [RequirePermission(Permissions.StudyArchive)]
    public async Task<IActionResult> OnPostArchiveAsync(
        Guid id,
        Guid concurrencyToken,
        CancellationToken cancellationToken)
    {
        try
        {
            await studyService.ArchiveAsync(id, concurrencyToken, cancellationToken);
            TempData["Success"] = "Đã lưu trữ nghiên cứu thành công.";
        }
        catch (StudyOperationException exception)
        {
            logger.LogWarning(exception, "Không thể lưu trữ nghiên cứu {StudyId}", id);
            TempData["Error"] = exception.Message;
        }
        catch (WriteGateTimeoutException exception)
        {
            TempData["Error"] = exception.Message;
        }

        return RedirectToPage();
    }
}
