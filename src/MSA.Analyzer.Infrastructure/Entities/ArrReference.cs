namespace MSA.Analyzer.Infrastructure.Entities;

public sealed class ArrReference
{
    public Guid StudyId { get; init; }
    public int PartId { get; init; }
    public bool IsAccepted { get; set; }
}
