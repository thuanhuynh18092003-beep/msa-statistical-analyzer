using MSA.Analyzer.Core.GRR;
using MSA.Analyzer.Core.Models;
using System.Globalization;

namespace MSA.Analyzer.Tests.GRR;

public sealed class GrrAnovaCalculatorTests
{
    [Fact]
    public void ZeroPartVariation_HasZeroNdcAndFails()
    {
        var result = new GrrAnovaCalculator().Calculate(Benchmark().Select(x => x with { Value = x.Trial }).ToArray());
        Assert.Equal("WITHOUT_INTERACTION", result.SelectedModel);
        Assert.Equal(0, result.Components[5].StandardDeviation);
        Assert.True(result.Components[4].ReportedVariance > 0);
        Assert.True(result.Components[6].ReportedVariance > 0);
        Assert.Equal(1, result.GrrRatio);
        Assert.Equal(0, result.NdcRaw);
        var classification = new GrrAcceptanceClassificationService().Classify(new(result.GrrRatio, result.NdcRaw));
        Assert.Equal(0, classification.NdcInteger);
        Assert.Equal(GrrClassificationStatus.Failed, classification.Status);
    }

    [Fact]
    public void Scaling_PreservesComponentRatios_AndScalesVariancesAndDeviations()
    {
        var calculator = new GrrAnovaCalculator();
        var data = Benchmark();
        var first = calculator.Calculate(data, 0, 16);
        var scaled = calculator.Calculate(data.Select(x => x with { Value = x.Value * 8 }).ToArray(), 0, 128);
        Assert.Equal(first.SelectedModel, scaled.SelectedModel);
        Assert.Equal(first.NdcRaw, scaled.NdcRaw);
        foreach (var (before, after) in first.Components.Zip(scaled.Components))
        {
            Assert.Equal(before.ReportedVariance * 64, after.ReportedVariance);
            Assert.Equal(before.StandardDeviation * 8, after.StandardDeviation);
            Assert.Equal(before.StudyVariation * 8, after.StudyVariation);
            Assert.Equal(before.ContributionRatio, after.ContributionRatio);
            Assert.Equal(before.StudyVariationRatio, after.StudyVariationRatio);
            Assert.Equal(before.ToleranceRatio, after.ToleranceRatio);
        }
    }
    [Theory]
    [InlineData(0.049999, "WITH_INTERACTION")]
    [InlineData(0.05, "WITHOUT_INTERACTION")]
    [InlineData(0.050001, "WITHOUT_INTERACTION")]
    [InlineData(null, null)]
    public void ModelSelection_UsesUnroundedProbability(double? probability, string? expected) =>
        Assert.Equal(expected, GrrAnovaCalculator.SelectModel(probability, 0.05));

    [Fact]
    public void NumericalEdges_ReturnFiniteOrExplicitlyUnavailableMetrics()
    {
        var calculator = new GrrAnovaCalculator();
        var data = Benchmark();
        var zeroRepeat = calculator.Calculate(data.Select(x => x with { Value = x.Value - 2 * (x.Trial - 1) }).ToArray());
        Assert.Equal(0, zeroRepeat.Full[2].PValue);
        Assert.Null(zeroRepeat.Full[2].F);
        Assert.NotNull(zeroRepeat.Full[2].FDiagnostic);
        var additive = calculator.Calculate(data.Select((x, i) => x with { Value = i / 4 }).ToArray());
        Assert.Null(additive.NdcRaw);
        Assert.Null(additive.GrrRatio);
        var invalidLimits = calculator.Calculate(data, 2, 1);
        Assert.Null(invalidLimits.Components[4].ToleranceRatio);
        Assert.True(calculator.Calculate(data, 0, 0.01).Components[4].ToleranceRatio > 1);
        var scaled = calculator.Calculate(data.Select(x => x with { Value = (x.Value - 8.25) * 1e-80 }).ToArray());
        Assert.Equal(calculator.Calculate(data).GrrRatio!.Value, scaled.GrrRatio!.Value, 12);
        var json = System.Text.Json.JsonSerializer.Serialize(zeroRepeat);
        Assert.DoesNotContain("NaN", json);
        Assert.DoesNotContain("Infinity", json);
    }
    private static GrrMeasurement[] Benchmark() =>
        new[] { 6.25, 8.25, 7.75, 9.75, 9.75, 11.75, 12.25, 14.25 }
            .Select((x, i) => new GrrMeasurement($"P{i / 4}", $"O{i / 2 % 2}", i % 2 + 1, x)).ToArray();

