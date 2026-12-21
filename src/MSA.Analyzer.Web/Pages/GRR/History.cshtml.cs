using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using MSA.Analyzer.Infrastructure.Services;

using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Web.Security;

namespace MSA.Analyzer.Web.Pages.GRR;

public sealed class HistoryModel(GrrWorksheetService service) : PageModel
{
    public Guid StudyId { get; private set; }
    public int PageNumber { get; private set; }
    public GrrHistoryPage History { get; private set; } = null!;

    [RequirePermission(Permissions.StudyRead)]
    public async Task<IActionResult> OnGetAsync(Guid studyId, CancellationToken ct, int pageNumber = 1)
    {
        if (!ModelState.IsValid) return NotFound();
        var history = await service.GetHistoryAsync(studyId, pageNumber, ct);
        // BUG-017: 404 không kèm nội dung để hiện trang "Không tìm thấy" tiếng Việt có bố cục.
        if (history is null) return NotFound();
        if (pageNumber > 1 && history.Entries.Count == 0) return NotFound();

        StudyId = studyId;
        PageNumber = pageNumber;
        History = history;
        return Page();
    }
}
