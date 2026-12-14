using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using MSA.Analyzer.Infrastructure.Services;

namespace MSA.Analyzer.Web.Pages.Reports;

/// <summary>
/// TASK-026: tải lại đúng tệp đã phát hành (không tạo phiên bản mới). Byte được kiểm lại SHA-256 trước khi gửi.
/// Id không tồn tại hoặc dòng cũ không có tệp: 404 trang tiếng Việt có bố cục. Không khớp mã kiểm tra: 500, không gửi tệp.
/// Điểm gắn quyền khi có đăng nhập (TASK-034): <c>report.export</c>.
/// </summary>
public sealed class DownloadModel(ReportVersionService reports) : PageModel
{
    public const string IntegrityMessage = "Tệp báo cáo đã lưu không khớp mã kiểm tra. Liên hệ quản trị.";

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        try
        {
            var file = await reports.GetFileAsync(id, ct);
            if (file is null) return NotFound();
            return File(file.Content, file.ContentType, file.FileName);
        }
        catch (ReportIntegrityException)
        {
            // Service đã ghi log Error kèm hai giá trị hash.
            Response.StatusCode = StatusCodes.Status500InternalServerError;
            return Page();
        }
    }
}
