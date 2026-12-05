namespace MSA.Analyzer.Core.GRR;

public sealed record GrrClassificationResult(
    GrrClassificationStatus Status,
    int? NdcInteger,
    string RuleId,
    IReadOnlyList<string> ValidationIssues)
{
    public bool IsEvaluated => Status != GrrClassificationStatus.NotEvaluated;
    public string StatusLabel => Status switch
    {
        GrrClassificationStatus.Passed => "Passed",
        GrrClassificationStatus.CPassed => "C.Passed",
        GrrClassificationStatus.Failed => "Failed",
        _ => "Not Evaluated"
    };
}
