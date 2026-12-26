using System.Text.Json;
using MSA.Analyzer.Core.ARR;
using MSA.Analyzer.Core.Qr;
using static MSA.Analyzer.Core.Qr.QrEligibilityOutcome;

namespace MSA.Analyzer.Tests.Task043;

/// <summary>
/// TASK-043 AC-QR-01: <see cref="QrEligibilityService"/> trên đủ fixture QR-PASS-CRITERIA v1.1 §9.3, ở cấu hình mặc định và
/// <c>AllowConditional = true</c>; đúng kết quả và đúng tập mã quy tắc. Chỉ số của bộ tính Core khớp <c>expected_results.json</c>
/// (script độc lập Node, §9.2: GR&amp;R sai số tương đối ≤ 1E−9; AR&amp;R chính xác).
/// </summary>
public sealed class QrEligibilityFixtureTests
{
    /// <summary>§9.3 cột "Mặc định" và "Khi AllowConditional = true" (GR&amp;R), viết thẳng từ đặc tả.</summary>
    public static TheoryData<string, QrEligibilityOutcome, string[], QrEligibilityOutcome, string[]> GrrTable() => new()
    {
        { "G-P1", Eligible, [QrRuleCodes.GrrPass], Eligible, [QrRuleCodes.GrrPass] },
        { "G-P1-T1", Eligible, [QrRuleCodes.GrrPass], Eligible, [QrRuleCodes.GrrPass] },
        { "G-P1-T2", NotEligible, [QrRuleCodes.GrrConditionalDisabled], RequiresConditionalApproval, [QrRuleCodes.GrrConditional] },
        { "G-P1-T3", NotEligible, [QrRuleCodes.GrrToleranceAbove30], NotEligible, [QrRuleCodes.GrrToleranceAbove30] },
        { "G-C1", NotEligible, [QrRuleCodes.GrrConditionalDisabled], RequiresConditionalApproval, [QrRuleCodes.GrrConditional] },
        { "G-HG", NotEligible, [QrRuleCodes.GrrToleranceAbove30], NotEligible, [QrRuleCodes.GrrToleranceAbove30] },
        { "G-N5", NotEligible, [QrRuleCodes.GrrFailed, "CLS-NDC-LT5"], NotEligible, [QrRuleCodes.GrrFailed, "CLS-NDC-LT5"] },
        { "G-NE1", NotEvaluated, [QrRuleCodes.GrrNotEvaluated, "CLS-NE-MISSING"], NotEvaluated, [QrRuleCodes.GrrNotEvaluated, "CLS-NE-MISSING"] },
        { "G-NE2", NotEvaluated, [QrRuleCodes.GrrNotEvaluated, "CLS-NE-MISSING"], NotEvaluated, [QrRuleCodes.GrrNotEvaluated, "CLS-NE-MISSING"] },
    };

    [Theory]
    [MemberData(nameof(GrrTable))]
    public void Grr_Fixture_MatchesSection93(string name, QrEligibilityOutcome byDefault, string[] defaultCodes,
        QrEligibilityOutcome conditional, string[] conditionalCodes)
    {
        var (study, run, _) = QrFixtures.BuildGrr(QrFixtures.Grr(name));
        var d = QrFixtures.Service().EvaluateGrr(study, run);
        Assert.Equal(byDefault, d.Outcome);
        Assert.Equal(defaultCodes, d.RuleCodes);
        Assert.Equal(d.RuleCodes.Count, d.Reasons.Count);
        Assert.All(d.Reasons, r => Assert.False(string.IsNullOrWhiteSpace(r)));
        var c = QrFixtures.Service(allowConditional: true).EvaluateGrr(study, run);
        Assert.Equal(conditional, c.Outcome);
        Assert.Equal(conditionalCodes, c.RuleCodes);
        // Cấu hình mặc định sản phẩm (không bật nhánh AR&R) cho đúng kết quả GR&R như cấu hình kiểm thử §9.3.
        var product = new QrEligibilityService().EvaluateGrr(study, run);
        Assert.Equal(d.Outcome, product.Outcome);
        Assert.Equal(d.RuleCodes, product.RuleCodes);
    }

