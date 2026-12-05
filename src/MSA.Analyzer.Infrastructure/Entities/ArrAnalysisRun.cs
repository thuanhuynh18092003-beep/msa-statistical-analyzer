namespace MSA.Analyzer.Infrastructure.Entities;

public sealed class ArrAnalysisRun
{
    public Guid Id { get; init; }
    public Guid StudyId { get; init; }
    public Guid SnapshotToken { get; init; }
    public int DatasetVersion { get; init; }
    public DateTime ExecutedAtUtc { get; init; }
    public string AlgorithmVersion { get; init; } = "";
    public string Payload { get; init; } = "";
}
