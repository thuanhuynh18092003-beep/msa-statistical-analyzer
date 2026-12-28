using System.Globalization;

namespace MSA.Analyzer.Web.Hosting;

/// <summary>
/// TASK-046 (SPEC-QR-PRINT v1.1 §6): log khi tra cứu tem không thấy (dò mã, hoặc quét tem của CSDL khác). Không ghi nhật ký kiểm toán vì GET chỉ đọc.
/// Hạn mức như <see cref="RequestLimitLogger"/> (30 dòng mỗi 60 giây) nhưng đếm riêng, để dò mã dồn dập không làm mất log khác; số dòng bị bỏ được
/// báo ở dòng kế tiếp. Mã nhập được lọc ký tự (<see cref="RequestLimitLogger.Safe"/>).
/// </summary>
public sealed class LabelLookupLogger(ILogger<LabelLookupLogger> logger, TimeProvider time)
{
    public const int MaxEntriesPerWindow = 30;
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(60);
    public static readonly EventId NotFoundEvent = new(4601, "LabelLookupNotFound");

    private readonly Lock gate = new();
    private DateTimeOffset windowStart = DateTimeOffset.MinValue;
    private int windowCount;
    private long suppressed;

    public void NotFound(HttpContext http, string? code)
    {
        long suppressedBefore;
        lock (gate)
        {
            var now = time.GetUtcNow();
            if (now - windowStart >= Window) (windowStart, windowCount) = (now, 0);
            if (windowCount >= MaxEntriesPerWindow)
            {
                suppressed++;
                return;
            }
            windowCount++;
            (suppressedBefore, suppressed) = (suppressed, 0);
        }
        logger.LogWarning(NotFoundEvent,
            "Tra cuu tem khong thay: Code={Code} CodeLength={CodeLength} User={User} ClientIp={ClientIp} SuppressedSinceLast={Suppressed}",
            RequestLimitLogger.Safe(code, 40), (code?.Length ?? 0).ToString(CultureInfo.InvariantCulture),
            RequestLimitLogger.Safe(http.User.Identity?.Name, 64), http.Connection.RemoteIpAddress?.ToString() ?? "-", suppressedBefore);
    }
}