    [Fact]
    public void PooledBenchmark_RecalculatesErrorAndMetrics()
    {
        var result = new GrrAnovaCalculator().Calculate(Benchmark());
        Assert.Equal("WITHOUT_INTERACTION", result.SelectedModel);
        Assert.Equal(new[] { 32d, 8, 0.5, 8, 48.5 }, result.Full.Select(x => x.Ss));
        Assert.Equal(new[] { 1, 1, 1, 4, 7 }, result.Full.Select(x => x.Df));
        Assert.Equal(0.25, result.Full[2].F);
        Assert.Equal(1 - (3 / Math.Sqrt(17) - Math.Pow(17, -1.5)) / 2, result.Full[2].PValue!.Value, 12);
        var error = result.Final[2];
        Assert.Equal(8.5, error.Ss);
        Assert.Equal(5, error.Df);
        Assert.Equal(1.7, error.Ms);
        Assert.Equal(5, result.Final[0].DenominatorDf);
        Assert.Equal(32 / 1.7, result.Final[0].F!.Value, 12);
        Assert.Equal(8 / 1.7, result.Final[1].F!.Value, 12);
        Assert.Equal(3.275, result.Components[4].ReportedVariance!.Value, 12);
        Assert.Equal(7.575, result.Components[5].ReportedVariance!.Value, 12);
        Assert.Equal(10.85, result.Components[6].ReportedVariance!.Value, 12);
        Assert.Null(result.Components[4].ToleranceRatio);
        Assert.Equal(Math.Sqrt(3.275 / 10.85), result.GrrRatio!.Value, 12);
        Assert.Equal(1.41 * Math.Sqrt(7.575 / 3.275), result.NdcRaw!.Value, 12);
        Assert.Equal(GrrClassificationStatus.Failed, new GrrAcceptanceClassificationService().Classify(new(result.GrrRatio, result.NdcRaw)).Status);
    }

    [Fact]
    public void Heightgau_MatchesIndependentReference()
    {
        var data = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Heightgau.csv")).Skip(1)
            .Select(line => line.Split(',').Select(field => field.Trim('"')).ToArray()).Select(x => new GrrMeasurement(x[0], x[1],
                int.Parse(x[2], CultureInfo.InvariantCulture), double.Parse(x[3], CultureInfo.InvariantCulture))).ToArray();
        Assert.Equal(90, data.Length);
        var result = new GrrAnovaCalculator().Calculate(data, 0.32, 0.42);
        Assert.Equal("WITH_INTERACTION", result.SelectedModel);
        double[] ss = [0.383783066667, 0.000217488889, 0.0041694, 0.002057333333];
        double[] f = [184.095105611, 0.469468029, 6.755346727];
        double[] p = [7.49221e-16, 0.632779420, 8.41396e-9];
        Assert.Equal(new[] { 9, 2, 18, 60, 89 }, result.Full.Select(x => x.Df));
        for (int i = 0; i < 4; i++) Assert.InRange(Math.Abs(result.Full[i].Ss - ss[i]), 0, 1e-12);
        for (int i = 0; i < 3; i++)
        {
            Assert.InRange(Math.Abs(result.Full[i].F!.Value / f[i] - 1), 0, 1e-8);
            Assert.InRange(Math.Abs(result.Full[i].PValue!.Value / p[i] - 1), 0, 1e-5);
        }
        Assert.True(result.Components[1].WasClamped);
        Assert.Equal(-0.000004096296, result.Components[1].RawVariance!.Value, 12);
        Assert.Equal(0, result.Components[1].ReportedVariance);
        Assert.InRange(result.GrrRatio!.Value, 0.14420, 0.14421);
        Assert.InRange(result.Components[4].ToleranceRatio!.Value, 0.60020, 0.60022);
        var classification = new GrrAcceptanceClassificationService().Classify(new(result.GrrRatio, result.NdcRaw));
        Assert.Equal(9, classification.NdcInteger);
        Assert.Equal(GrrClassificationStatus.CPassed, classification.Status);
    }

    [Fact]
    public void DegenerateAndInvalidInputs_AreHandled()
    {
        var calculator = new GrrAnovaCalculator();
        var data = Benchmark();
        var constant = calculator.Calculate(data.Select(x => x with { Value = 0 }).ToArray());
        Assert.Null(constant.SelectedModel);
        Assert.Null(constant.GrrRatio);
        Assert.Null(constant.NdcRaw);
        Assert.NotEmpty(constant.Warnings);
        Assert.Throws<ArgumentException>(() => calculator.Calculate(data[..^1]));
        Assert.Throws<ArgumentException>(() => calculator.Calculate(data[..^1].Append(data[0]).ToArray()));
        Assert.Throws<ArgumentException>(() => calculator.Calculate(data[..^1].Append(data[^1] with { Value = double.NaN }).ToArray()));
    }

    [Fact]
    public void TranslationScalingRenamingAndReordering_PreserveRatios()
    {
        var calculator = new GrrAnovaCalculator();
        var data = Benchmark();
        var original = calculator.Calculate(data);
        var changed = calculator.Calculate(data.Reverse().Select(x => x with
        { Part = "Part-" + x.Part, Appraiser = "Operator-" + x.Appraiser, Value = 1e10 + 2 * x.Value }).ToArray());
        Assert.Equal(original.SelectedModel, changed.SelectedModel);
        Assert.Equal(original.GrrRatio, changed.GrrRatio);
        Assert.Equal(original.NdcRaw, changed.NdcRaw);
        Assert.Equal(4 * original.Components[4].ReportedVariance, changed.Components[4].ReportedVariance);
    }
}
