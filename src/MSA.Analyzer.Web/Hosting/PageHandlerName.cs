using System.Globalization;

namespace MSA.Analyzer.Web.Hosting;

/// <summary>
/// DEV-FIX-034A (BUG-046): tên handler mà Razor Pages sẽ chọn cho yêu cầu, tính <b>giống hệt</b>
/// <c>DefaultPageHandlerMethodSelector</c>: giá trị route <c>handler</c> nếu khác rỗng, ngược lại giá trị <b>đầu tiên</b> của tham số
/// query <c>handler</c> (không nối các giá trị bằng dấu phẩy như <c>Query["handler"].ToString()</c>), không có thì <c>null</c>.
/// Dùng chung cho bộ lọc quyền cấp trang, phân loại giới hạn tần suất (tải lên/phân tích) và nhật ký, để
/// <c>?handler=Preview&amp;handler=Preview</c> được xét như <c>?handler=Preview</c>, đúng handler thật sự chạy.
/// </summary>
public static class PageHandlerName
{
    public const string Key = "handler";

    public static string? Selected(HttpContext http)
    {
        var routed = Convert.ToString(http.GetRouteValue(Key), CultureInfo.InvariantCulture);
        if (!string.IsNullOrEmpty(routed)) return routed;
        return http.Request.Query.TryGetValue(Key, out var values) && values.Count > 0 ? values[0] : null;
    }
}
