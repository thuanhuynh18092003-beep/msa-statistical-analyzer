using MSA.Analyzer.Core.GRR;

namespace MSA.Analyzer.Tests.GRR;

public sealed class GrrAcceptanceClassificationTests
{
    private readonly GrrAcceptanceClassificationService service = new();

    [Theory]
    [InlineData("CLS-01", null, 5.0, GrrClassificationStatus.NotEvaluated, null, "CLS-NE-MISSING")]
    [InlineData("CLS-02", 0.10, null, GrrClassificationStatus.NotEvaluated, null, "CLS-NE-MISSING")]
    [InlineData("CLS-03", 0.05, 4.999999, GrrClassificationStatus.Failed, 4, "CLS-NDC-LT5")]
    [InlineData("CLS-04", 0.099999, 5.0, GrrClassificationStatus.Passed, 5, "CLS-GRR-LT10")]
    [InlineData("CLS-05", 0.10, 5.0, GrrClassificationStatus.CPassed, 5, "CLS-GRR-10TO30")]
    [InlineData("CLS-06", 0.30, 5.0, GrrClassificationStatus.CPassed, 5, "CLS-GRR-10TO30")]
    [InlineData("CLS-07", 0.300001, 5.0, GrrClassificationStatus.Failed, 5, "CLS-GRR-GT30")]
    [InlineData("CLS-08", 0.099999999, 5.5, GrrClassificationStatus.Passed, 5, "CLS-GRR-LT10")]
    [InlineData("CLS-09", 0.100001, 5.5, GrrClassificationStatus.CPassed, 5, "CLS-GRR-10TO30")]
    [InlineData("CLS-10", 0.299999, 5.5, GrrClassificationStatus.CPassed, 5, "CLS-GRR-10TO30")]
    [InlineData("CLS-11", 0.30, 5.000001, GrrClassificationStatus.CPassed, 5, "CLS-GRR-10TO30")]
    [InlineData("CLS-12", 0.0, 0.0, GrrClassificationStatus.Failed, 0, "CLS-NDC-LT5")]
    public void ApprovedRules_ClassifyRawMetrics(string caseId, double? percent, double? ndcRaw,
        GrrClassificationStatus status, int? ndcInteger, string ruleId)
    {
        var result = service.Classify(new(percent, ndcRaw));
        Assert.Equal(status, result.Status);
        Assert.Equal(ndcInteger, result.NdcInteger);
        Assert.Equal(ruleId, result.RuleId);
        Assert.Equal(status != GrrClassificationStatus.NotEvaluated, result.IsEvaluated);
        Assert.Equal(status == GrrClassificationStatus.CPassed ? "C.Passed" : status.ToString().Replace("NotEvaluated", "Not Evaluated"), result.StatusLabel);
        Assert.False(string.IsNullOrWhiteSpace(caseId));
    }

    [Theory]
    [InlineData(double.NaN, 5.0)]
    [InlineData(double.PositiveInfinity, 5.0)]
    [InlineData(0.10, double.NegativeInfinity)]
    [InlineData(0.10, double.NaN)]
    [InlineData(-0.01, 5.0)]
    [InlineData(1.01, 5.0)]
    [InlineData(0.10, -0.01)]
    [InlineData(0.10, 2147483648.0)]
    public void InvalidMetrics_ReturnNotEvaluated(double percent, double ndcRaw)
    {
        var result = service.Classify(new(percent, ndcRaw));
        Assert.Equal(GrrClassificationStatus.NotEvaluated, result.Status);
        Assert.Equal("CLS-NE-INVALID", result.RuleId);
        Assert.Null(result.NdcInteger);
        Assert.NotEmpty(result.ValidationIssues);
    }

    [Fact]
    public void MissingMetricsAndRepeatEvaluation_AreDeterministic()
    {
        Assert.Equal("CLS-NE-MISSING", service.Classify(null).RuleId);
        var metrics = new GrrClassificationMetrics(0.10, 5.999);
        var first = service.Classify(metrics);
        var second = service.Classify(metrics);
        Assert.Equal(first.Status, second.Status);
        Assert.Equal(first.RuleId, second.RuleId);
        Assert.Equal(first.NdcInteger, second.NdcInteger);
        Assert.Equal(first.ValidationIssues, second.ValidationIssues);
        Assert.Equal(5, first.NdcInteger);
    }
}
