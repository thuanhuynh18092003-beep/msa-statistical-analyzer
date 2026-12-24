namespace MSA.Analyzer.Infrastructure.Entities;

/// <summary>
/// TASK-035 (ADR-002 §4.6): một sự kiện của nhật ký kiểm toán. Bảng chỉ thêm: trigger SQLite chặn UPDATE/DELETE (<c>AuditTriggers</c>),
/// ứng dụng không có API sửa/xóa và không tự xóa (PO-A5). Không có khóa ngoài tới Study/run/tài khoản: sự kiện không bao giờ bị xóa
/// dây chuyền và vẫn đọc được khi đối tượng liên quan thay đổi. Không ghi giá trị đo, nội dung tệp hay mật khẩu.
/// </summary>
public sealed class AuditEvent
{
    public const int UserNameMaxLength = 256;
    public const int OutcomeMaxLength = 10;
    /// <summary>Giới hạn <see cref="Details"/> (JSON) theo ADR-002 §4.6: 4 KB (đếm byte UTF-8).</summary>
    public const int DetailsMaxBytes = 4096;
    public const int ClientIpMaxLength = 64;
    public const int CorrelationIdMaxLength = 128;

    public Guid Id { get; init; }
    /// <summary>Giờ máy chủ, UTC.</summary>
    public DateTime OccurredAtUtc { get; init; }
    /// <summary>Null cho sự kiện hệ thống hoặc đăng nhập thất bại với tên không tồn tại.</summary>
    public string? UserId { get; init; }
    /// <summary>Bản chụp tên đăng nhập tại thời điểm đó.</summary>
    public string UserName { get; init; } = "";
    public string Action { get; init; } = "";
    public string Outcome { get; init; } = "";
    public Guid? StudyId { get; init; }
    /// <summary>Run GR&amp;R/AR&amp;R liên quan.</summary>
    public Guid? RunId { get; init; }
    public long? DatasetVersion { get; init; }
    /// <summary>JSON tóm tắt, tối đa <see cref="DetailsMaxBytes"/> byte.</summary>
    public string Details { get; init; } = "{}";
    public string? ClientIp { get; init; }
    public string CorrelationId { get; init; } = "";
}
