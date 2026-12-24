namespace MSA.Analyzer.Web.Hosting;

/// <summary>
/// BUG-029 / DEV-FIX-034A (BUG-048): header "không lưu đệm" cho trang HTML. Từ TASK-034 mọi trang có bố cục của người đã đăng nhập đều có
/// form Đăng xuất (POST, antiforgery) trên thanh trên cùng; khi sinh token, Antiforgery buộc <c>Cache-Control: no-cache, no-store</c> +
/// <c>Pragma: no-cache</c> và ghi Warning <c>DefaultAntiforgery[8]</c> mỗi lần phải ghi đè một giá trị khác (ví dụ chỉ <c>no-store</c>).
/// Đặt sẵn đúng giá trị đó: phản hồi vẫn không được lưu đệm (no-store), không còn Warning. Giống giá trị của
/// <c>[ResponseCache(NoStore = true, Location = None)]</c> trên các trang tài khoản/quản trị.
/// </summary>
public static class NoCacheHeaders
{
    public const string CacheControl = "no-cache, no-store";
    public const string Pragma = "no-cache";

    public static void Apply(HttpResponse response)
    {
        response.Headers.CacheControl = CacheControl;
        response.Headers.Pragma = Pragma;
    }
}
