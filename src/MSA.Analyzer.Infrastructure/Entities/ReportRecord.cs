namespace MSA.Analyzer.Infrastructure.Entities;

public sealed class ReportRecord
{
    public Guid Id { get; set; }
    public Guid StudyId { get; set; }
    public int AnalysisResultVersion { get; set; }
    public int ReportVersion { get; set; }
    public DateTime GeneratedAtUtc { get; set; }
    public AnalysisStudy Study { get; set; } = null!;
}
