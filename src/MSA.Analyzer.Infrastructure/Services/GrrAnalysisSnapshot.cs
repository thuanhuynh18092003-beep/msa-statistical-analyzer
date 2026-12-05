using MSA.Analyzer.Core.GRR;

namespace MSA.Analyzer.Infrastructure.Services;

public sealed record GrrAnalysisSnapshot(string Method, int Parts, int Operators, int Trials,
    int ObservationCount, decimal? Lsl, decimal? Usl, string? Unit,
    string SpecificationVersion, GrrResult Statistics, GrrClassificationResult Classification);

public sealed record GrrAnalysisView(Guid Id, int DatasetVersion, DateTime ExecutedAtUtc,
    string AlgorithmVersion, bool IsHistorical, GrrAnalysisSnapshot Snapshot);
