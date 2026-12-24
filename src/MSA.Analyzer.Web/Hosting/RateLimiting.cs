using System.Globalization;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;

namespace MSA.Analyzer.Web.Hosting;

/// <summary>
/// TASK-034 (ADR-002 §4.7): giới hạn tần suất và kết nối. Mặc định theo bảng §4.7 (đề xuất ban đầu, security-devops đo lại ở TASK-033);
/// mọi số đọc từ <c>RateLimiting:*</c>, giá trị sai thì dừng khi khởi động. Không có khóa tắt giới hạn.
/// </summary>
public sealed record RateLimitSettings
{
    public const string Section = "RateLimiting";
    public int LoginPermitLimit { get; init; } = 10;
    public int LoginWindowSeconds { get; init; } = 300;
    public int UploadConcurrencyPerUser { get; init; } = 1;
    public int UploadPermitsPerMinute { get; init; } = 20;
    public int AnalysisConcurrencyPerUser { get; init; } = 1;
    public int GlobalPermitsPerMinute { get; init; } = 300;
    /// <summary>Số yêu cầu được đọc bỏ thân (<see cref="UploadRequestGuard"/>) cùng lúc trên toàn máy chủ.</summary>
    public int DrainConcurrency { get; init; } = 4;

    public static RateLimitSettings Read(IConfiguration configuration)
    {
        var defaults = new RateLimitSettings();
        int Get(string name, int fallback, int max)
        {
            var key = $"{Section}:{name}";
            var value = configuration[key];
            if (string.IsNullOrWhiteSpace(value)) return fallback;
            if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0 && number <= max) return number;
            throw new InvalidOperationException($"Cấu hình '{key}' = '{value}' không hợp lệ: phải là số nguyên dương tối đa {max}.");
        }
        return new()
        {
            LoginPermitLimit = Get(nameof(LoginPermitLimit), defaults.LoginPermitLimit, 1_000_000),
            LoginWindowSeconds = Get(nameof(LoginWindowSeconds), defaults.LoginWindowSeconds, 86_400),
            UploadConcurrencyPerUser = Get(nameof(UploadConcurrencyPerUser), defaults.UploadConcurrencyPerUser, 10_000),
            UploadPermitsPerMinute = Get(nameof(UploadPermitsPerMinute), defaults.UploadPermitsPerMinute, 1_000_000),
            AnalysisConcurrencyPerUser = Get(nameof(AnalysisConcurrencyPerUser), defaults.AnalysisConcurrencyPerUser, 10_000),
            GlobalPermitsPerMinute = Get(nameof(GlobalPermitsPerMinute), defaults.GlobalPermitsPerMinute, 1_000_000),
            DrainConcurrency = Get(nameof(DrainConcurrency), defaults.DrainConcurrency, 1_000)
        };
    }
}

/// <summary>Loại thao tác chịu giới hạn riêng (ADR-002 §4.7).</summary>
public enum RateLimitedOperation { None, Login, Upload, Analysis }

public static class AnalyzerRateLimiting
{
    private const string NoLimit = "-";

    /// <summary>
    /// Phân loại yêu cầu theo endpoint đã định tuyến: POST đăng nhập; POST <c>Preview</c> (GR&amp;R Worksheet, AR&amp;R Import);
    /// POST <c>Analyze</c> (GR&amp;R, AR&amp;R Worksheet).
    /// </summary>
    public static RateLimitedOperation Classify(HttpContext http)
    {
        if (!HttpMethods.IsPost(http.Request.Method)) return RateLimitedOperation.None;
        var page = http.GetEndpoint()?.Metadata.GetMetadata<PageActionDescriptor>()?.ViewEnginePath;
        if (page is null) return RateLimitedOperation.None;
        // DEV-FIX-034A (BUG-046): đúng handler Razor Pages sẽ chạy (route, rồi giá trị đầu tiên của query), không nối các giá trị lặp.
        var handler = PageHandlerName.Selected(http);
        if (string.Equals(page, "/Account/Login", StringComparison.OrdinalIgnoreCase)) return RateLimitedOperation.Login;
        if (string.Equals(handler, "Preview", StringComparison.OrdinalIgnoreCase) &&
            page is "/GRR/Worksheet" or "/ARR/Import") return RateLimitedOperation.Upload;
        if (string.Equals(handler, "Analyze", StringComparison.OrdinalIgnoreCase) &&
            page is "/GRR/Worksheet" or "/ARR/Worksheet") return RateLimitedOperation.Analysis;
        return RateLimitedOperation.None;
    }

