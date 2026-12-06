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

    public static IApplicationBuilder UseAllowedHttpMethods(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        if (AllowedMethods.Any(method => HttpMethods.Equals(method, context.Request.Method)))
        {
            await next(context);
            return;
        }
        context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
        context.Response.Headers.Allow = string.Join(", ", AllowedMethods);
        context.Response.ContentType = "text/plain; charset=utf-8";
        await context.Response.WriteAsync("Phương thức HTTP không được hỗ trợ.");
    });
}
