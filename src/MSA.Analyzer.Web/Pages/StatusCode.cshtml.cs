using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Web.Hosting;
using MSA.Analyzer.Web.Pages.GRR;

using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Web.Security;

namespace MSA.Analyzer.Web.Pages;

/// <summary>
/// Trang thông báo tiếng Việt cho phản hồi lỗi không có nội dung (UseStatusCodePagesWithReExecute).
/// Trang có thể được chạy lại với phương thức POST của yêu cầu gốc, nên không dùng handler và bỏ qua antiforgery;
/// trang không đọc form và không ghi dữ liệu.
/// </summary>
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
[IgnoreAntiforgeryToken]
// TASK-034 (ADR-002 §4.4 mục 1): trang lỗi ẩn danh; không có handler nên khai báo quyền ở cấp lớp.
[Microsoft.AspNetCore.Authorization.AllowAnonymous]
[RequirePermission(Permissions.Anonymous)]
public sealed class StatusCodeModel : PageModel
{
    public sealed record Message(string Title, string Detail, bool DataNotSaved);

    public int Code => RouteData.Values.TryGetValue("statusCode", out var value) &&
        int.TryParse(value?.ToString(), out var code) ? code : Response.StatusCode;

    public bool IsReExecuted => HttpContext.Features.Get<IStatusCodeReExecuteFeature>() is not null;

    public Message Describe()
    {
        var reason = HttpContext.Items.TryGetValue(RequestFailureFilter.ItemKey, out var item) && item is RequestFailureReason r
            ? r : RequestFailureReason.None;
        return (Code, reason) switch
        {
            (400, RequestFailureReason.FormFieldLimit) => new("Biểu mẫu vượt giới hạn số ô dữ liệu",
                $"Biểu mẫu gửi lên có nhiều hơn {WorksheetModel.MaxFormFields - 32:N0} ô dữ liệu, vượt giới hạn của một lần lưu. " +
                "Hãy điều chỉnh cấu hình nghiên cứu hoặc nhập dữ liệu bằng tệp CSV/XLSX.", true),
            // BUG-018: một trường quá dài là nguyên nhân khác với vượt số ô dữ liệu.
            (400, RequestFailureReason.FormValueLength) => new("Biểu mẫu có trường dữ liệu quá dài",
                $"Một trường của biểu mẫu có tên hoặc giá trị dài vượt giới hạn cho phép của máy chủ (tên tối đa " +
                $"{Microsoft.AspNetCore.WebUtilities.FormReader.DefaultKeyLengthLimit:N0} ký tự, giá trị tối đa " +
                $"{Microsoft.AspNetCore.WebUtilities.FormReader.DefaultValueLengthLimit / (1024 * 1024)} MiB). " +
                "Hãy kiểm tra lại nội dung đã nhập hoặc dán vào biểu mẫu.", true),
            // TASK-039 mục 4 (R4-2): NUL trong tên/giá trị biểu mẫu.
            (400, RequestFailureReason.FormMalformed) => new("Biểu mẫu chứa ký tự hoặc dữ liệu không hợp lệ",
                "Biểu mẫu gửi lên có ký tự mà máy chủ không chấp nhận (ví dụ ký tự điều khiển dán từ phần mềm khác). " +
                "Hãy tải lại trang rồi nhập lại dữ liệu, không dán ký tự đặc biệt.", true),
            (413, _) => new("Dữ liệu gửi lên vượt giới hạn dung lượng",
                $"Tệp hoặc biểu mẫu vượt giới hạn cho phép (mỗi lần gửi tối đa {UploadLimits.MaxRequestBytes / (1024 * 1024)} MiB): tệp nhập GR&R tối đa {GrrFileService.MaxBytes / 1_000_000} MB, " +
                $"tệp nhập AR&R tối đa {ArrFileService.MaximumBytes / (1024 * 1024)} MiB. Hãy chọn tệp nhỏ hơn hoặc chia tệp.", true),
            (400, RequestFailureReason.Antiforgery) => new("Phiên làm việc đã hết hạn hoặc biểu mẫu không hợp lệ",
                "Hãy tải lại trang rồi thực hiện lại thao tác.", true),
            (400, _) => new("Yêu cầu không hợp lệ", "Tham số của yêu cầu không hợp lệ. Hãy kiểm tra lại đường dẫn hoặc thao tác.", false),
            (404, _) => new("Không tìm thấy", "Không tìm thấy trang hoặc dữ liệu được yêu cầu. Dữ liệu có thể đã bị lưu trữ hoặc đường dẫn không đúng.", false),
            (405, _) => new("Phương thức không được hỗ trợ", "Phương thức HTTP của yêu cầu không được hỗ trợ.", false),
            // TASK-034 (ADR-002 §4.4, §4.7).
            (403, _) => new("Không có quyền thực hiện thao tác này",
                "Tài khoản của bạn không có quyền xem trang hoặc thực hiện thao tác này. Nếu cần quyền, hãy liên hệ người quản trị hệ thống.", false),
            (429, _) => new("Thao tác quá nhiều lần trong thời gian ngắn",
                "Bạn đã gửi quá nhiều yêu cầu hoặc đang có một thao tác cùng loại chưa xong (tải tệp, phân tích, đăng nhập). " +
                "Hãy chờ một lát rồi thử lại.", true),
            // DEV-FIX-031A (ADR-003 §4.5.4): lớp chặn cuối khi hết thời gian chờ cổng ghi.
            (503, _) => new("Hệ thống đang bận", MSA.Analyzer.Infrastructure.Data.WriteGate.WriteGateTimeoutException.BusyMessage, true),
            _ => new("Không thể xử lý yêu cầu", $"Máy chủ không thể xử lý yêu cầu (mã {Code}). Vui lòng thử lại.", false)
        };
    }
}
