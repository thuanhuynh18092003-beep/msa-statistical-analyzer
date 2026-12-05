namespace MSA.Analyzer.Infrastructure.Entities;

public sealed class GrrObservation
{
    public Guid Id { get; set; }
    public Guid StudyId { get; set; }
    public string PartId { get; set; } = string.Empty;
    public string OperatorId { get; set; } = string.Empty;
    public int Trial { get; set; }
    public decimal Measurement { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public AnalysisStudy Study { get; set; } = null!;
}
