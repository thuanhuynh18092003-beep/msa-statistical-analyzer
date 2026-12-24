using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Services;

using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Web.Security;

namespace MSA.Analyzer.Web.Pages.Reports;

/// <summary>
/// TASK-026: Lịch sử báo cáo. Lọc theo mã/tên Study, loại, định dạng, khoảng ngày xuất (UTC); mới nhất trước; 20 dòng/trang,
/// số trang ngoài khoảng được kẹp. Hiện cả Study đã lưu trữ (R7). Điểm gắn quyền khi có đăng nhập (TASK-034): <c>study.read</c>.
/// BUG-028: chỉ có GET; POST (có hoặc không có handler) trả 405, không dựng view.
/// </summary>
public sealed partial class IndexModel(ReportVersionService reports) : PageModel
{
    [BindProperty(SupportsGet = true)] public string? Search { get; set; }
    [BindProperty(SupportsGet = true)] public string? Type { get; set; }
    [BindProperty(SupportsGet = true)] public string? Format { get; set; }
    [BindProperty(SupportsGet = true)] public string? FromDate { get; set; }
    [BindProperty(SupportsGet = true)] public string? ToDate { get; set; }
    [BindProperty(SupportsGet = true)] public Guid? StudyId { get; set; }
    [BindProperty(SupportsGet = true)] public Guid? RunId { get; set; }
    [BindProperty(SupportsGet = true)] public string? PageNumber { get; set; }

    public PagedResult<ReportVersionRow> Versions { get; private set; } = null!;
    public string? FilterError { get; private set; }
    public bool HasFilter => !string.IsNullOrWhiteSpace(Search) || Type is not null || Format is not null ||
        FromDate is not null || ToDate is not null || StudyId is not null || RunId is not null;

    [RequirePermission(Permissions.StudyRead)]
    public async Task OnGetAsync(CancellationToken ct)
    {
        // DEV-FIX-034A (BUG-048): trang có form Đăng xuất (antiforgery) trên thanh trên cùng; dùng giá trị Antiforgery yêu cầu.
        Hosting.NoCacheHeaders.Apply(Response);
        var type = ViewModels.ReportVersionDisplay.ParseType(Type);
        var format = ReportVersionService.IsSupportedFormat(Format) ? Format : null;
        var from = ParseDate(FromDate, "Từ ngày");
        var to = ParseDate(ToDate, "Đến ngày");
        if (FilterError is null && from > to) FilterError = "Từ ngày phải trước hoặc bằng Đến ngày.";
        // Không có/không phải số: trang 1. Số vượt phạm vi int: kẹp như số trang ngoài khoảng (âm → trang 1, dương → trang cuối).
        var page = int.TryParse(PageNumber, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var p) ? p
            : PageNumber is { } text && OverflowingNumber().IsMatch(text) ? (text.TrimStart().StartsWith('-') ? 1 : int.MaxValue) : 1;
        Versions = FilterError is null
            ? await reports.SearchAsync(new(Search, type, format, from, to, StudyId, RunId, page), ct)
            : new([], 0, 1, ReportVersionService.PageSize);
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^\s*[+-]?\d+\s*$")]
    private static partial System.Text.RegularExpressions.Regex OverflowingNumber();

    private DateOnly? ParseDate(string? value, string label)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (DateOnly.TryParseExact(value, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var date)) return date;
        FilterError ??= $"{label} không hợp lệ.";
        return null;
    }
}