    [Fact]
    public void Grr_P1_WithRequireTolerance_IsNotEvaluated_TolNa()
    {
        var (study, run, _) = QrFixtures.BuildGrr(QrFixtures.Grr("G-P1"));
        foreach (var allow in new[] { false, true })
        {
            var r = QrFixtures.Service(allow, change: o => o with { Grr = o.Grr with { RequireTolerance = true } }).EvaluateGrr(study, run);
            Assert.Equal(NotEvaluated, r.Outcome);
            Assert.Equal([QrRuleCodes.GrrToleranceMissing], r.RuleCodes);
        }
        // Có LSL/USL thì RequireTolerance không chặn (T1 vẫn Eligible).
        var (s1, r1, _) = QrFixtures.BuildGrr(QrFixtures.Grr("G-P1-T1"));
        Assert.Equal(Eligible, QrFixtures.Service(change: o => o with { Grr = o.Grr with { RequireTolerance = true } }).EvaluateGrr(s1, r1).Outcome);
    }

    [Theory]
    [InlineData("G-HG")]
    [InlineData("G-P1")]
    [InlineData("G-P1-T1")]
    [InlineData("G-P1-T2")]
    [InlineData("G-P1-T3")]
    [InlineData("G-C1")]
    [InlineData("G-N5")]
    [InlineData("G-NE1")]
    [InlineData("G-NE2")]
    public void Grr_CoreMetrics_MatchIndependentReference(string name)
    {
        var c = QrFixtures.Grr(name);
        var (_, run, statistics) = QrFixtures.BuildGrr(c);
        var expected = QrFixtures.Expected.Value.RootElement.GetProperty("grr").GetProperty(c.JsonKey);
        var tolerance = statistics.Components.SingleOrDefault(x => x.Name == "Total GR&R")?.ToleranceRatio;
        AssertRelative(expected, "toleranceRatioGrr", tolerance);
        if (name.StartsWith("G-P1-T", StringComparison.Ordinal))
        {
            Assert.Equal(expected.GetProperty("cls").GetString(), run.Classification!.StatusLabel);
            return; // khóa T1..T3 chỉ có %Tol và nhãn; %GRR/ndc giống G-P1
        }
        AssertRelative(expected, "grrRatio", statistics.GrrRatio);
        AssertRelative(expected, "ndcRaw", statistics.NdcRaw);
        Assert.Equal(expected.GetProperty("cls").GetString(), run.Classification!.StatusLabel);
        Assert.Equal(expected.GetProperty("rule").GetString(), run.Classification.RuleId);
        if (expected.TryGetProperty("ndcInteger", out var ndc)) Assert.Equal(ndc.GetInt32(), run.Classification.NdcInteger);
        Assert.Equal(expected.GetProperty("model").ValueKind == JsonValueKind.Null ? null : expected.GetProperty("model").GetString(),
            statistics.SelectedModel);
    }

    private static void AssertRelative(JsonElement expected, string property, double? actual)
    {
        if (!expected.TryGetProperty(property, out var e)) return;
        if (e.ValueKind == JsonValueKind.Null)
        {
            Assert.Null(actual);
            return;
        }
        Assert.NotNull(actual);
        var x = e.GetDouble();
        Assert.True(Math.Abs(actual.Value - x) <= 1e-9 * Math.Abs(x), $"{property}: mong đợi {x:R}, thực tế {actual:R}");
    }

