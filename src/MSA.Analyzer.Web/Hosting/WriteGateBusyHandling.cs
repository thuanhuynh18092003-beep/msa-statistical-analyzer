using MSA.Analyzer.Infrastructure.Data.WriteGate;

namespace MSA.Analyzer.Web.Hosting;

/// <summary>
/// ADR-003 §4.5.4 lớp chặn cuối: <see cref="WriteGateTimeoutException"/> chưa được trang nào xử lý trả <b>503</b> + <c>Retry-After: 5</c>
/// và trang lỗi tiếng Việt (<c>/StatusCode/503</c> qua UseStatusCodePagesWithReExecute), không trả 500. Không có gì được ghi.
/// Đặt ngay sau <c>UseStatusCodePagesWithReExecute</c> để trang trạng thái được dựng lại.
/// </summary>
public static class WriteGateBusyHandling
{
    public const int RetryAfterSeconds = 5;

    public static IApplicationBuilder UseWriteGateBusyHandler(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        try
        {
            await next(context);
        }
        catch (WriteGateTimeoutException e) when (!context.Response.HasStarted)
        {
            context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(WriteGateBusyHandling).FullName!)
                .LogWarning("Yêu cầu {Method} {Path} không ghi được vì hết thời gian chờ cổng ghi ({TimeoutSeconds} s); trả 503.",
                    LogText.Safe(context.Request.Method, 16), LogText.Safe(context.Request.Path.Value), e.Timeout.TotalSeconds);
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            context.Response.Headers.RetryAfter = RetryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
            context.Response.Headers.CacheControl = "no-store";
        }
    });
}
