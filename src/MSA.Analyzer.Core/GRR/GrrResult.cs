namespace MSA.Analyzer.Core.GRR;

public sealed record AnovaRow(string Source, double Ss, int Df, double? Ms,
    double? F = null, double? PValue = null, string? ErrorTerm = null,
    int? DenominatorDf = null, string? FDiagnostic = null);

public sealed record VarianceComponent(string Name, double? RawVariance, double? ReportedVariance,
    bool WasClamped, bool IsIncluded, double? StandardDeviation, double? StudyVariation,
    double? ContributionRatio, double? StudyVariationRatio, double? ToleranceRatio);

public sealed record GrrResult
{
    public const string AlgorithmVersion = "crossed-random-effects-1.1";
    public const string SpecificationVersion = "SPEC-GRR-ANOVA v1.0";
    public double Alpha => 0.05;
    public string? SelectedModel { get; init; }
    public string? SelectionReason { get; init; }
    public IReadOnlyList<AnovaRow> Full { get; init; } = [];
    public IReadOnlyList<AnovaRow> Final { get; init; } = [];
    public IReadOnlyList<VarianceComponent> Components { get; init; } = [];
    public double? GrrRatio { get; init; }
    public double? NdcRaw { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = [];
}
