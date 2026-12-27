using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using MSA.Analyzer.Core.Auditing;
using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Entities;
using MSA.Analyzer.Infrastructure.Identity;

namespace MSA.Analyzer.Infrastructure.Auditing;

/// <summary>
/// TASK-035 (ADR-002 §4.6): dựng sự kiện kiểm toán cho người dùng hiện hành (<see cref="ICurrentUser"/>) và yêu cầu hiện hành
/// (<see cref="IAuditRequestContext"/>). Sự kiện nghiệp vụ được <see cref="Add"/> vào <b>cùng</b> <see cref="AnalyzerDbContext"/> của thao tác
/// ghi, trước <c>SaveChanges</c>/commit của giao dịch đó: giao dịch rollback thì không có sự kiện "Success". Không đọc <c>HttpContext</c>.
/// </summary>
public sealed class AuditTrail(ICurrentUser user, IAuditRequestContext request, TimeProvider clock)
{
    /// <summary>Tên ghi cho sự kiện không có người đăng nhập (lệnh dòng lệnh, migration, công cụ).</summary>
    public const string SystemUserName = "system";

    /// <summary>
    /// DEV-FIX-035A: sự kiện do <b>hệ thống</b> ghi thật (migration, lệnh dòng lệnh, công cụ) — không có tài khoản, tên <see cref="SystemUserName"/>
    /// (đúng nguyên văn), không có yêu cầu HTTP (<paramref name="clientIp"/> null) và không phải hành động ghi tên người dùng gõ vào
    /// (<see cref="AuditActions.RecordsTypedUserName"/>). Đăng nhập sai với tên gõ là <c>system</c> (mọi biến thể hoa/thường, khoảng trắng)
    /// không thỏa điều kiện này.
    /// </summary>
    public static bool IsSystemEvent(string? userId, string? userName, string? clientIp, string? action) =>
        userId is null && string.Equals(userName, SystemUserName, StringComparison.Ordinal) && clientIp is null &&
        !AuditActions.RecordsTypedUserName(action);

    /// <summary>Dùng khi dịch vụ được tạo trực tiếp (không qua DI): không có người dùng, không có yêu cầu HTTP.</summary>
    public static AuditTrail Unattended { get; } = new(new NoCurrentUser(), NoAuditRequestContext.Instance, TimeProvider.System);

    private static readonly JsonSerializerOptions Json = new()
    {
        // Giữ chữ tiếng Việt đọc được trong CSDL; ký tự nhạy cảm HTML vẫn được thoát (hiển thị qua Razor còn được mã hóa thêm).
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>Định danh người dùng hiện hành; null khi không có người đăng nhập.</summary>
    public string? UserId => user.IsAuthenticated ? user.UserId : null;

    /// <summary>Bản chụp tên đăng nhập; <see cref="SystemUserName"/> khi không có người đăng nhập.</summary>
    public string UserName => user.IsAuthenticated ? user.UserName ?? user.UserId ?? SystemUserName : SystemUserName;

    public DateTime UtcNow => clock.GetUtcNow().UtcDateTime;

    /// <summary>TASK-044: mã yêu cầu hiện hành (cắt như cột <c>AuditEvents.CorrelationId</c>), "-" khi không có yêu cầu HTTP.</summary>
    public string CorrelationId => Truncate(request.CorrelationId, AuditEvent.CorrelationIdMaxLength) ?? "-";

    /// <summary>
    /// Dựng một sự kiện. <paramref name="userId"/>/<paramref name="userName"/> ghi đè người dùng hiện hành (đăng nhập: người dùng chưa có trong
    /// cookie của yêu cầu; đăng nhập sai với tên không tồn tại: <paramref name="userId"/> null, tên là chuỗi đã nhập).
    /// </summary>
    public AuditEvent Create(string action, string outcome = AuditOutcomes.Success, Guid? studyId = null, Guid? runId = null,
        long? datasetVersion = null, object? details = null, bool overrideUser = false, string? userId = null, string? userName = null)
    {
        if (string.IsNullOrEmpty(action) || action.Length > AuditActions.MaxLength) throw new ArgumentOutOfRangeException(nameof(action), action, null);
        if (!AuditOutcomes.IsKnown(outcome)) throw new ArgumentOutOfRangeException(nameof(outcome), outcome, null);
        return new AuditEvent
        {
            Id = Guid.NewGuid(),
            OccurredAtUtc = UtcNow,
            UserId = overrideUser ? Truncate(userId, AnalyzerDbContext.UserIdMaxLength) : UserId,
            UserName = Truncate(overrideUser ? userName ?? "" : UserName, AuditEvent.UserNameMaxLength) ?? "",
            Action = action,
            Outcome = outcome,
            StudyId = studyId,
            RunId = runId,
            DatasetVersion = datasetVersion,
            Details = SerializeDetails(details),
            ClientIp = Truncate(request.ClientIp, AuditEvent.ClientIpMaxLength),
            CorrelationId = Truncate(request.CorrelationId, AuditEvent.CorrelationIdMaxLength) ?? "-"
        };
    }

    /// <summary>
    /// Thêm sự kiện "Success" vào <paramref name="db"/> (chưa ghi). Nơi gọi đang ở trong giao dịch ghi của thao tác và gọi
    /// <c>SaveChanges</c> + commit sau đó.
    /// </summary>
    public AuditEvent Add(AnalyzerDbContext db, string action, Guid? studyId = null, Guid? runId = null, long? datasetVersion = null,
        object? details = null, string outcome = AuditOutcomes.Success)
    {
        var entry = Create(action, outcome, studyId, runId, datasetVersion, details);
        db.AuditEvents.Add(entry);
        return entry;
    }

    /// <summary>
    /// JSON của phần chi tiết, tối đa <see cref="AuditEvent.DetailsMaxBytes"/> byte UTF-8. Vượt thì thay bằng
    /// <c>{"truncated":true,"originalBytes":n,"partial":"…"}</c> (phần đầu của JSON gốc) để không mất sự kiện.
    /// </summary>
    public static string SerializeDetails(object? details)
    {
        if (details is null) return "{}";
        var json = details as string ?? JsonSerializer.Serialize(details, details.GetType(), Json);
        var bytes = Encoding.UTF8.GetByteCount(json);
        if (bytes <= AuditEvent.DetailsMaxBytes) return json;
        var length = Math.Min(json.Length, AuditEvent.DetailsMaxBytes);
        while (true)
        {
            var partial = json[..length];
            if (partial.Length > 0 && char.IsHighSurrogate(partial[^1])) partial = partial[..^1];
            var wrapped = JsonSerializer.Serialize(new { truncated = true, originalBytes = bytes, partial }, Json);
            if (Encoding.UTF8.GetByteCount(wrapped) <= AuditEvent.DetailsMaxBytes) return wrapped;
            length = length * 3 / 4;
        }
    }

    public static string? Truncate(string? value, int maxLength) =>
        value is null || value.Length <= maxLength ? value : value[..maxLength];
}

/// <summary>Không có yêu cầu HTTP (lệnh dòng lệnh, công cụ, kiểm thử Infrastructure). Tầng Web đăng ký bản đọc từ <c>HttpContext</c>.</summary>
public sealed class NoAuditRequestContext : IAuditRequestContext
{
    public static readonly NoAuditRequestContext Instance = new();
    public string? ClientIp => null;
    public string? CorrelationId => null;
}
