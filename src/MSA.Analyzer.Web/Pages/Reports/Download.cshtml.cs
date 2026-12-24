using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using MSA.Analyzer.Infrastructure.Services;

using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Web.Security;

namespace MSA.Analyzer.Web.Pages.Reports;

/// <summary>
/// TASK-026: tải lại đúng tệp đã phát hành (không tạo phiên bản mới). Byte được kiểm lại SHA-256 trước khi gửi.
/// Id không tồn tại hoặc dòng cũ không có tệp: 404 trang tiếng Việt có bố cục. Không khớp mã kiểm tra: 500, không gửi tệp.
/// Điểm gắn quyền khi có đăng nhập (TASK-034): <c>report.export</c>.
/// BUG-027: chỉ có GET; phương thức khác (POST…) trả 405 (<see cref="Hosting.RejectUnmatchedHandlerAttribute"/>, đăng ký toàn cục từ DEV-FIX-027C), không dựng view.
/// View chỉ in thông điệp toàn vẹn khi <see cref="IntegrityFailed"/> (đặt duy nhất trong nhánh <see cref="ReportIntegrityException"/>).
/// </summary>
public sealed class DownloadModel(ReportVersionService reports, MSA.Analyzer.Infrastructure.Auditing.AuditLog audit) : PageModel
{
    public const string IntegrityMessage = "Tệp báo cáo đã lưu không khớp mã kiểm tra. Liên hệ quản trị.";

    /// <summary>True chỉ khi byte đã lưu không khớp SHA-256 (trang lỗi toàn vẹn, HTTP 500).</summary>
    public bool IntegrityFailed { get; private set; }

    [RequirePermission(Permissions.ReportExport)]
    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        try
        {
            var file = await reports.GetFileAsync(id, ct);
            if (file is null) return NotFound();
            // TASK-035: sự kiện Report.Download (giao dịch riêng) trước khi gửi tệp đã kiểm SHA-256.
            await audit.RecordAsync(MSA.Analyzer.Core.Auditing.AuditActions.ReportDownload, file.StudyId, file.RunId, file.AnalysisResultVersion,
                new { reportId = file.Id, reportCode = file.ReportCode, fileName = file.FileName }, ct);
            return File(file.Content, file.ContentType, file.FileName);
        }
        catch (ReportIntegrityException)
        {
            // Service đã ghi log Error kèm hai giá trị hash.
            Response.StatusCode = StatusCodes.Status500InternalServerError;
            // DEV-FIX-034A (BUG-048): trang lỗi có bố cục (form Đăng xuất có antiforgery); dùng giá trị Antiforgery yêu cầu, không Warning.
            // Phản hồi tệp ở trên giữ nguyên "no-store" (không có form).
            Hosting.NoCacheHeaders.Apply(Response);
            IntegrityFailed = true;
            return Page();
        }
    }
}
