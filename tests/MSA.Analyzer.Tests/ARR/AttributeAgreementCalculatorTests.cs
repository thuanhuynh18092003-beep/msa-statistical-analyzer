using MSA.Analyzer.Core.ARR;
using MSA.Analyzer.Core.Models;

namespace MSA.Analyzer.Tests.ARR;

public sealed class AttributeAgreementCalculatorTests
{
    [Fact]
    public void FleissAndClusterIntervals_AreDeterministicAndRespectUndefinedMetrics()
    {
        var rows = (from part in Enumerable.Range(1, 20)
                    from trial in Enumerable.Range(1, 2)
                    from rater in Enumerable.Range(1, 3)
                    let standard = part <= 10
                    let decision = rater == 3 && trial == 2 ? !standard : standard
                    select new AttributeAssessment(part.ToString(), rater.ToString(), trial, decision, standard)).ToArray();
        var calculator = new AttributeAgreementCalculator();
        var result = calculator.Calculate(rows);
        var reversed = calculator.Calculate(rows.Reverse().ToArray());
        Assert.Equal(1d / 3, result.FleissKappa!.Value, 12);
        Assert.Equal(2d / 3, result.Kappa!.Value, 12);
        Assert.Equal(1d / 6, result.Confusion.FalseAcceptance.Ratio);
        Assert.Equal(1d / 6, result.Confusion.FalseRejection.Ratio);
        Assert.Equal(result.FleissConfidence95, reversed.FleissConfidence95);
        Assert.Equal(result.Intervals, reversed.Intervals);
        Assert.NotNull(result.FleissConfidence95);
        Assert.NotNull(result.Intervals.CohenKappa);
        Assert.Equal(new AttributeConfidenceInterval(1d / 6, 1d / 6), result.Intervals.FalseAcceptance);
        Assert.Equal(new AttributeConfidenceInterval(1d / 6, 1d / 6), result.Intervals.FalseRejection);

        var single = calculator.Calculate(rows.Select(x => x with { IsAccepted = true, StandardIsAccepted = true }).ToArray());
        Assert.Null(single.FleissKappa);
        Assert.Null(single.Intervals.CohenKappa);
        Assert.Null(single.Intervals.FalseAcceptance);
    }

    [Fact]
    public void BalancedFixture_UsesPartLevelAgreementAndDecisionLevelConfusion()
    {
        var assessments = new[]
        {
            new AttributeAssessment("1", "A", 1, true, true), new("1", "A", 2, true),
            new("1", "B", 1, true), new("1", "B", 2, false),
            new("2", "A", 1, false, false), new("2", "A", 2, false),
            new("2", "B", 1, true), new("2", "B", 2, true),
            new("3", "A", 1, false, false), new("3", "A", 2, true),
            new("3", "B", 1, false), new("3", "B", 2, false)
        };
        var result = new AttributeAgreementCalculator().Calculate(assessments.Reverse().ToArray());

        Assert.Equal(new AttributeAgreement(2, 3), result.Appraisers[0].Within);
        Assert.Equal(new AttributeAgreement(2, 3), result.Appraisers[1].Within);
        Assert.Equal(new AttributeAgreement(2, 3), result.Appraisers[0].VsStandard);
        Assert.Equal(new AttributeAgreement(1, 3), result.Appraisers[1].VsStandard);
        Assert.Equal(new AttributeAgreement(0, 3), result.Between);
        Assert.Equal(new AttributeAgreement(0, 3), result.AllVsStandard);
        Assert.Equal(new AttributeConfusionMatrix(3, 3, 1, 5), result.Confusion);
        Assert.Equal(new AttributeConfusionMatrix(2, 1, 0, 3), result.Appraisers[0].Confusion);
        Assert.Equal(1.0 / 3, result.Kappa!.Value, 12);
        Assert.Equal(3.0 / 8, result.Confusion.FalseAcceptance.Ratio);
        Assert.Equal(1.0 / 4, result.Confusion.FalseRejection.Ratio);
        Assert.Equal(0.2076596008, result.Appraisers[0].Within.Confidence95!.Lower, 9);
        Assert.Equal(0.9385080553, result.Appraisers[0].Within.Confidence95!.Upper, 9);
        Assert.Equal(0, result.Between.Confidence95!.Lower);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, -1)]
    public void PerfectAndReversedBinaryRatings(bool reverse, double expectedKappa)
    {
        var result = new AttributeAgreementCalculator().Calculate([
            new("1", "A", 1, !reverse, true), new("2", "A", 1, reverse, false)
        ]);
        Assert.Equal(expectedKappa, result.Kappa);
        Assert.Null(result.WithinAppraiserAgreement);
        Assert.Null(result.Between.Confidence95);
        Assert.Equal(reverse ? 1 : 0, result.Confusion.FalseAcceptance.Ratio);
        Assert.Equal(reverse ? 1 : 0, result.Confusion.FalseRejection.Ratio);
    }

    [Fact]
    public void MissingAndSingleCategoryStandards_KeepUndefinedMetricsSeparateFromZero()
    {
        var calculator = new AttributeAgreementCalculator();
        var result = calculator.Calculate([new("1", "A", 1, true, true), new("2", "A", 1, false)]);
        Assert.Equal(1, result.PartsWithStandard);
        Assert.Equal(1, result.AllVsStandard.Confidence95!.Upper);
        Assert.Null(result.Kappa);
        Assert.Null(result.Confusion.FalseAcceptance.Ratio);
        Assert.Equal(0, result.Confusion.FalseRejection.Ratio);
        var noStandard = calculator.Calculate([new("1", "A", 1, true)]);
        Assert.Null(noStandard.AllVsStandard.Ratio);
        Assert.Null(noStandard.AllVsStandard.Confidence95);
        Assert.Null(noStandard.Confusion.FalseRejection.Ratio);
    }

    [Fact]
    public void InvalidDesignsAreRejected()
    {
        var calculator = new AttributeAgreementCalculator();
        var row = new AttributeAssessment("1", "A", 1, true, true);
        Assert.Throws<ArgumentException>(() => calculator.Calculate([]));
        Assert.Throws<ArgumentException>(() => calculator.Calculate([row, row]));
        Assert.Throws<ArgumentException>(() => calculator.Calculate([row, row with { Trial = 3 }]));
        Assert.Throws<ArgumentException>(() => calculator.Calculate([row, row with { Part = "2", Appraiser = "B" }]));
        Assert.Throws<ArgumentException>(() => calculator.Calculate([row, row with { Trial = 2, StandardIsAccepted = false }]));
        Assert.Throws<ArgumentException>(() => calculator.Calculate([row with { Part = "" }]));
    }
}
