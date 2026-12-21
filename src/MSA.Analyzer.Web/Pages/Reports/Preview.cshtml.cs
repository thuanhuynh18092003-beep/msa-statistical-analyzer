using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Web.Reporting;

using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Web.Security;

namespace MSA.Analyzer.Web.Pages.Reports;

/// <summary>
/// Xem trước báo cáo (GET, không ghi gì) và phát hành phiên bản (TASK-026, R1: POST handler <c>Export</c> có antiforgery).
/// GET <c>?format=pdf|xlsx</c> cũ không trả tệp: chuyển 303 về trang xem trước của đúng run.
/// Điểm gắn quyền khi có đăng nhập (TASK-034): GET thuộc <c>study.read</c>, POST Export thuộc <c>report.export</c>.
/// BUG-028: POST không kèm handler hoặc handler không tồn tại trả 404 (không dựng view với model chưa khởi tạo).
/// </summary>
public sealed class PreviewModel(ReportVersionService reports, IConfiguration configuration, ILogger<PreviewModel> logger) : PageModel
{
    public const string MissingFontMessage = "Chưa có phông TrueType để xuất PDF. Liên hệ quản trị hoặc dùng In trên trang xem trước.";

    public AnalysisReport Report { get; private set; } = null!;
    public string Kind { get; private set; } = "";
    public int PageNumber { get; private set; }
    /// <summary>Thông báo khi xuất không thành công (vượt kích thước, CSDL bận, trùng mã báo cáo).</summary>
    public string? ExportError { get; private set; }

    [RequirePermission(Permissions.StudyRead)]
    public async Task<IActionResult> OnGetAsync(string kind, Guid studyId, Guid resultId, int pageNumber,
        CancellationToken ct, string? format = null)
    {
        if (!ModelState.IsValid || format is not (null or "pdf" or "xlsx")) return BadRequest();
        var source = await reports.GetSourceAsync(kind, studyId, resultId, ct);
        // BUG-023: không kèm nội dung để trang 404 tiếng Việt có bố cục hiện ra (xem trước, PDF, Excel, kind sai/không khớp run).
        if (source is null) return NotFound();
        if (format is not null)
        {
            // TASK-026 R1: xuất là thao tác phát hành (POST). GET cũ không tạo phiên bản, không trả tệp.
            Response.Headers.Location = Url.Page("/Reports/Preview",
                new { kind, studyId, resultId, pageNumber = pageNumber > 1 ? pageNumber : (int?)null });
            return StatusCode(StatusCodes.Status303SeeOther);
        }
        Show(kind, source, pageNumber);
        return Page();
    }

    [RequirePermission(Permissions.ReportExport)]
    public async Task<IActionResult> OnPostExportAsync(string kind, Guid studyId, Guid resultId, int pageNumber, string? format,
        CancellationToken ct)
    {
        if (!ModelState.IsValid || !ReportVersionService.IsSupportedFormat(format)) return BadRequest();
        var source = await reports.GetSourceAsync(kind, studyId, resultId, ct);
        if (source is null) return NotFound();
        if (format == "pdf" && ReportFontResolver.FindFont(configuration["Reports:FontPath"]) is null)
            return StatusCode(StatusCodes.Status503ServiceUnavailable, MissingFontMessage);
        try
        {
            var issued = await reports.IssueAsync(kind, studyId, resultId, format!, ct);
            if (issued is null) return NotFound();
            Response.Headers.CacheControl = "no-store";
            return File(issued.Content, issued.ContentType, issued.FileName);
        }
        catch (ReportIssueException e)
        {
            logger.LogWarning("Xuất báo cáo {Kind} {StudyId}/{ResultId} ({Format}) không thành công: {Failure}.",
                MSA.Analyzer.Web.Hosting.LogText.Safe(kind, 16), studyId, resultId, MSA.Analyzer.Web.Hosting.LogText.Safe(format, 16), e.Failure);
            Response.StatusCode = e.Failure switch
            {
                ReportIssueFailure.Busy => StatusCodes.Status503ServiceUnavailable,
                ReportIssueFailure.CodeConflict => StatusCodes.Status409Conflict,
                _ => StatusCodes.Status422UnprocessableEntity
            };
            ExportError = e.Message;
            Show(kind, await reports.GetSourceAsync(kind, studyId, resultId, ct) ?? source, pageNumber);
            return Page();
        }
    }

    private void Show(string kind, ReportSource source, int pageNumber)
    {
        // BUG-029: trang có form Xuất (POST, antiforgery). Antiforgery buộc "no-cache, no-store" + Pragma "no-cache" và ghi Warning
        // mỗi lần phải ghi đè một giá trị khác. Đặt sẵn đúng giá trị đó: header gửi đi không đổi (vẫn no-store), không còn Warning.
        Response.Headers.CacheControl = "no-cache, no-store";
        Response.Headers.Pragma = "no-cache";
        Report = AnalysisReport.From(source, null);
        Kind = kind;
        PageNumber = Math.Max(1, pageNumber);
    }
}
