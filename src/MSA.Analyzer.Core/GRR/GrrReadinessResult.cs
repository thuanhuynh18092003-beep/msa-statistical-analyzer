namespace MSA.Analyzer.Core.GRR;

public sealed record GrrReadinessResult(
    int RequiredCombinations,
    int ValidCombinations,
    int MissingCombinations,
    long DatasetVersion,
    Guid ConcurrencyToken,
    IReadOnlyList<string> Issues)
{
    public IReadOnlyList<string> IssueCodes { get; init; } = [];
    public bool IsReady => Issues.Count == 0 && MissingCombinations == 0 && ValidCombinations == RequiredCombinations;
}
