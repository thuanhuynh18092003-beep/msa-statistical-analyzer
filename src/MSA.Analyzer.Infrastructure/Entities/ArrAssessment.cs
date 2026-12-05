namespace MSA.Analyzer.Infrastructure.Entities;

public sealed class ArrAssessment
{
    public Guid StudyId { get; init; }
    public int PartId { get; init; }
    public int AppraiserId { get; init; }
    public int Trial { get; init; }
    public bool IsAccepted { get; set; }
}
