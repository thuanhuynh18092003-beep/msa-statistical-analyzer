using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.RazorPages.Infrastructure;

namespace MSA.Analyzer.Web.Hosting;

/// <summary>
/// SP-03: header bảo mật cho mọi phản hồi. SP-11: phương thức HTTP ngoài GET/HEAD/POST trả 405.
/// </summary>
public static class SecurityHeaders
{
    /// <summary>
    /// TASK-036 (ADR-005 §4.1, CSP đích): không còn mã nội tuyến (script theo trang ở <c>wwwroot/js/pages</c>, kiểu ở <c>site.css</c>
    /// và <c>report-preview.css</c>, xác nhận bằng <c>data-confirm</c>), nên <c>script-src</c>/<c>style-src</c> chỉ <c>'self'</c>,
    /// không còn <c>'unsafe-inline'</c>. Chỉ ngoại lệ <c>&lt;script type="application/json"&gt;</c> chứa dữ liệu đã thoát (không thực thi).
    /// Mọi tài nguyên khác chỉ từ cùng nguồn; không cho nhúng trang vào khung (chống clickjacking).
    /// Là hằng số, không có cấu hình để nới lỏng; muốn quay lại thì triển khai lại gói trước (ADR-005 §8).
    /// </summary>
    public const string ContentSecurityPolicy =
        "default-src 'self'; " +
        "script-src 'self'; " +
        "style-src 'self'; " +
        "img-src 'self' data:; " +
        "font-src 'self'; " +
        "connect-src 'self'; " +
        "object-src 'none'; " +
        "base-uri 'self'; " +
        "form-action 'self'; " +
        "frame-ancestors 'none'";

    /// <summary>TASK-036 (ADR-005 §4.3): ứng dụng không dùng camera, micro, vị trí, thanh toán, USB.</summary>
    public const string PermissionsPolicy = "camera=(), microphone=(), geolocation=(), payment=(), usb=()";

    public static readonly string[] AllowedMethods = [HttpMethods.Get, HttpMethods.Head, HttpMethods.Post];

    public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        // Thêm khi bắt đầu gửi phản hồi, vì trang lỗi (UseExceptionHandler) xóa header đã đặt trước đó.
        context.Response.OnStarting(static state =>
        {
            Apply(((HttpContext)state).Response.Headers);
            return Task.CompletedTask;
        }, context);
        await next(context);
    });

    /// <summary>
    /// Đặt header bảo mật (SP-03, ADR-005) lên <paramref name="headers"/>, mỗi header đúng một lần (gán, không thêm), bỏ <c>Server</c>.
    /// TASK-039 mục 3 (R3-4): trang Host sai (<see cref="InvalidHostPage"/>, ngoài pipeline của <see cref="UseSecurityHeaders"/>) dùng chung hàm này.
    /// </summary>
    public static void Apply(IHeaderDictionary headers)
    {
        headers.ContentSecurityPolicy = ContentSecurityPolicy;
        headers.XContentTypeOptions = "nosniff";
        headers.XFrameOptions = "DENY";
        headers["Referrer-Policy"] = "same-origin";
        headers["Permissions-Policy"] = PermissionsPolicy;
        headers.Remove("Server");
    }

    /// <summary>
    /// SP-11: mọi phương thức ngoài GET/HEAD/POST trả 405 kèm nội dung tiếng Việt.
    /// <para>BUG-037 (TASK-032): header <c>Allow</c> liệt kê phương thức mà <b>tài nguyên đích</b> hỗ trợ (RFC 9110 §15.5.6), cùng quy tắc với
    /// phản hồi 405 của POST (<see cref="RejectUnmatchedHandlerAttribute.AllowHeader"/>): trang Razor có handler POST → <c>GET, HEAD, POST</c>;
    /// trang chỉ có GET, tệp tĩnh, <c>/healthz</c>, URL không tồn tại → <c>GET, HEAD</c>. Vì cần endpoint đã khớp, middleware phải đặt
    /// <b>sau</b> <c>UseRouting()</c>.</para>
    /// </summary>
    public static IApplicationBuilder UseAllowedHttpMethods(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        if (AllowedMethods.Any(method => HttpMethods.Equals(method, context.Request.Method)))
        {
            await next(context);
            return;
        }
        context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
        context.Response.Headers.Allow = await AllowHeaderForAsync(context);
        context.Response.ContentType = "text/plain; charset=utf-8";
        await context.Response.WriteAsync("Phương thức HTTP không được hỗ trợ.");
    });

    /// <summary>Header <c>Allow</c> cho endpoint đã khớp của yêu cầu (BUG-037).</summary>
    public static async Task<string> AllowHeaderForAsync(HttpContext context)
    {
        var endpoint = context.GetEndpoint();
        var handlers = endpoint?.Metadata.GetMetadata<CompiledPageActionDescriptor>()?.HandlerMethods;
        if (handlers is null && endpoint?.Metadata.GetMetadata<PageActionDescriptor>() is { } page)
        {
            // Phòng hờ: trang chưa được nạp (endpoint chưa thay bằng bản biên dịch) thì nạp để biết handler.
            var loader = context.RequestServices.GetRequiredService<PageLoader>();
            handlers = (await loader.LoadAsync(page, endpoint.Metadata)).HandlerMethods;
        }
        return RejectUnmatchedHandlerAttribute.AllowHeader(handlers?.Select(h => h.HttpMethod) ?? []);
    }
}
