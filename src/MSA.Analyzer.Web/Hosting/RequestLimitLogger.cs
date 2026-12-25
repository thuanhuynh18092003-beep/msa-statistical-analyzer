using System.Text;

namespace MSA.Analyzer.Web.Hosting;

/// <summary>Loại giới hạn máy chủ dùng để từ chối một yêu cầu.</summary>
public enum RequestLimitKind
{
    /// <summary>Số trường của biểu mẫu (<c>FormOptions.ValueCountLimit</c>).</summary>
    FormValueCount,
    /// <summary>Độ dài một giá trị (<c>FormOptions.ValueLengthLimit</c>) hoặc phần đầu multipart của biểu mẫu.</summary>
    FormValueLength,
    /// <summary>Dung lượng thân yêu cầu (<c>MaxRequestBodySize</c> hoặc giới hạn tải lên của ứng dụng).</summary>
    BodySize,
    /// <summary>BUG-018: độ dài tên (khóa) của một trường biểu mẫu (<c>FormOptions.KeyLengthLimit</c>).</summary>
    FormKeyLength,
    /// <summary>TASK-034 (ADR-002 §4.7): vượt giới hạn tần suất/đồng thời (429).</summary>
    RateLimit,
    /// <summary>TASK-039 mục 4: biểu mẫu chứa ký tự không hợp lệ (NUL), 400; không có giá trị giới hạn.</summary>
    FormMalformed
}

/// <summary>
/// BUG-014: ghi một dòng log mức Warning mỗi khi máy chủ từ chối yêu cầu vì vượt giới hạn số trường form (400)
/// hoặc dung lượng (413). Chỉ ghi phương thức, đường dẫn, handler, loại và giá trị giới hạn, Content-Length, Study ID
/// (tham số tuyến) và mã trả về; không bao giờ ghi nội dung form hay dữ liệu đo.
/// Có giới hạn tần suất (mặc định 30 dòng mỗi 60 giây) để việc gửi dồn dập không làm đầy log; số dòng bị bỏ qua
/// được báo ở dòng log kế tiếp.
/// </summary>
public sealed class RequestLimitLogger(ILogger<RequestLimitLogger> logger, TimeProvider time)
{
    public const int MaxEntriesPerWindow = 30;
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(60);
    public static readonly EventId RejectedEvent = new(2701, "RequestLimitRejected");

    private readonly Lock gate = new();
    private DateTimeOffset windowStart = DateTimeOffset.MinValue;
    private int windowCount;
    private long suppressed;

    public void Rejected(HttpContext http, RequestLimitKind kind, long? limit, int statusCode)
    {
        long suppressedBefore;
        lock (gate)
        {
            var now = time.GetUtcNow();
            if (now - windowStart >= Window)
            {
                windowStart = now;
                windowCount = 0;
            }
            if (windowCount >= MaxEntriesPerWindow)
            {
                suppressed++;
                return;
            }
            windowCount++;
            suppressedBefore = suppressed;
            suppressed = 0;
        }

        var request = http.Request;
        // Mẫu log chỉ dùng ký tự ASCII (tiếng Việt không dấu, dạng Khóa=giá trị): log console của Kestrel khi chuyển hướng ra tệp
        // dùng code page OEM của Windows, chữ có dấu bị lỗi mã; dạng này grep/đọc được ổn định trong mọi cấu hình log.
        logger.LogWarning(RejectedEvent,
            "Tu choi yeu cau vuot gioi han may chu: LimitKind={LimitKind} Limit={Limit} Method={Method} Path={Path} " +
            "Handler={Handler} ContentLength={ContentLength} StudyId={StudyId} StatusCode={StatusCode} SuppressedSinceLast={Suppressed}",
            kind, limit?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-",
            Safe(request.Method, 16), Safe(request.Path.Value, 200), Safe(PageHandlerName.Selected(http), 32),
            request.ContentLength?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-",
            Safe(http.GetRouteValue("studyId")?.ToString(), 36), statusCode, suppressedBefore);
    }

    /// <summary>Chỉ giữ chữ/số ASCII và / - _ . &amp; = (chống chèn dòng giả vào log), thay ký tự khác bằng '?', cắt độ dài.</summary>
    public static string Safe(string? value, int maxLength)
    {
        if (string.IsNullOrEmpty(value)) return "-";
        var builder = new StringBuilder(Math.Min(value.Length, maxLength));
        foreach (var c in value)
        {
            if (builder.Length >= maxLength) break;
            builder.Append(char.IsAsciiLetterOrDigit(c) || c is '/' or '-' or '_' or '.' or '&' or '=' ? c : '?');
        }
        return builder.ToString();
    }
}
