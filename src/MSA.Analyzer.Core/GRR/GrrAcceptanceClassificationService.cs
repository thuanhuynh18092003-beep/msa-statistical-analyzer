namespace MSA.Analyzer.Core.GRR;

public sealed class GrrAcceptanceClassificationService
{
    public GrrClassificationResult Classify(GrrClassificationMetrics? metrics)
    {
        if (metrics is null || metrics.PercentGageRrRatio is null || metrics.NdcRaw is null)
            return new(GrrClassificationStatus.NotEvaluated, null, "CLS-NE-MISSING", ["Thiếu %GRR hoặc ndcRaw để đánh giá."]);

        var percent = metrics.PercentGageRrRatio.Value;
        var ndcRaw = metrics.NdcRaw.Value;
        var issues = new List<string>();
        if (!double.IsFinite(percent) || percent < 0 || percent > 1)
            issues.Add("%GRR phải là tỷ lệ hữu hạn trong khoảng 0 đến 1.");
        if (!double.IsFinite(ndcRaw) || ndcRaw < 0 || ndcRaw >= (double)int.MaxValue + 1)
            issues.Add("ndcRaw phải là số hữu hạn không âm và có phần nguyên nằm trong phạm vi hỗ trợ.");
        if (issues.Count > 0)
            return new(GrrClassificationStatus.NotEvaluated, null, "CLS-NE-INVALID", issues);

        var ndcInteger = checked((int)Math.Floor(ndcRaw));
        if (ndcInteger < 5)
            return new(GrrClassificationStatus.Failed, ndcInteger, "CLS-NDC-LT5", []);
        if (percent < 0.10)
            return new(GrrClassificationStatus.Passed, ndcInteger, "CLS-GRR-LT10", []);
        if (percent <= 0.30)
            return new(GrrClassificationStatus.CPassed, ndcInteger, "CLS-GRR-10TO30", []);
        return new(GrrClassificationStatus.Failed, ndcInteger, "CLS-GRR-GT30", []);
    }
}
