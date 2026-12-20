using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.RazorPages.Infrastructure;

namespace MSA.Analyzer.Web.Hosting;

/// <summary>
/// SP-03: header bảo mật cho mọi phản hồi. SP-11: phương thức HTTP ngoài GET/HEAD/POST trả 405.
/// </summary>
public static class SecurityHeaders
{
    /// <summary>
    /// Giai đoạn 1: các trang còn script nội tuyến (Worksheet, Results, Dashboard, form Study, xem trước báo cáo,
    /// <c>onsubmit</c>) và thuộc tính <c>style</c>, nên <c>script-src</c>/<c>style-src</c> còn <c>'unsafe-inline'</c>.
    /// Mọi tài nguyên khác chỉ từ cùng nguồn; không cho nhúng trang vào khung (chống clickjacking).
    /// </summary>
    public const string ContentSecurityPolicy =
        "default-src 'self'; " +
        "script-src 'self' 'unsafe-inline'; " +
        "style-src 'self' 'unsafe-inline'; " +
        "img-src 'self' data:; " +
        "font-src 'self'; " +
        "connect-src 'self'; " +
        "object-src 'none'; " +
        "base-uri 'self'; " +
        "form-action 'self'; " +
        "frame-ancestors 'none'";

    public static readonly string[] AllowedMethods = [HttpMethods.Get, HttpMethods.Head, HttpMethods.Post];

    public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        // Thêm khi bắt đầu gửi phản hồi, vì trang lỗi (UseExceptionHandler) xóa header đã đặt trước đó.
        context.Response.OnStarting(static state =>
        {
            var headers = ((HttpContext)state).Response.Headers;
            headers.ContentSecurityPolicy = ContentSecurityPolicy;
            headers.XContentTypeOptions = "nosniff";
            headers.XFrameOptions = "DENY";
            headers["Referrer-Policy"] = "same-origin";
            headers.Remove("Server");
            return Task.CompletedTask;
        }, context);
        await next(context);
    });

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
