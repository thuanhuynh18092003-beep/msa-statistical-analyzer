using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Web.Reporting;

namespace MSA.Analyzer.Web.Pages.Reports;

public sealed class PreviewModel(GrrWorksheetService grr, ArrAnalysisService arr, IConfiguration configuration) : PageModel
{
    public AnalysisReport Report { get; private set; } = null!;
    public string Kind { get; private set; } = "";
    public int PageNumber { get; private set; }

    public async Task<IActionResult> OnGetAsync(string kind, Guid studyId, Guid resultId, int pageNumber,
        CancellationToken ct, string? format = null)
    {
        if (!ModelState.IsValid || format is not (null or "pdf" or "xlsx")) return BadRequest();
        var report = kind switch
        {
            "grr" when await grr.GetAnalysisAsync(studyId, resultId, ct) is { } run => AnalysisReport.Grr(studyId, run),
            "arr" when await arr.GetAsync(studyId, resultId, ct) is { } run => AnalysisReport.Arr(studyId, run),
            _ => null
        };
        // BUG-023: không kèm nội dung để trang 404 tiếng Việt có bố cục hiện ra (xem trước, PDF, Excel, kind sai/không khớp run).
        if (report is null) return NotFound();
        Response.Headers.CacheControl = "no-store";
        Report = report;
        Kind = kind;
        PageNumber = Math.Max(1, pageNumber);

        if (format == "xlsx")
            return File(ReportExport.Excel(report), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", report.FileName + ".xlsx");
        if (format == "pdf")
        {
            if (ReportFontResolver.FindFont(configuration["Reports:FontPath"]) is null)
                return StatusCode(503, "Chưa có phông TrueType để xuất PDF. Liên hệ quản trị hoặc dùng In trên trang xem trước.");
            return File(ReportExport.Pdf(report), "application/pdf", report.FileName + ".pdf");
        }
        return Page();
    }
}
