namespace MSA.Analyzer.Core.ARR;

public sealed record AttributeConfidenceInterval(double Lower, double Upper);
public sealed record AttributeMetricIntervals(AttributeConfidenceInterval? CohenKappa,
    AttributeConfidenceInterval? FalseAcceptance, AttributeConfidenceInterval? FalseRejection);
public sealed record AttributeProportion(int Matched, int Total)
{
    public double? Ratio => Total == 0 ? null : (double)Matched / Total;
}

public sealed record AttributeAgreement(int Matched, int Total)
{
    public double? Ratio => Total == 0 ? null : (double)Matched / Total;
    public AttributeConfidenceInterval? Confidence95 => Wilson95();

    private AttributeConfidenceInterval? Wilson95()
    {
        if (Ratio is not double p) return null;
        const double z = 1.959963984540054;
        var adjustment = z * z / Total;
        var center = (p + adjustment / 2) / (1 + adjustment);
        var halfWidth = z * Math.Sqrt((p * (1 - p) + adjustment / 4) / Total) / (1 + adjustment);
        return new(Matched == 0 ? 0 : center - halfWidth, Matched == Total ? 1 : center + halfWidth);
    }
}

public sealed record AttributeConfusionMatrix(int TrueAccept, int FalseAccept, int FalseReject, int TrueReject)
{
    public int Total => TrueAccept + FalseAccept + FalseReject + TrueReject;
    public AttributeProportion FalseAcceptance => new(FalseAccept, FalseAccept + TrueReject);
    public AttributeProportion FalseRejection => new(FalseReject, TrueAccept + FalseReject);
    public AttributeProportion DecisionAgreement => new(TrueAccept + TrueReject, Total);

    public double? CohenKappa
    {
        get
        {
            var expected = (double)(TrueAccept + FalseAccept) * (TrueAccept + FalseReject) +
                (double)(FalseReject + TrueReject) * (FalseAccept + TrueReject);
            var denominator = (double)Total * Total - expected;
            return denominator == 0 ? null : ((double)(TrueAccept + TrueReject) * Total - expected) / denominator;
        }
    }
}

public sealed record AttributeAppraiserResult(string Appraiser, AttributeAgreement Within,
    AttributeAgreement VsStandard, AttributeConfusionMatrix Confusion, AttributeMetricIntervals Intervals);

public sealed record AttributeResult(int Parts, int Trials, int PartsWithStandard,
    IReadOnlyList<AttributeAppraiserResult> Appraisers, AttributeAgreement Between,
    AttributeAgreement AllVsStandard, AttributeConfusionMatrix Confusion, AttributeMetricIntervals Intervals,
    double? FleissKappa, AttributeConfidenceInterval? FleissConfidence95)
{
    public const string AlgorithmVersion = "attribute-agreement-1.1";
    public double? WithinAppraiserAgreement
    {
        get
        {
            var total = Appraisers.Sum(x => x.Within.Total);
            return total == 0 ? null : (double)Appraisers.Sum(x => x.Within.Matched) / total;
        }
    }

    public double? BetweenAppraisersAgreement => Between.Ratio;
    public double? AppraiserVsStandardAgreement => AllVsStandard.Ratio;
    public double? Kappa => Confusion.CohenKappa;
}
