using MSA.Analyzer.Core.Studies;

namespace MSA.Analyzer.Infrastructure.Entities;

public sealed class AnalysisStudy
{
    public Guid Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? ModelCode { get; set; }
    public string? ProcessCode { get; set; }
    public string? ProcessName { get; set; }
    public StudyType Type { get; set; }
    public string? Description { get; set; }
    public StudyStatus Status { get; set; } = StudyStatus.Draft;
    public int DatasetVersion { get; set; } = 1;
    public bool AnalysisOutdated { get; set; }
    public bool IsArchived { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public Guid ConcurrencyToken { get; set; }
    /// <summary>
    /// TASK-039 (ADR-003 §4.1.1): token dữ liệu phân tích do bản mới ghi; null với dòng cũ (không backfill).
    /// Chỉ đọc qua <c>StudyTokens.Effective</c>, chỉ gán trong <c>StudyTokens</c>.
    /// </summary>
    public Guid? AnalysisDataToken { get; set; }
    /// <summary>
    /// TASK-039: giá trị <see cref="ConcurrencyToken"/> tại lần ghi gần nhất của bản mới. Khác <see cref="ConcurrencyToken"/> nghĩa là dòng
    /// đã bị một bên không biết cột mới ghi sau đó (bản cũ khi rollback, công cụ ngoài): token hiệu lực quay về <see cref="ConcurrencyToken"/>.
    /// </summary>
    public Guid? AnalysisDataTokenBase { get; set; }
    /// <summary>TASK-035 (ADR-002 §4.6): người tạo; null với Study tạo trước khi có đăng nhập (không backfill).</summary>
    public string? CreatedByUserId { get; set; }
    /// <summary>TASK-035: người sửa/lưu dữ liệu gần nhất; null cho tới lần sửa đầu sau khi có đăng nhập.</summary>
    public string? UpdatedByUserId { get; set; }
    public StudyConfiguration Configuration { get; set; } = null!;
    public ICollection<ReportRecord> Reports { get; set; } = [];
}
