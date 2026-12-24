using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MSA.Analyzer.Core.Auditing;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Entities;

namespace MSA.Analyzer.Infrastructure.Auditing;

/// <summary>
/// TASK-035 (ADR-002 §4.6 quy tắc 1): ghi sự kiện kiểm toán <b>không</b> gắn với một giao dịch nghiệp vụ, trong giao dịch ghi riêng (cổng ghi
/// ADR-003) trên một <see cref="AnalyzerDbContext"/> riêng (không lẫn thay đổi đang theo dõi của yêu cầu):
/// <list type="bullet">
/// <item><see cref="RecordAsync"/>: thao tác thành công không ghi dữ liệu nghiệp vụ (xuất bảng dữ liệu, tải lại báo cáo, đăng xuất).
/// Lỗi ghi thì ném lại (thao tác không được trả kết quả khi chưa có dấu vết).</item>
/// <item><see cref="TryRecordSecurityAsync"/>: sự kiện <c>Denied</c>/<c>Failed</c> và đăng nhập. Có giới hạn tần suất theo khóa
/// (<see cref="AuditFailureThrottle"/>, giống <c>RequestLimitLogger</c>); không bao giờ ném, lỗi ghi chỉ log Warning.</item>
/// </list>
/// </summary>
public sealed class AuditLog(IServiceScopeFactory scopes, AuditTrail trail, AuditFailureThrottle throttle, ILogger<AuditLog> logger)
{
    public AuditTrail Trail => trail;

    /// <summary>Ghi một sự kiện "Success" của người dùng hiện hành trong giao dịch riêng.</summary>
    public Task RecordAsync(string action, Guid? studyId = null, Guid? runId = null, long? datasetVersion = null, object? details = null,
        CancellationToken ct = default) =>
        WriteAsync(trail.Create(action, AuditOutcomes.Success, studyId, runId, datasetVersion, details), ct);

    /// <summary>
    /// Ghi sự kiện bảo mật (đăng nhập, từ chối truy cập…) ngoài giao dịch nghiệp vụ. <paramref name="throttleKey"/> khác null thì áp giới hạn
    /// tần suất: vượt giới hạn thì bỏ qua, số sự kiện bị bỏ được ghi ở sự kiện kế tiếp cùng khóa (<c>suppressedSinceLast</c>).
    /// <paramref name="overrideUser"/> = true: dùng <paramref name="userId"/>/<paramref name="userName"/> thay người dùng hiện hành.
    /// Trả true nếu đã ghi.
    /// </summary>
    public async Task<bool> TryRecordSecurityAsync(string action, string outcome, string? throttleKey,
        IReadOnlyDictionary<string, object?>? details = null, bool overrideUser = false, string? userId = null, string? userName = null,
        CancellationToken ct = default)
    {
        long suppressed = 0;
        if (throttleKey is not null && !throttle.TryEnter(action + "|" + throttleKey, out suppressed)) return false;
        var payload = new Dictionary<string, object?>(details ?? new Dictionary<string, object?>(), StringComparer.Ordinal);
        if (suppressed > 0) payload["suppressedSinceLast"] = suppressed;
        try
        {
            await WriteAsync(trail.Create(action, outcome, details: payload, overrideUser: overrideUser, userId: userId, userName: userName), ct);
            return true;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "Khong ghi duoc su kien kiem toan {Action} ({Outcome}).", action, outcome);
            return false;
        }
    }

    private async Task WriteAsync(AuditEvent entry, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AnalyzerDbContext>();
        await using var transaction = await db.BeginWriteTransactionAsync(ct);
        db.AuditEvents.Add(entry);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }
}

/// <summary>
/// TASK-035: giới hạn tần suất ghi sự kiện <c>Denied</c>/<c>Failed</c> (mặc định <see cref="MaxEventsPerWindow"/> sự kiện mỗi
/// <see cref="Window"/> cho mỗi khóa = hành động + người dùng hoặc IP), để việc gửi dồn dập không làm phình bảng kiểm toán (bảng không tự xóa,
/// PO-A5). Số khóa theo dõi có trần <see cref="MaxKeys"/>; quá trần thì các khóa mới dùng chung một khóa tràn.
/// </summary>
public sealed class AuditFailureThrottle(TimeProvider time)
{
    public const int MaxEventsPerWindow = 30;
    public const int MaxKeys = 10_000;
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(60);
    private const string OverflowKey = "\u0000overflow";

    private sealed class Bucket
    {
        public DateTimeOffset Start;
        public int Count;
        public long Suppressed;
    }

    private readonly Lock gate = new();
    private readonly Dictionary<string, Bucket> buckets = new(StringComparer.Ordinal);

    /// <summary>Số khóa đang theo dõi (kiểm thử trần bộ nhớ).</summary>
    public int KeyCount { get { lock (gate) return buckets.Count; } }

    /// <summary>True nếu được ghi; <paramref name="suppressedBefore"/> là số sự kiện cùng khóa đã bị bỏ kể từ lần ghi trước.</summary>
    public bool TryEnter(string key, out long suppressedBefore)
    {
        lock (gate)
        {
            var now = time.GetUtcNow();
            if (!buckets.TryGetValue(key, out var bucket))
            {
                if (buckets.Count >= MaxKeys)
                {
                    // Khóa hết cửa sổ bị bỏ (kể cả số bị bỏ qua chưa kịp báo: chấp nhận mất số đếm này để giữ trần bộ nhớ).
                    foreach (var expired in buckets.Where(x => now - x.Value.Start >= Window).Select(x => x.Key).ToList())
                        buckets.Remove(expired);
                }
                if (buckets.Count >= MaxKeys) key = OverflowKey;
                if (!buckets.TryGetValue(key, out bucket))
                {
                    bucket = new Bucket { Start = now };
                    buckets[key] = bucket;
                }
            }
            if (now - bucket.Start >= Window)
            {
                bucket.Start = now;
                bucket.Count = 0;
            }
            if (bucket.Count >= MaxEventsPerWindow)
            {
                bucket.Suppressed++;
                suppressedBefore = 0;
                return false;
            }
            bucket.Count++;
            suppressedBefore = bucket.Suppressed;
            bucket.Suppressed = 0;
            return true;
        }
    }
}
