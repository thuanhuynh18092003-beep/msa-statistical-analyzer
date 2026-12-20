namespace MSA.Analyzer.Infrastructure.Data.WriteGate;

/// <summary>
/// ADR-003 §4.5.4: chờ cổng ghi quá <c>Database:WriteGate:TimeoutSeconds</c>. Không có gì được ghi và yêu cầu không giữ cổng.
/// Trang hiển thị <see cref="BusyMessage"/> như lỗi nghiệp vụ (giữ dữ liệu trên form); phát hành báo cáo chuyển thành 503 của TASK-026;
/// ngoại lệ chưa được bắt thì lớp chặn cuối trả 503 + <c>Retry-After</c>.
/// </summary>
public sealed class WriteGateTimeoutException(TimeSpan timeout)
    : TimeoutException(BusyMessage)
{
    public const string BusyMessage =
        "Hệ thống đang bận ghi dữ liệu của người dùng khác. Dữ liệu bạn nhập chưa được lưu. Hãy thử lại sau ít giây.";

    /// <summary>Thời gian chờ đã áp dụng.</summary>
    public TimeSpan Timeout { get; } = timeout;
}