    /// <summary>§9.3 AR&amp;R (cấu hình kiểm thử <c>Arr.Enabled = true</c>).</summary>
    public static TheoryData<string, QrEligibilityOutcome, string[], QrEligibilityOutcome, string[]> ArrTable() => new()
    {
        { "A-P1", Eligible, [QrRuleCodes.ArrPass], Eligible, [QrRuleCodes.ArrPass] },
        { "A-B1", Eligible, [QrRuleCodes.ArrPass], Eligible, [QrRuleCodes.ArrPass] },
        { "A-B3", Eligible, [QrRuleCodes.ArrPass], Eligible, [QrRuleCodes.ArrPass] },
        { "A-L1", Eligible, [QrRuleCodes.ArrPass], Eligible, [QrRuleCodes.ArrPass] },
        { "A-M1", NotEligible, [QrRuleCodes.ArrConditionalDisabled], RequiresConditionalApproval, [QrRuleCodes.ArrMarginal] },
        { "A-B2", NotEligible, [QrRuleCodes.ArrConditionalDisabled], RequiresConditionalApproval, [QrRuleCodes.ArrMarginal] },
        { "A-F1", NotEligible, [QrRuleCodes.ArrFailAiagTable], NotEligible, [QrRuleCodes.ArrFailAiagTable] },
        { "A-K1", NotEligible, [QrRuleCodes.ArrFailKappa], NotEligible, [QrRuleCodes.ArrFailKappa] },
        { "A-NE1", NotEvaluated, [QrRuleCodes.ArrMetricNotAvailable, QrRuleCodes.ArrKappaNotAvailable],
            NotEvaluated, [QrRuleCodes.ArrMetricNotAvailable, QrRuleCodes.ArrKappaNotAvailable] },
        { "A-NE2", NotEvaluated, [QrRuleCodes.ArrStandardCoverage, QrRuleCodes.ArrDesignTrials, QrRuleCodes.ArrDesignAppraisers,
                QrRuleCodes.ArrMetricNotAvailable, QrRuleCodes.ArrKappaNotAvailable],
            NotEvaluated, [QrRuleCodes.ArrStandardCoverage, QrRuleCodes.ArrDesignTrials, QrRuleCodes.ArrDesignAppraisers,
                QrRuleCodes.ArrMetricNotAvailable, QrRuleCodes.ArrKappaNotAvailable] },
        { "A-NE3", NotEvaluated, [QrRuleCodes.ArrStandardCoverage], NotEvaluated, [QrRuleCodes.ArrStandardCoverage] },
        { "A-NE4", NotEvaluated, [QrRuleCodes.ArrDesignParts], NotEvaluated, [QrRuleCodes.ArrDesignParts] },
    };

    [Theory]
    [MemberData(nameof(ArrTable))]
    public void Arr_Fixture_MatchesSection93(string name, QrEligibilityOutcome byDefault, string[] defaultCodes,
        QrEligibilityOutcome conditional, string[] conditionalCodes)
    {
        var file = QrFixtures.ArrFiles().Single(f => QrFixtures.ArrCaseName(f) == name);
        var (study, run, _) = QrFixtures.BuildArr(file);
        var d = QrFixtures.Service().EvaluateArr(study, run);
        Assert.Equal(byDefault, d.Outcome);
        Assert.Equal(defaultCodes, d.RuleCodes);
        var c = QrFixtures.Service(allowConditional: true).EvaluateArr(study, run);
        Assert.Equal(conditional, c.Outcome);
        Assert.Equal(conditionalCodes, c.RuleCodes);
    }