    /// <summary>Khóa phân vùng: UserId nếu đã đăng nhập, ngược lại IP.</summary>
    public static string PartitionKey(HttpContext http) =>
        http.User.Identity?.IsAuthenticated == true && http.User.FindFirstValue(ClaimTypes.NameIdentifier) is { } id
            ? "u:" + id
            : "ip:" + (http.Connection.RemoteIpAddress?.ToString() ?? "unknown");

    /// <summary>
    /// Giới hạn toàn cục áp cho trang Razor và yêu cầu không khớp endpoint; không áp cho tệp tĩnh, <c>/healthz</c> và lần chạy lại để dựng
    /// trang lỗi (nếu không, trang 429 cũng bị giới hạn).
    /// </summary>
    private static bool IsGloballyLimited(HttpContext http)
    {
        if (http.Features.Get<IStatusCodeReExecuteFeature>() is not null || http.Features.Get<IExceptionHandlerFeature>() is not null) return false;
        var endpoint = http.GetEndpoint();
        return endpoint is null || endpoint.Metadata.GetMetadata<PageActionDescriptor>() is not null;
    }

    public static IServiceCollection AddAnalyzerRateLimiting(this IServiceCollection services, RateLimitSettings settings)
    {
        services.AddSingleton(settings);
        services.AddSingleton(new UploadDrainSlots(settings.DrainConcurrency));
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = (context, _) =>
            {
                var http = context.HttpContext;
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                    http.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                http.RequestServices.GetRequiredService<RequestLimitLogger>()
                    .Rejected(http, RequestLimitKind.RateLimit, null, StatusCodes.Status429TooManyRequests);
                return ValueTask.CompletedTask;
            };
            options.GlobalLimiter = PartitionedRateLimiter.CreateChained(
                PartitionedRateLimiter.Create<HttpContext, string>(http => IsGloballyLimited(http)
                    ? RateLimitPartition.GetFixedWindowLimiter("g|" + PartitionKey(http), _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = settings.GlobalPermitsPerMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0, AutoReplenishment = true
                    })
                    : RateLimitPartition.GetNoLimiter(NoLimit)),
                PartitionedRateLimiter.Create<HttpContext, string>(http => Classify(http) switch
                {
                    // Đăng nhập: theo IP (bổ sung cho khóa tài khoản).
                    RateLimitedOperation.Login => RateLimitPartition.GetFixedWindowLimiter(
                        "login|" + (http.Connection.RemoteIpAddress?.ToString() ?? "unknown"), _ => new FixedWindowRateLimiterOptions
                        {
                            PermitLimit = settings.LoginPermitLimit, Window = TimeSpan.FromSeconds(settings.LoginWindowSeconds), QueueLimit = 0,
                            AutoReplenishment = true
                        }),
                    RateLimitedOperation.Upload => RateLimitPartition.GetFixedWindowLimiter("upload-rate|" + PartitionKey(http),
                        _ => new FixedWindowRateLimiterOptions
                        {
                            PermitLimit = settings.UploadPermitsPerMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0, AutoReplenishment = true
                        }),
                    _ => RateLimitPartition.GetNoLimiter(NoLimit)
                }),
                PartitionedRateLimiter.Create<HttpContext, string>(http => Classify(http) switch
                {
                    RateLimitedOperation.Upload => RateLimitPartition.GetConcurrencyLimiter("upload-concurrency|" + PartitionKey(http),
                        _ => new ConcurrencyLimiterOptions { PermitLimit = settings.UploadConcurrencyPerUser, QueueLimit = 0 }),
                    // Phân tích: đồng thời 1 / người; giới hạn toàn hệ thống do AnalysisConcurrencyLimiter (ADR-003, TASK-031) giữ.
                    RateLimitedOperation.Analysis => RateLimitPartition.GetConcurrencyLimiter("analysis-concurrency|" + PartitionKey(http),
                        _ => new ConcurrencyLimiterOptions { PermitLimit = settings.AnalysisConcurrencyPerUser, QueueLimit = 0 }),
                    _ => RateLimitPartition.GetNoLimiter(NoLimit)
                }));
        });
        return services;
    }
}

/// <summary>
/// TASK-034 (ADR-002 §4.7): số chỗ đọc bỏ thân yêu cầu quá cỡ dùng chung toàn máy chủ (mặc định 4). Hết chỗ thì
/// <see cref="UploadRequestGuard"/> trả 413 ngay, không đọc bỏ.
/// </summary>
public sealed class UploadDrainSlots(int capacity)
{
    private int inUse;
    public int Capacity { get; } = capacity;
    public int InUse => Volatile.Read(ref inUse);

    public bool TryEnter()
    {
        while (true)
        {
            var current = Volatile.Read(ref inUse);
            if (current >= Capacity) return false;
            if (Interlocked.CompareExchange(ref inUse, current + 1, current) == current) return true;
        }
    }

    public void Exit() => Interlocked.Decrement(ref inUse);
}
