using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Entities;

namespace MSA.Analyzer.Infrastructure.Auditing;

/// <summary>Một dòng của trang Nhật ký kiểm toán / thẻ Lịch sử thao tác.</summary>
public sealed record AuditEventRow(Guid Id, DateTime OccurredAtUtc, string? UserId, string UserName, string? DisplayName,
    string Action, string Outcome, Guid? StudyId, string? StudyCode, Guid? RunId, long? DatasetVersion, string Details,
    string? ClientIp, string CorrelationId);

/// <summary>
/// Bộ lọc nhật ký kiểm toán. Ngày lọc theo UTC (cùng quy ước hiển thị thời điểm BUG-012, như Lịch sử báo cáo), <c>ToDate</c> tính cả ngày.
/// <c>User</c>: chuỗi con của tên đăng nhập (không phân biệt hoa thường). <c>Study</c>: chuỗi con của mã nghiên cứu.
/// </summary>
public sealed record AuditQuery(DateOnly? FromDate = null, DateOnly? ToDate = null, string? User = null, string? Study = null,
    Guid? StudyId = null, string? Action = null, string? Outcome = null, int Page = 1);

/// <summary>Tên đăng nhập và tên hiển thị hiện tại của một tài khoản.</summary>
public sealed record UserLabel(string UserName, string DisplayName);

/// <summary>
/// TASK-035 (ADR-002 §4.6 quy tắc 4): đọc nhật ký kiểm toán (chỉ đọc, không có API sửa/xóa) và tra tên người thực hiện từ định danh.
/// Quyền <c>audit.read</c> kiểm ở tầng Web.
/// </summary>
public sealed class AuditQueryService(AnalyzerDbContext db)
{
    public const int PageSize = 50;
    public const int StudyTabSize = 20;
    public const int MaxFilterLength = 100;

    public async Task<PagedResult<AuditEventRow>> SearchAsync(AuditQuery query, CancellationToken ct)
    {
        var rows = Filter(query);
        var total = await rows.CountAsync(ct);
        var pages = total == 0 ? 1 : (total + PageSize - 1) / PageSize;
        var page = Math.Clamp(query.Page, 1, pages);
        var items = await Project(rows.OrderByDescending(x => x.OccurredAtUtc).ThenByDescending(x => x.Id)
            .Skip((page - 1) * PageSize).Take(PageSize)).ToListAsync(ct);
        return new(items, total, page, PageSize);
    }

    /// <summary>Các sự kiện mới nhất của một Study (thẻ "Lịch sử thao tác") và tổng số sự kiện của Study.</summary>
    public async Task<(IReadOnlyList<AuditEventRow> Rows, int Total)> ForStudyAsync(Guid studyId, int take, CancellationToken ct)
    {
        var rows = db.AuditEvents.AsNoTracking().Where(x => x.StudyId == studyId);
        var total = await rows.CountAsync(ct);
        var items = await Project(rows.OrderByDescending(x => x.OccurredAtUtc).ThenByDescending(x => x.Id).Take(take)).ToListAsync(ct);
        return (items, total);
    }

    public IQueryable<AuditEvent> Filter(AuditQuery query)
    {
        var rows = db.AuditEvents.AsNoTracking();
        if (query.FromDate is DateOnly from)
        {
            var start = from.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            rows = rows.Where(x => x.OccurredAtUtc >= start);
        }
        if (query.ToDate is DateOnly to && to < DateOnly.MaxValue)
        {
            var end = to.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            rows = rows.Where(x => x.OccurredAtUtc < end);
        }
        if (Clean(query.User) is string user)
        {
            var pattern = "%" + EscapeLike(user) + "%";
            rows = rows.Where(x => EF.Functions.Like(x.UserName, pattern, "\\"));
        }
        if (query.StudyId is Guid studyId) rows = rows.Where(x => x.StudyId == studyId);
        if (Clean(query.Study) is string study)
        {
            var pattern = "%" + EscapeLike(study) + "%";
            var ids = db.AnalysisStudies.Where(s => EF.Functions.Like(s.Code, pattern, "\\")).Select(s => (Guid?)s.Id);
            rows = rows.Where(x => ids.Contains(x.StudyId));
        }
        if (Clean(query.Action) is string action) rows = rows.Where(x => x.Action == action);
        if (Clean(query.Outcome) is string outcome) rows = rows.Where(x => x.Outcome == outcome);
        return rows;
    }

    /// <summary>Tên của các tài khoản theo định danh (bỏ qua null). Tài khoản không bao giờ bị xóa (khóa mềm), nên thường tra được.</summary>
    public async Task<IReadOnlyDictionary<string, UserLabel>> UserLabelsAsync(IEnumerable<string?> userIds, CancellationToken ct)
    {
        var ids = userIds.Where(x => !string.IsNullOrEmpty(x)).Select(x => x!).Distinct(StringComparer.Ordinal).ToArray();
        if (ids.Length == 0) return new Dictionary<string, UserLabel>(StringComparer.Ordinal);
        var users = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id))
            .Select(u => new { u.Id, u.UserName, u.DisplayName }).ToListAsync(ct);
        return users.ToDictionary(u => u.Id, u => new UserLabel(u.UserName ?? "", u.DisplayName), StringComparer.Ordinal);
    }

    private IQueryable<AuditEventRow> Project(IQueryable<AuditEvent> rows) => rows.Select(x => new AuditEventRow(
        x.Id, x.OccurredAtUtc, x.UserId, x.UserName,
        db.Users.Where(u => u.Id == x.UserId).Select(u => u.DisplayName).FirstOrDefault(),
        x.Action, x.Outcome, x.StudyId,
        db.AnalysisStudies.Where(s => s.Id == x.StudyId).Select(s => s.Code).FirstOrDefault(),
        x.RunId, x.DatasetVersion, x.Details, x.ClientIp, x.CorrelationId));

    private static string? Clean(string? value)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed.Length > MaxFilterLength ? trimmed[..MaxFilterLength] : trimmed;
    }

    private static string EscapeLike(string value) => value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
}
