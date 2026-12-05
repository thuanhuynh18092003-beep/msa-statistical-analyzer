using MSA.Analyzer.Core.Interfaces;
using MSA.Analyzer.Core.Models;

namespace MSA.Analyzer.Core.ARR;

public sealed class AttributeAgreementCalculator : IAttributeAgreementCalculator
{
    public AttributeResult Calculate(IReadOnlyCollection<AttributeAssessment> assessments)
    {
        ArgumentNullException.ThrowIfNull(assessments);
        if (assessments.Count == 0) throw new ArgumentException("Cần ít nhất một đánh giá AR&R.", nameof(assessments));

        var parts = new Dictionary<string, Dictionary<string, Dictionary<int, bool>>>(StringComparer.Ordinal);
        var standards = new Dictionary<string, bool>(StringComparer.Ordinal);
        var appraisers = new SortedSet<string>(StringComparer.Ordinal);
        var trials = new HashSet<int>();
        foreach (var row in assessments)
        {
            if (row is null || string.IsNullOrWhiteSpace(row.Part) || string.IsNullOrWhiteSpace(row.Appraiser) || row.Trial < 1)
                throw new ArgumentException("Khóa mẫu, người đánh giá hoặc lần thử không hợp lệ.", nameof(assessments));

            if (!parts.TryGetValue(row.Part, out var byAppraiser)) parts.Add(row.Part, byAppraiser = new(StringComparer.Ordinal));
            if (!byAppraiser.TryGetValue(row.Appraiser, out var byTrial)) byAppraiser.Add(row.Appraiser, byTrial = new());
            if (!byTrial.TryAdd(row.Trial, row.IsAccepted))
                throw new ArgumentException("Có tổ hợp mẫu, người đánh giá và lần thử bị trùng.", nameof(assessments));

            appraisers.Add(row.Appraiser);
            trials.Add(row.Trial);
            if (row.StandardIsAccepted is bool standard)
            {
                if (standards.TryGetValue(row.Part, out var previous) && previous != standard)
                    throw new ArgumentException("Chuẩn tham chiếu của cùng một mẫu không nhất quán.", nameof(assessments));
                standards[row.Part] = standard;
            }
        }

        if (trials.Max() != trials.Count || (long)parts.Count * appraisers.Count * trials.Count != assessments.Count)
            throw new ArgumentException("Cần bộ dữ liệu chéo cân bằng với lần thử liên tiếp từ 1.", nameof(assessments));

        var appraiserNames = appraisers.ToArray();
        var within = new int[appraiserNames.Length];
        var standardMatches = new int[appraiserNames.Length];
        var matrices = appraiserNames.Select(_ => new List<AttributeConfusionMatrix>()).ToArray();
        var pooled = new List<AttributeConfusionMatrix>();
        var fleiss = new List<(int Accepted, long AgreeingPairs)>();
        var between = 0;
        var allVsStandard = 0;
        foreach (var (part, byAppraiser) in parts.OrderBy(x => x.Key, StringComparer.Ordinal))
        {
            bool? firstDecision = null;
            var unanimous = true;
            var allMatched = true;
            var hasStandard = standards.TryGetValue(part, out var standard);
            var accepted = new int[trials.Count];
            var pooledPart = new AttributeConfusionMatrix(0, 0, 0, 0);
            for (var i = 0; i < appraiserNames.Length; i++)
            {
                var decisions = byAppraiser[appraiserNames[i]];
                var consistent = true;
                var firstTrial = decisions[1];
                var okCount = 0;
                foreach (var (trial, decision) in decisions)
                {
                    firstDecision ??= decision;
                    consistent &= decision == firstTrial;
                    unanimous &= decision == firstDecision;
                    if (decision) { accepted[trial - 1]++; okCount++; }
                }
                if (hasStandard)
                {
                    var ngCount = trials.Count - okCount;
                    var matrix = standard ? new AttributeConfusionMatrix(okCount, 0, ngCount, 0)
                        : new AttributeConfusionMatrix(0, okCount, 0, ngCount);
                    matrices[i].Add(matrix);
                    pooledPart = AttributeBootstrap.Add(pooledPart, matrix);
                }

                if (consistent) within[i]++;
                var matched = consistent && firstTrial == standard;
                if (hasStandard && matched) standardMatches[i]++;
                allMatched &= matched;
            }

            if (unanimous) between++;
            if (hasStandard && allMatched) allVsStandard++;
            if (hasStandard) pooled.Add(pooledPart);
            fleiss.Add((accepted.Sum(), accepted.Sum(ok =>
            {
                var ng = appraiserNames.Length - ok;
                return (long)ok * (ok - 1) + (long)ng * (ng - 1);
            })));
        }

        var details = appraiserNames.Select((name, i) => new AttributeAppraiserResult(name,
            trials.Count >= 2 ? new(within[i], parts.Count) : new(0, 0),
            new(standardMatches[i], standards.Count),
            AttributeBootstrap.Sum(matrices[i]), AttributeBootstrap.Intervals(matrices[i]))).ToArray();
        var (kappa, confidence) = AttributeBootstrap.Fleiss(fleiss, appraiserNames.Length, trials.Count);
        return new(parts.Count, trials.Count, standards.Count, Array.AsReadOnly(details),
            appraiserNames.Length >= 2 ? new(between, parts.Count) : new(0, 0),
            new(allVsStandard, standards.Count),
            AttributeBootstrap.Sum(pooled), AttributeBootstrap.Intervals(pooled), kappa, confidence);
    }
}
