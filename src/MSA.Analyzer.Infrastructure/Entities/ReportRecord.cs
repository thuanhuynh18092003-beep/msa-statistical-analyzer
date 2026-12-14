namespace MSA.Analyzer.Infrastructure.Entities;

/// <summary>
/// Một phiên bản báo cáo đã phát hành (TASK-026). Bản ghi chỉ thêm: trigger SQLite chặn UPDATE/DELETE.
/// Các cột từ TASK-026 đều nullable để giữ nguyên dòng cũ (trước TASK-026 không có mã nào ghi bảng này).
/// </summary>
public sealed class ReportRecord
{
    public Guid Id { get; set; }
    public Guid StudyId { get; set; }
    /// <summary><c>DatasetVersion</c> của run tại lần chạy.</summary>
    public int AnalysisResultVersion { get; set; }
    /// <summary>Số thứ tự báo cáo trong Study, bắt đầu từ 1, dùng chung PDF và Excel.</summary>
    public int ReportVersion { get; set; }
    public DateTime GeneratedAtUtc { get; set; }
    /// <summary>Mã báo cáo chụp lúc xuất, ví dụ <c>GRR-001-BC003</c>.</summary>
    public string? ReportCode { get; set; }
    /// <summary><c>GRR</c> hoặc <c>ARR</c>.</summary>
    public string? RunKind { get; set; }
    public Guid? RunId { get; set; }
    public string? RunAlgorithmVersion { get; set; }
    public bool? RunWasHistorical { get; set; }
    /// <summary><c>pdf</c> hoặc <c>xlsx</c>.</summary>
    public string? Format { get; set; }
    public string? FileName { get; set; }
    public long? SizeBytes { get; set; }
    /// <summary>SHA-256 hex in hoa của tệp đã phát hành.</summary>
    public string? Sha256 { get; set; }
    public string? LayoutVersion { get; set; }
    /// <summary>Null cho tới khi có đăng nhập (TASK-034/035, quyết định Project Owner 14/12/2026).</summary>
    public string? GeneratedByUserId { get; set; }
    public AnalysisStudy Study { get; set; } = null!;
}
