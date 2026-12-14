namespace MSA.Analyzer.Infrastructure.Entities;

/// <summary>Nguyên byte của tệp báo cáo đã phát hành (TASK-026). Tách bảng để truy vấn danh sách không đọc BLOB.</summary>
public sealed class ReportRecordContent
{
    public Guid ReportRecordId { get; set; }
    public byte[] Content { get; set; } = [];
}
