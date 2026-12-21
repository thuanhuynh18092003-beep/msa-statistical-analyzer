using System.Diagnostics;
using System.Globalization;
using System.Text;
using Serilog;

namespace MSA.Analyzer.Web.Hosting;

/// <summary>
/// TASK-032 (ADR-004 §4.5 bước 2, PO-T4, PO-T5): nhật ký tệp bằng Serilog, UTF-8 không BOM, xoay vòng hằng ngày và khi vượt kích thước,
/// giữ 90 ngày. Serilog được thêm như <b>một nhà cung cấp log nữa</b> của Microsoft.Extensions.Logging, nên:
/// <list type="bullet">
/// <item>mức log vẫn theo <c>Logging:LogLevel</c> (Production: <c>Microsoft.AspNetCore</c> và EF Core ở <c>Warning</c>);</item>
/// <item>console (BUG-019) và Windows Event Log (mặc định, mức Warning trở lên) giữ nguyên.</item>
/// </list>
/// Mỗi dòng có thời điểm UTC, mức, category, EventId, <c>CorrelationId</c> (= "Mã yêu cầu" trên trang lỗi). Ứng dụng không log giá trị đo,
/// nội dung tệp, cookie hay token antiforgery.
/// </summary>
public static class FileLogging
{
    /// <summary>
    /// Mẫu một dòng sự kiện. Ngoại lệ không nằm trong mẫu: <see cref="SafeLogFormatter"/> ghi nó ở các dòng sau, thụt đầu dòng
    /// (DEV-FIX-032A, SR-032-03). Tên tệp theo ngày giờ địa phương của máy chủ (<c>msa-yyyyMMdd.log</c>), dấu thời gian trong dòng là UTC.
    /// </summary>
    public const string OutputTemplate =
        "{UtcTimestamp:yyyy-MM-dd HH:mm:ss.fff}Z [{Level:u3}] {SourceContext} {EventId} CorrelationId={CorrelationId} {Message:lj}{NewLine}";

    /// <summary>Thêm sink tệp nếu có <see cref="DeploymentSettings.LogFilePath"/>; trả về false nếu không cấu hình.</summary>
    public static bool AddFileLogging(this ILoggingBuilder logging, DeploymentSettings settings)
    {
        if (settings.LogFilePath is not { } path) return false;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var logger = new LoggerConfiguration()
            // Lọc mức do Microsoft.Extensions.Logging làm (Logging:LogLevel); Serilog nhận mọi thứ được chuyển tới.
            .MinimumLevel.Verbose()
            // SR-032-03 (CWE-117): thoát ký tự xuống dòng/điều khiển trong mọi giá trị thuộc tính và ngoại lệ trước khi ghi tệp.
            .WriteTo.File(new SafeLogFormatter(OutputTemplate, CultureInfo.InvariantCulture), path,
                encoding: new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                rollingInterval: RollingInterval.Day,
                fileSizeLimitBytes: settings.LogFileSizeLimitBytes,
                rollOnFileSizeLimit: true,
                // PO-T5: giữ theo thời gian (90 ngày), không giới hạn số tệp; dung lượng ổ do giám sát (ADR-004 §4.6).
                retainedFileCountLimit: null,
                retainedFileTimeLimit: settings.LogRetention)
            .CreateLogger();
        // Đăng ký thẳng nhà cung cấp (không dùng AddSerilog: phương thức đó thêm bộ lọc Trace riêng cho Serilog, vượt qua Logging:LogLevel).
        logging.Services.AddSingleton<ILoggerProvider>(_ => new Serilog.Extensions.Logging.SerilogLoggerProvider(logger, dispose: true));
        return true;
    }

    /// <summary>
    /// Phạm vi log <c>CorrelationId</c> cho mọi log trong yêu cầu, cùng giá trị "Mã yêu cầu" mà trang lỗi hiển thị
    /// (<c>Activity.Current?.Id ?? TraceIdentifier</c>). Đặt đầu pipeline để bao cả log của <c>UseExceptionHandler</c>.
    /// </summary>
    public static IApplicationBuilder UseCorrelationLogScope(this IApplicationBuilder app)
    {
        var logger = app.ApplicationServices.GetRequiredService<ILoggerFactory>().CreateLogger("MSA.Analyzer.Web.Request");
        return app.Use(async (context, next) =>
        {
            using (logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = CorrelationId(context) }))
                await next(context);
        });
    }

    public static string CorrelationId(HttpContext context) => Activity.Current?.Id ?? context.TraceIdentifier;
}