    /// <summary>
    /// <c>qrDecision</c> trong <c>expected_results.json</c> do script tính với nhánh có điều kiện bật ("RequiresApproval" = <c>QR-A-MARGINAL</c>):
    /// so với cấu hình <c>AllowConditional = true</c>; cấu hình mặc định đổi đúng "RequiresApproval" thành <c>QR-A-COND-DISABLED</c>.
    /// </summary>
    [Fact]
    public void Arr_AllFixtures_MatchExpectedResultsJson()
    {
        var arr = QrFixtures.Expected.Value.RootElement.GetProperty("arr");
        var files = QrFixtures.ArrFiles();
        Assert.Equal(12, files.Count);
        Assert.Equal(arr.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal), files.Select(QrFixtures.ArrCaseName).Order(StringComparer.Ordinal));
        foreach (var file in files)
        {
            var expected = arr.GetProperty(QrFixtures.ArrCaseName(file));
            var (study, run, statistics) = QrFixtures.BuildArr(file);
            var decision = expected.GetProperty("qrDecision");
            var expectedOutcome = decision.GetProperty("decision").GetString() switch
            {
                "Eligible" => Eligible, "RequiresApproval" => RequiresConditionalApproval, "NotEligible" => NotEligible,
                "NotEvaluated" => NotEvaluated, var other => throw new InvalidOperationException(other)
            };
            var expectedCodes = decision.GetProperty("reasons").EnumerateArray().Select(x => x.GetString()!).ToArray();
            var conditional = QrFixtures.Service(allowConditional: true).EvaluateArr(study, run);
            Assert.True(expectedOutcome == conditional.Outcome && expectedCodes.SequenceEqual(conditional.RuleCodes), file);
            var byDefault = QrFixtures.Service().EvaluateArr(study, run);
            if (expectedOutcome == RequiresConditionalApproval)
                Assert.True(byDefault.Outcome == NotEligible && byDefault.RuleCodes.SequenceEqual([QrRuleCodes.ArrConditionalDisabled]), file);
            else
                Assert.True(byDefault.Outcome == conditional.Outcome && byDefault.RuleCodes.SequenceEqual(conditional.RuleCodes), file);

            // Chỉ số Core = script (chính xác, double từ số đếm nguyên).
            Assert.Equal(expected.GetProperty("parts").GetInt32(), statistics.Parts);
            Assert.Equal(expected.GetProperty("trials").GetInt32(), statistics.Trials);
            Assert.Equal(expected.GetProperty("appraisers").GetInt32(), statistics.Appraisers.Count);
            Assert.Equal(expected.GetProperty("partsWithStandard").GetInt32(), statistics.PartsWithStandard);
            AssertScope(expected.GetProperty("system"), statistics.Confusion, file + "/system");
            foreach (var appraiser in expected.GetProperty("perAppraiser").EnumerateObject())
                AssertScope(appraiser.Value, statistics.Appraisers.Single(a => a.Appraiser == appraiser.Name).Confusion, file + "/" + appraiser.Name);
            AssertExact(expected.GetProperty("fleissKappa"), statistics.FleissKappa, file + "/fleiss");
        }
    }

    private static void AssertScope(JsonElement expected, AttributeConfusionMatrix actual, string label)
    {
        var counts = expected.GetProperty("counts");
        Assert.Equal((counts.GetProperty("TA").GetInt32(), counts.GetProperty("FA").GetInt32(), counts.GetProperty("FR").GetInt32(),
            counts.GetProperty("TR").GetInt32()), (actual.TrueAccept, actual.FalseAccept, actual.FalseReject, actual.TrueReject));
        AssertExact(expected.GetProperty("effectiveness"), actual.DecisionAgreement.Ratio, label + "/eff");
        AssertExact(expected.GetProperty("missRate"), actual.FalseAcceptance.Ratio, label + "/miss");
        AssertExact(expected.GetProperty("falseAlarmRate"), actual.FalseRejection.Ratio, label + "/fa");
        AssertExact(expected.GetProperty("cohenKappaVsStandard"), actual.CohenKappa, label + "/kappa");
    }

    private static void AssertExact(JsonElement expected, double? actual, string label)
    {
        if (expected.ValueKind == JsonValueKind.Null) Assert.True(actual is null, label);
        // Fleiss là tổng nhiều phân số nên cho phép sai khác ở chữ số cuối (≤ 1E−12 tương đối); các tỷ lệ khác khớp chính xác.
        else if (label.EndsWith("/fleiss", StringComparison.Ordinal))
            Assert.True(actual is double f && Math.Abs(f - expected.GetDouble()) <= 1e-12 * Math.Abs(expected.GetDouble()), label);
        else Assert.True(actual == expected.GetDouble(), $"{label}: mong đợi {expected.GetDouble():R}, thực tế {actual:R}");
    }

    /// <summary>AC-QR-05: <c>Arr.Enabled = false</c> (mặc định sản phẩm) → mọi run AR&amp;R <c>NotEvaluated</c> <c>QR-A-NE-SPEC</c>.</summary>
    [Fact]
    public void Arr_DisabledByDefault_EveryFixture_IsNotEvaluated_Spec()
    {
        var product = new QrEligibilityService();
        Assert.False(product.Options.Arr.Enabled);
        foreach (var file in QrFixtures.ArrFiles())
        {
            var (study, run, _) = QrFixtures.BuildArr(file);
            foreach (var service in new[] { product, QrFixtures.Service(allowConditional: true, arrEnabled: false) })
            {
                var r = service.EvaluateArr(study, run);
                Assert.Equal(NotEvaluated, r.Outcome);
                Assert.Equal([QrRuleCodes.ArrSpecMissing], r.RuleCodes);
            }
            // Kể cả run lịch sử, Study lưu trữ hay run/Study không tồn tại.
            Assert.Equal(QrRuleCodes.ArrSpecMissing, product.EvaluateArr(study with { IsArchived = true }, run).RuleCodes.Single());
            Assert.Equal(QrRuleCodes.ArrSpecMissing, product.EvaluateArr(study with { EffectiveAnalysisToken = Guid.NewGuid() }, run).RuleCodes.Single());
            Assert.Equal(QrRuleCodes.ArrSpecMissing, product.EvaluateArr(null, null).RuleCodes.Single());
        }
    }
}
