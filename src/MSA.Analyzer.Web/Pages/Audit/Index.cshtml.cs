using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using MSA.Analyzer.Core.Auditing;
using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Auditing;
using MSA.Analyzer.Web.Security;

namespace MSA.Analyzer.Web.Pages.Audit;

/// <summary>
/// TASK-035 (ADR-002 §4.6 quy tắc 4): trang Nhật ký kiểm toán, chỉ đọc, cho <c>audit.read</c> (Quản trị, Người phê duyệt).
/// Lọc theo khoảng ngày (UTC), người (chuỗi con tên đăng nhập), nghiên cứu (chuỗi con mã hoặc Id), hành động, kết quả; mới nhất trước;
/// 50 dòng/trang, số trang ngoài khoảng được kẹp. Không có thao tác sửa/xóa. Chỉ có GET (POST trả 405 như mọi trang chỉ có GET).
/// </summary>
public sealed class IndexModel(AuditQueryService audit) : PageModel
{
    [BindProperty(SupportsGet = true)] public string? FromDate { get; set; }
    [BindProperty(SupportsGet = true)] public string? ToDate { get; set; }
    [BindProperty(SupportsGet = true)] public string? UserName { get; set; }
    [BindProperty(SupportsGet = true)] public string? Study { get; set; }
    [BindProperty(SupportsGet = true)] public Guid? StudyId { get; set; }
    [BindProperty(SupportsGet = true)] public string? ActionCode { get; set; }
    [BindProperty(SupportsGet = true)] public string? Outcome { get; set; }
    [BindProperty(SupportsGet = true)] public string? PageNumber { get; set; }

    public PagedResult<AuditEventRow> Events { get; private set; } = null!;
    public string? FilterError { get; private set; }
    public bool HasFilter => FromDate is not null || ToDate is not null || !string.IsNullOrWhiteSpace(UserName) ||
        !string.IsNullOrWhiteSpace(Study) || StudyId is not null || ActionCode is not null || Outcome is not null;

    [RequirePermission(Permissions.AuditRead)]
    public async Task OnGetAsync(CancellationToken ct)
    {
        // Trang có form Đăng xuất (antiforgery) trên thanh trên cùng (BUG-048).
        Hosting.NoCacheHeaders.Apply(Response);
        if (!ModelState.IsValid) FilterError = "Bộ lọc không hợp lệ.";
        var from = ParseDate(FromDate, "Từ ngày");
        var to = ParseDate(ToDate, "Đến ngày");
        if (FilterError is null && from > to) FilterError = "Từ ngày phải trước hoặc bằng Đến ngày.";
        var action = AuditActions.IsKnown(ActionCode) ? ActionCode : null;
        if (FilterError is null && !string.IsNullOrEmpty(ActionCode) && action is null) FilterError = "Hành động không hợp lệ.";
        var outcome = AuditOutcomes.IsKnown(Outcome) ? Outcome : null;
        if (FilterError is null && !string.IsNullOrEmpty(Outcome) && outcome is null) FilterError = "Kết quả không hợp lệ.";
        var page = int.TryParse(PageNumber, NumberStyles.Integer, CultureInfo.InvariantCulture, out var p) ? p : 1;
        Events = FilterError is null
            ? await audit.SearchAsync(new(from, to, UserName, Study, StudyId, action, outcome, page), ct)
            : new([], 0, 1, AuditQueryService.PageSize);
    }

    private DateOnly? ParseDate(string? value, string label)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) return date;
        FilterError ??= $"{label} không hợp lệ.";
        return null;
    }

    public Dictionary<string, string> Route(int page)
    {
        var values = new Dictionary<string, string>();
        void Add(string key, string? value) { if (!string.IsNullOrWhiteSpace(value)) values[key] = value; }
        Add("fromDate", FromDate); Add("toDate", ToDate); Add("userName", UserName); Add("study", Study);
        Add("studyId", StudyId?.ToString()); Add("actionCode", ActionCode); Add("outcome", Outcome);
        values["pageNumber"] = page.ToString(CultureInfo.InvariantCulture);
        return values;
    }
}
