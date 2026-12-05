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
    public StudyConfiguration Configuration { get; set; } = null!;
    public ICollection<ReportRecord> Reports { get; set; } = [];
}
