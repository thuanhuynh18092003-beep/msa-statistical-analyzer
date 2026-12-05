using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using MSA.Analyzer.Infrastructure.Services;

namespace MSA.Analyzer.Web.Pages.GRR;

public sealed class HistoryModel(GrrWorksheetService service) : PageModel
{
    public Guid StudyId { get; private set; }
    public int PageNumber { get; private set; }
    public GrrHistoryPage History { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(Guid studyId, CancellationToken ct, int pageNumber = 1)
    {
        if (!ModelState.IsValid) return NotFound();
        var history = await service.GetHistoryAsync(studyId, pageNumber, ct);
        if (history is null) return NotFound("Không tìm thấy nghiên cứu GR&R.");
        if (pageNumber > 1 && history.Entries.Count == 0) return NotFound("Không tìm thấy trang lịch sử.");

        StudyId = studyId;
        PageNumber = pageNumber;
        History = history;
        return Page();
    }
}
