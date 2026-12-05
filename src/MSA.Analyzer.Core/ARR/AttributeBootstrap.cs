namespace MSA.Analyzer.Core.ARR;

internal static class AttributeBootstrap
{
    private const int Draws = 2000;
    private const int MinimumParts = 10;

    public static AttributeConfusionMatrix Add(AttributeConfusionMatrix a, AttributeConfusionMatrix b) =>
        new(a.TrueAccept + b.TrueAccept, a.FalseAccept + b.FalseAccept,
            a.FalseReject + b.FalseReject, a.TrueReject + b.TrueReject);

    public static AttributeConfusionMatrix Sum(IEnumerable<AttributeConfusionMatrix> parts) =>
        parts.Aggregate(new AttributeConfusionMatrix(0, 0, 0, 0), Add);

    public static AttributeMetricIntervals Intervals(IReadOnlyList<AttributeConfusionMatrix> parts)
    {
        if (parts.Count < MinimumParts) return new(null, null, null);
        var random = new Random(22022);
        var kappa = new List<double>(Draws);
        var far = new List<double>(Draws);
        var frr = new List<double>(Draws);
        for (var iteration = 0; iteration < Draws; iteration++)
        {
            int ta = 0, fa = 0, fr = 0, tr = 0;
            for (var i = 0; i < parts.Count; i++)
            {
                var part = parts[random.Next(parts.Count)];
                ta += part.TrueAccept;
                fa += part.FalseAccept;
                fr += part.FalseReject;
                tr += part.TrueReject;
            }
            var sample = new AttributeConfusionMatrix(ta, fa, fr, tr);
            Append(kappa, sample.CohenKappa);
            Append(far, sample.FalseAcceptance.Ratio);
            Append(frr, sample.FalseRejection.Ratio);
        }
        return new(Interval(kappa), Interval(far), Interval(frr));
    }

    public static (double? Value, AttributeConfidenceInterval? Confidence) Fleiss(
        IReadOnlyList<(int Accepted, long AgreeingPairs)> parts, int raters, int trials)
    {
        if (raters < 2) return (null, null);
        var decisions = (double)parts.Count * trials * raters;
        var comparisons = decisions * (raters - 1);
        double? Calculate(long yes, long agree)
        {
            if (yes == 0 || yes == decisions) return null;
            var p = yes / decisions;
            var disagreementExpected = 2 * p * (1 - p);
            return 1 - (1 - agree / comparisons) / disagreementExpected;
        }

        var value = Calculate(parts.Sum(x => (long)x.Accepted), parts.Sum(x => x.AgreeingPairs));
        if (value is null || parts.Count < MinimumParts) return (value, null);
        var samples = new List<double>(Draws);
        var random = new Random(22022);
        for (var iteration = 0; iteration < Draws; iteration++)
        {
            long yes = 0, agree = 0;
            for (var i = 0; i < parts.Count; i++)
            {
                var part = parts[random.Next(parts.Count)];
                yes += part.Accepted;
                agree += part.AgreeingPairs;
            }
            Append(samples, Calculate(yes, agree));
        }
        return (value, Interval(samples));
    }

    private static void Append(List<double> samples, double? value)
    {
        if (value.HasValue) samples.Add(value.Value);
    }

    private static AttributeConfidenceInterval? Interval(List<double> samples)
    {
        if (samples.Count < Draws * 0.95) return null;
        samples.Sort();
        double Quantile(double p)
        {
            var index = (samples.Count - 1) * p;
            var lower = (int)index;
            return samples[lower] + (index - lower) * (samples[lower + 1] - samples[lower]);
        }
        return new(Quantile(0.025), Quantile(0.975));
    }
}
