using System.Globalization;
using System.Text.Json;
using MSA.Analyzer.Core.ARR;
using MSA.Analyzer.Core.GRR;
using MSA.Analyzer.Core.Qr;
using MSA.Analyzer.Core.Studies;
using static MSA.Analyzer.Core.Qr.QrEligibilityOutcome;

namespace MSA.Analyzer.Tests.Task043;

/// <summary>
/// TASK-043 AC-QR-01, AC-QR-02, AC-QR-04: ca đơn vị QR-PASS-CRITERIA v1.1 §9.4 (U-G1..U-G7, U-T1..U-T3, U-K1, S-3, S-6, S-7), ca biên §6
/// và thứ tự quy tắc §3.2/§5.1. Đầu vào đơn vị không bắt buộc thỏa đồng nhất thức ndc–%GRR (§9.4); các trường không nêu lấy giá trị đạt
/// (run hiện hành, thiết kế 10 × 3 × 3, không LSL/USL, Fleiss &gt; 0,75).
/// </summary>
public sealed class QrEligibilityUnitTests
{
    private static readonly Guid StudyId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Token = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly QrStudyState GrrStudy = new(StudyId, StudyType.Grr, false, Token);
    private static readonly QrStudyState ArrStudy = new(StudyId, StudyType.Arr, false, Token);

    /// <summary>Run GR&amp;R đơn vị; phân loại đã lưu = phân loại lại bằng dịch vụ đã duyệt (trừ khi truyền <paramref name="stored"/>).</summary>
    internal static QrGrrRunInput Grr(double? g, double? ndc, double? tolerance = null, decimal? lsl = null, decimal? usl = null,
        GrrClassificationResult? stored = null, int parts = 10, int operators = 3, int trials = 3)
    {
        if (tolerance is not null && lsl is null && usl is null) (lsl, usl) = (0m, 1m);
        var statistics = new GrrResult
        {
            SelectedModel = "WITHOUT_INTERACTION", GrrRatio = g, NdcRaw = ndc,
            Components = [new VarianceComponent("Repeatability", 1, 1, false, true, 1, 6, null, null, null),
                new VarianceComponent("Total GR&R", null, 1, false, true, 1, 6, null, g, tolerance)]
        };
        return new QrGrrRunInput(Guid.NewGuid(), StudyId, Token, GrrResult.AlgorithmVersion, GrrResult.SpecificationVersion, parts, operators,
            trials, lsl, usl, statistics, stored ?? new GrrAcceptanceClassificationService().Classify(new(g, ndc)));
    }

    private static QrEligibilityResult Eval(QrGrrRunInput run, bool allow = false, Func<QrGrrCriteriaOptions, QrGrrCriteriaOptions>? grr = null,
        QrStudyState? study = null) =>
        QrFixtures.Service(allow, change: o => grr is null ? o : o with { Grr = grr(o.Grr) }).EvaluateGrr(study ?? GrrStudy, run);

    private static void Is(QrEligibilityResult r, QrEligibilityOutcome outcome, params string[] codes)
    {
        Assert.Equal(outcome, r.Outcome);
        Assert.Equal(codes, r.RuleCodes);
        Assert.Equal(codes.Select(QrRuleCodes.Describe), r.Reasons);
        Assert.Equal(QrCriteriaFingerprint.CriteriaVersion, r.CriteriaVersion);
        Assert.Matches("^[0-9a-f]{64}$", r.ConfigFingerprint);
    }

    // ---- §9.4 GR&R ----

    [Fact]
    public void U_G1_JustBelow10Percent_IsEligible()
    {
        Is(Eval(Grr(0.0999999, 14.1)), Eligible, QrRuleCodes.GrrPass);
        Is(Eval(Grr(0.0999999, 14.1), allow: true), Eligible, QrRuleCodes.GrrPass);
    }

    [Theory]
    [InlineData(0.10, 14)]   // U-G2
    [InlineData(0.30, 5)]    // U-G3
    public void U_G2_G3_ExactBoundaries_AreConditional(double g, double ndc)
    {
        Is(Eval(Grr(g, ndc)), NotEligible, QrRuleCodes.GrrConditionalDisabled);
        Is(Eval(Grr(g, ndc), allow: true), RequiresConditionalApproval, QrRuleCodes.GrrConditional);
    }

    [Fact]
    public void U_G4_JustAbove30Percent_IsFailed()
    {
        Is(Eval(Grr(0.30000004, 5.1)), NotEligible, QrRuleCodes.GrrFailed, "CLS-GRR-GT30");
        Is(Eval(Grr(0.30000004, 5.1), allow: true), NotEligible, QrRuleCodes.GrrFailed, "CLS-GRR-GT30");
    }

    [Fact]
    public void U_G5_NdcRawBelow5_IsFloored_NotRoundedUp()
    {
        Is(Eval(Grr(0.28, 4.9999)), NotEligible, QrRuleCodes.GrrFailed, "CLS-NDC-LT5");
        Is(Eval(Grr(0.05, 4.9999999999)), NotEligible, QrRuleCodes.GrrFailed, "CLS-NDC-LT5"); // E5
        Is(Eval(Grr(0.05, 5.0)), Eligible, QrRuleCodes.GrrPass);
    }

    [Fact]
    public void U_G6_NullOrNaN_IsNotEvaluated()
    {
        Is(Eval(Grr(null, 14)), NotEvaluated, QrRuleCodes.GrrNotEvaluated, "CLS-NE-MISSING");
        Is(Eval(Grr(0.05, null)), NotEvaluated, QrRuleCodes.GrrNotEvaluated, "CLS-NE-MISSING");
        // NaN/vô cực không phải giá trị bộ tính lưu được (payload chỉ có null): coi là dữ liệu không toàn vẹn (QR-C-05).
        Is(Eval(Grr(double.NaN, 14)), NotEvaluated, QrRuleCodes.Integrity);
        Is(Eval(Grr(0.05, double.PositiveInfinity)), NotEvaluated, QrRuleCodes.Integrity);
        // Ngoài [0; 1] nhưng hữu hạn: phân loại đã duyệt trả CLS-NE-INVALID.
        Is(Eval(Grr(1.5, 14)), NotEvaluated, QrRuleCodes.GrrNotEvaluated, "CLS-NE-INVALID");
    }

    [Fact]
    public void U_G7_StoredClassificationDiffersFromReclassification_IsIntegrity()
    {
        var storedPassed = new GrrClassificationResult(GrrClassificationStatus.Passed, 8, "CLS-GRR-LT10", []);
        var r = Eval(Grr(0.15, 8, stored: storedPassed), allow: true);
        Is(r, NotEvaluated, QrRuleCodes.Integrity);
        Assert.True(r.IsIntegrityFailure);
        // Chỉ khác mã quy tắc hoặc chỉ khác ndc nguyên cũng là không toàn vẹn.
        Is(Eval(Grr(0.05, 20, stored: new(GrrClassificationStatus.Passed, 20, "CLS-GRR-10TO30", []))), NotEvaluated, QrRuleCodes.Integrity);
        Is(Eval(Grr(0.05, 20, stored: new(GrrClassificationStatus.Passed, 19, "CLS-GRR-LT10", []))), NotEvaluated, QrRuleCodes.Integrity);
        Assert.False(Eval(Grr(0.05, 20)).IsIntegrityFailure);
    }

    [Theory]
    [InlineData(0.10, false)]       // U-T1
    [InlineData(0.30, false)]       // U-T2
    [InlineData(0.3000001, true)]   // U-T3
    [InlineData(0.0999999999, null)]
    public void U_T_PassedWithTolerance_Boundaries(double tolerance, bool? aboveThirty)
    {
        var run = Grr(0.05, 20, tolerance);
        if (aboveThirty is null)
        {
            Is(Eval(run), Eligible, QrRuleCodes.GrrPass);
            return;
        }
        if (aboveThirty.Value)
        {
            Is(Eval(run), NotEligible, QrRuleCodes.GrrToleranceAbove30);
            Is(Eval(run, allow: true), NotEligible, QrRuleCodes.GrrToleranceAbove30);
        }
        else
        {
            Is(Eval(run), NotEligible, QrRuleCodes.GrrConditionalDisabled);
            Is(Eval(run, allow: true), RequiresConditionalApproval, QrRuleCodes.GrrConditional);
        }
    }

    /// <summary>AC-QR-02, E7: quyết định theo giá trị thô; giá trị đã làm tròn để hiển thị trùng ngưỡng nhưng kết luận khác.</summary>
    [Fact]
    public void E7_RawValues_NotDisplayRounding()
    {
        var vi = CultureInfo.GetCultureInfo("vi-VN");
        Assert.Equal(0.10.ToString("P4", vi), 0.09999996.ToString("P4", vi));
        Assert.Equal(0.30.ToString("P4", vi), 0.30000004.ToString("P4", vi));
        Is(Eval(Grr(0.09999996, 14.1)), Eligible, QrRuleCodes.GrrPass);
        Is(Eval(Grr(0.30000004, 5.1), allow: true), NotEligible, QrRuleCodes.GrrFailed, "CLS-GRR-GT30");
        // Tương tự cho %Tolerance: 0,09999996 hiển thị "10,0000%" nhưng < 0,10; 0,30000004 hiển thị "30,0000%" nhưng > 0,30.
        Is(Eval(Grr(0.05, 20, 0.09999996)), Eligible, QrRuleCodes.GrrPass);
        Is(Eval(Grr(0.05, 20, 0.30000004), allow: true), NotEligible, QrRuleCodes.GrrToleranceAbove30);
    }

    [Fact]
    public void Design_BelowMinimum_IsNotEligible_AndConfigurable()
    {
        Is(Eval(Grr(0.05, 20, parts: 9)), NotEligible, QrRuleCodes.GrrDesign);
        Is(Eval(Grr(0.05, 20, operators: 1)), NotEligible, QrRuleCodes.GrrDesign);
        Is(Eval(Grr(0.05, 20, trials: 1)), NotEligible, QrRuleCodes.GrrDesign);
        Is(Eval(Grr(0.05, 20, parts: 10, operators: 2, trials: 2)), Eligible, QrRuleCodes.GrrPass);
        Is(Eval(Grr(0.05, 20, parts: 9), grr: g => g with { MinParts = 9 }), Eligible, QrRuleCodes.GrrPass);
        Is(Eval(Grr(0.05, 20, operators: 2), grr: g => g with { MinOperators = 3 }), NotEligible, QrRuleCodes.GrrDesign);
        Is(Eval(Grr(0.05, 20, trials: 2), grr: g => g with { MinTrials = 3 }), NotEligible, QrRuleCodes.GrrDesign);
        // Thiết kế xét sau Failed (QR-G-03 trước QR-G-04) và trước tolerance (QR-G-05).
        Is(Eval(Grr(0.5, 1, parts: 2)), NotEligible, QrRuleCodes.GrrFailed, "CLS-NDC-LT5");
        Is(Eval(Grr(0.05, 20, 0.9, parts: 2)), NotEligible, QrRuleCodes.GrrDesign);
    }

    [Fact]
    public void ToleranceGate_Off_IgnoresTolerance()
    {
        Is(Eval(Grr(0.05, 20, 0.9), grr: g => g with { ToleranceGate = false }), Eligible, QrRuleCodes.GrrPass);
        Is(Eval(Grr(0.05, 20, 0.2), grr: g => g with { ToleranceGate = false }), Eligible, QrRuleCodes.GrrPass);
        Is(Eval(Grr(0.15, 8, 0.9), grr: g => g with { ToleranceGate = false }), NotEligible, QrRuleCodes.GrrConditionalDisabled);
        Is(Eval(Grr(0.15, 8, 0.9), allow: true, grr: g => g with { ToleranceGate = false }), RequiresConditionalApproval, QrRuleCodes.GrrConditional);
        // RequireTolerance độc lập với ToleranceGate.
        Is(Eval(Grr(0.05, 20), grr: g => g with { ToleranceGate = false, RequireTolerance = true }), NotEvaluated, QrRuleCodes.GrrToleranceMissing);
    }

    [Fact]
    public void Tolerance_Consistency_And_Overflow()
    {
        // USL ≤ LSL: không có tolerance hợp lệ (E8), %Tol N/A → không chặn.
        Is(Eval(Grr(0.05, 20, lsl: 1m, usl: 1m)), Eligible, QrRuleCodes.GrrPass);
        Is(Eval(Grr(0.05, 20, lsl: 2m, usl: 1m)), Eligible, QrRuleCodes.GrrPass);
        Is(Eval(Grr(0.05, 20, lsl: null, usl: 1m)), Eligible, QrRuleCodes.GrrPass);
        // LSL/USL hợp lệ mà bộ tính không biểu diễn được %Tol (vượt phạm vi double) → lớn hơn mọi ngưỡng.
        Is(Eval(Grr(0.05, 20, lsl: 0m, usl: 0.0000000000000000000000000001m), allow: true), NotEligible, QrRuleCodes.GrrToleranceAbove30);
        Is(Eval(Grr(0.05, 20, lsl: 0m, usl: 1m), grr: g => g with { ToleranceGate = false }), Eligible, QrRuleCodes.GrrPass);
        // Có %Tol mà payload không có LSL/USL hợp lệ, %Tol âm hoặc không hữu hạn: không toàn vẹn.
        Is(Eval(Grr(0.05, 20, 0.05, lsl: 2m, usl: 1m)), NotEvaluated, QrRuleCodes.Integrity);
        Is(Eval(Grr(0.05, 20, -0.01)), NotEvaluated, QrRuleCodes.Integrity);
        Is(Eval(Grr(0.05, 20, double.NaN)), NotEvaluated, QrRuleCodes.Integrity);
        Is(Eval(Grr(0.05, 20, double.PositiveInfinity)), NotEvaluated, QrRuleCodes.Integrity);
    }

    [Fact]
    public void Payload_Integrity()
    {
        var ok = Grr(0.05, 20, 0.05);
        Is(Eval(ok with { Statistics = null }), NotEvaluated, QrRuleCodes.Integrity);
        Is(Eval(ok with { Classification = null }), NotEvaluated, QrRuleCodes.Integrity);
        Is(Eval(ok with { Statistics = ok.Statistics! with { Components = null! } }), NotEvaluated, QrRuleCodes.Integrity);
        Is(Eval(ok with { Statistics = ok.Statistics! with { Components = [] } }), NotEvaluated, QrRuleCodes.Integrity);
        var total = ok.Statistics!.Components[1];
        Is(Eval(ok with { Statistics = ok.Statistics with { Components = [total, total] } }), NotEvaluated, QrRuleCodes.Integrity);
        Is(Eval(ok with { Statistics = ok.Statistics with { Components = [total, null!] } }), NotEvaluated, QrRuleCodes.Integrity);
        // Not Evaluated không có thành phần nào (G-NE1) vẫn là QR-G-02, không phải không toàn vẹn.
        var ne = Grr(null, null);
        Is(Eval(ne with { Statistics = ne.Statistics! with { Components = [] } }), NotEvaluated, QrRuleCodes.GrrNotEvaluated, "CLS-NE-MISSING");
    }

    // ---- QR-C, S-3, S-6, thứ tự ----

    [Fact]
    public void S3_OldAlgorithmOrSpecification_IsNotEligible_Algo()
    {
        var ok = Grr(0.05, 20);
        Is(Eval(ok with { AlgorithmVersion = "crossed-random-effects-1.0" }), NotEligible, QrRuleCodes.Algorithm);
        Is(Eval(ok with { AlgorithmVersion = "Crossed-Random-Effects-1.1" }), NotEligible, QrRuleCodes.Algorithm);
        Is(Eval(ok with { AlgorithmVersion = "" }), NotEligible, QrRuleCodes.Algorithm);
        Is(Eval(ok with { SpecificationVersion = "SPEC-GRR-ANOVA v1.1" }), NotEligible, QrRuleCodes.Algorithm);
        Is(Eval(ok with { SpecificationVersion = null }), NotEligible, QrRuleCodes.Algorithm);
        Is(Eval(ok with { AlgorithmVersion = AttributeResult.AlgorithmVersion }), NotEligible, QrRuleCodes.Algorithm);
    }

    [Fact]
    public void S6_And_C01_RunMismatch()
    {
        var ok = Grr(0.05, 20);
        Is(Eval(ok, study: ArrStudy), NotEligible, QrRuleCodes.RunMismatch); // S-6: run GR&R gắn với Study AR&R
        Is(Eval(ok with { StudyId = Guid.NewGuid() }), NotEligible, QrRuleCodes.RunMismatch);
        Is(new QrEligibilityService().EvaluateGrr(null, ok), NotEligible, QrRuleCodes.RunMismatch);
        Is(new QrEligibilityService().EvaluateGrr(GrrStudy, null), NotEligible, QrRuleCodes.RunMismatch);
        var arr = UnitArr(new AttributeConfusionMatrix(30, 0, 0, 30));
        Is(QrFixtures.Service().EvaluateArr(GrrStudy, arr), NotEligible, QrRuleCodes.RunMismatch);
        Is(QrFixtures.Service().EvaluateArr(ArrStudy, arr with { StudyId = Guid.NewGuid() }), NotEligible, QrRuleCodes.RunMismatch);
        Is(QrFixtures.Service().EvaluateArr(null, arr), NotEligible, QrRuleCodes.RunMismatch);
    }

    [Fact]
    public void CommonRules_Order_C01_C02_C03_C04_C05_ThenGrr()
    {
        var bad = Grr(0.5, 1, stored: new(GrrClassificationStatus.Passed, 1, "CLS-GRR-LT10", [])) with { Statistics = null };
        var archivedHistorical = GrrStudy with { IsArchived = true, EffectiveAnalysisToken = Guid.NewGuid() };
        Is(Eval(bad with { StudyId = Guid.NewGuid(), AlgorithmVersion = "x" }, study: archivedHistorical), NotEligible, QrRuleCodes.RunMismatch);
        Is(Eval(bad with { AlgorithmVersion = "x" }, study: archivedHistorical), NotEligible, QrRuleCodes.Archived);       // S-2
        Is(Eval(bad with { AlgorithmVersion = "x" }, study: GrrStudy with { EffectiveAnalysisToken = Guid.NewGuid() }),
            NotEligible, QrRuleCodes.Historical);                                                                           // S-1
        Is(Eval(bad with { AlgorithmVersion = "x" }), NotEligible, QrRuleCodes.Algorithm);
        Is(Eval(bad), NotEvaluated, QrRuleCodes.Integrity);
        // QR-G-01 trước QR-G-02/03: Failed đã lưu thành Passed bị bắt là không toàn vẹn.
        Is(Eval(Grr(0.5, 1, stored: new(GrrClassificationStatus.Passed, 1, "CLS-GRR-LT10", []))), NotEvaluated, QrRuleCodes.Integrity);
        // QR-G-05 (TOL-GT30) trước QR-G-08: C.Passed với %Tol > 30 % không thành "có điều kiện" (E9, Heightgau).
        Is(Eval(Grr(0.15, 8, 0.6), allow: true), NotEligible, QrRuleCodes.GrrToleranceAbove30);
        // QR-G-06 trước QR-G-07/08.
        Is(Eval(Grr(0.15, 8), allow: true, grr: g => g with { RequireTolerance = true }), NotEvaluated, QrRuleCodes.GrrToleranceMissing);
    }

    /// <summary>S-7 (E24): đổi <c>Grr.ToleranceGate</c> đổi dấu vân tay; kết quả đã trả (bản ghi cũ) không đổi; lần đánh giá kế tiếp theo cấu hình mới.</summary>
    [Fact]
    public void S7_ChangingToleranceGate_ChangesFingerprint_AndOnlyFutureDecisions()
    {
        var run = Grr(0.05, 20, 0.5);
        var before = QrFixtures.Service().EvaluateGrr(GrrStudy, run);
        var snapshot = JsonSerializer.Serialize(before);
        var after = Eval(run, grr: g => g with { ToleranceGate = false });
        Assert.NotEqual(before.ConfigFingerprint, after.ConfigFingerprint);
        Is(before, NotEligible, QrRuleCodes.GrrToleranceAbove30);
        Is(after, Eligible, QrRuleCodes.GrrPass);
        Assert.Equal(snapshot, JsonSerializer.Serialize(before));
    }

    // ---- AR&R đơn vị ----

    private static QrArrRunInput UnitArr(AttributeConfusionMatrix every, int appraisers = 3, double? fleiss = 0.9, int parts = 20, int trials = 3,
        int? partsWithStandard = null, AttributeConfusionMatrix? system = null, AttributeConfusionMatrix? first = null)
    {
        var none = new AttributeMetricIntervals(null, null, null);
        var list = Enumerable.Range(1, appraisers).Select(i => new AttributeAppraiserResult($"A{i}", new(1, 1), new(1, 1),
            i == 1 && first is not null ? first : every, none)).ToArray();
        var result = new AttributeResult(parts, trials, partsWithStandard ?? parts, list, new(1, 1), new(1, 1), system ?? every, none, fleiss, null);
        return new QrArrRunInput(Guid.NewGuid(), StudyId, Token, AttributeResult.AlgorithmVersion, result);
    }

    private static QrEligibilityResult EvalArr(QrArrRunInput run, bool allow = false, Func<QrArrCriteriaOptions, QrArrCriteriaOptions>? arr = null) =>
        QrFixtures.Service(allow, change: o => arr is null ? o : o with { Arr = arr(o.Arr) }).EvaluateArr(ArrStudy, run);

    /// <summary>U-K1, E12: Cohen = 0,75 chính xác ở mọi phạm vi (FA 4 %) → <c>QR-A-FAIL-KAPPA</c> (so sánh chặt).</summary>
    [Fact]
    public void U_K1_KappaExactly075_IsNotEligible()
    {
        var m = new AttributeConfusionMatrix(72, 0, 3, 5);
        Assert.Equal((double?)0.75, m.CohenKappa);
        Assert.Equal((double?)0.04, m.FalseRejection.Ratio);
        Is(EvalArr(UnitArr(m)), NotEligible, QrRuleCodes.ArrFailKappa);
        Is(EvalArr(UnitArr(m), allow: true), NotEligible, QrRuleCodes.ArrFailKappa);
        Is(EvalArr(UnitArr(m), arr: a => a with { KappaMin = 0.7499999 }), Eligible, QrRuleCodes.ArrPass);
    }

    [Fact]
    public void Arr_Fleiss_StrictGate_And_RequireFleiss()
    {
        var perfect = new AttributeConfusionMatrix(30, 0, 0, 30);
        Is(EvalArr(UnitArr(perfect, fleiss: 0.75)), NotEligible, QrRuleCodes.ArrFailKappa);
        Is(EvalArr(UnitArr(perfect, fleiss: 0.7500004)), Eligible, QrRuleCodes.ArrPass); // E7: "0,7500" khi hiển thị F4
        Is(EvalArr(UnitArr(perfect, fleiss: null)), NotEvaluated, QrRuleCodes.ArrKappaNotAvailable);
        Is(EvalArr(UnitArr(perfect, fleiss: null), arr: a => a with { RequireFleiss = false }), Eligible, QrRuleCodes.ArrPass);
        Is(EvalArr(UnitArr(perfect, fleiss: 0.1), arr: a => a with { RequireFleiss = false }), Eligible, QrRuleCodes.ArrPass);
        Is(EvalArr(UnitArr(perfect, fleiss: double.NaN)), NotEvaluated, QrRuleCodes.Integrity);
    }

    [Fact]
    public void Arr_AiagBands_InclusiveBoundaries()
    {
        var perfect = new AttributeConfusionMatrix(30, 0, 0, 30);
        // Marginal biên: Miss = 1/20 = 0,05; False alarm = 1/10 = 0,10 (bao gồm biên).
        Is(EvalArr(UnitArr(perfect, first: new(30, 1, 0, 19))), NotEligible, QrRuleCodes.ArrConditionalDisabled);
        Is(EvalArr(UnitArr(perfect, first: new(30, 1, 0, 19)), allow: true), RequiresConditionalApproval, QrRuleCodes.ArrMarginal);
        Is(EvalArr(UnitArr(perfect, first: new(9, 0, 1, 30)), allow: true), RequiresConditionalApproval, QrRuleCodes.ArrMarginal);
        // Unacceptable: Miss = 2/20 = 0,10 > 0,05; False alarm = 2/10 = 0,20 > 0,10.
        Is(EvalArr(UnitArr(perfect, first: new(30, 2, 0, 18)), allow: true), NotEligible, QrRuleCodes.ArrFailAiagTable);
        Is(EvalArr(UnitArr(perfect, first: new(8, 0, 2, 30)), allow: true), NotEligible, QrRuleCodes.ArrFailAiagTable);
        // Acceptable biên: Miss = 1/50 = 0,02; False alarm = 1/20 = 0,05.
        Is(EvalArr(UnitArr(perfect, first: new(50, 1, 0, 49))), Eligible, QrRuleCodes.ArrPass);
        Is(EvalArr(UnitArr(perfect, first: new(19, 0, 1, 50))), Eligible, QrRuleCodes.ArrPass);
        // Phạm vi hệ thống kém cũng đủ hạ kết quả.
        Is(EvalArr(UnitArr(perfect, system: new(30, 2, 0, 18)), allow: true), NotEligible, QrRuleCodes.ArrFailAiagTable);
        // Bảng AIAG trước Kappa: Unacceptable và kappa thấp → FAIL-AIAG-TABLE.
        Is(EvalArr(UnitArr(perfect, first: new(30, 2, 0, 18), fleiss: 0.1), allow: true), NotEligible, QrRuleCodes.ArrFailAiagTable);
        // Kappa trước Marginal.
        Is(EvalArr(UnitArr(perfect, first: new(30, 1, 0, 19), fleiss: 0.1), allow: true), NotEligible, QrRuleCodes.ArrFailKappa);
    }

    [Fact]
    public void Arr_CommonRules_And_Integrity()
    {
        var ok = UnitArr(new AttributeConfusionMatrix(30, 0, 0, 30));
        Is(EvalArr(ok), Eligible, QrRuleCodes.ArrPass);
        var svc = QrFixtures.Service();
        Is(svc.EvaluateArr(ArrStudy with { IsArchived = true }, ok), NotEligible, QrRuleCodes.Archived);
        Is(svc.EvaluateArr(ArrStudy with { EffectiveAnalysisToken = Guid.NewGuid() }, ok), NotEligible, QrRuleCodes.Historical);
        Is(svc.EvaluateArr(ArrStudy, ok with { AlgorithmVersion = "attribute-agreement-1.0" }), NotEligible, QrRuleCodes.Algorithm);
        Is(svc.EvaluateArr(ArrStudy, ok with { Statistics = null }), NotEvaluated, QrRuleCodes.Integrity);
        Is(svc.EvaluateArr(ArrStudy, ok with { Statistics = ok.Statistics! with { Appraisers = null! } }), NotEvaluated, QrRuleCodes.Integrity);
        // Gộp mọi lý do N/A, đúng thứ tự QR-A-01..04.
        var empty = new AttributeConfusionMatrix(0, 0, 0, 0);
        Is(EvalArr(UnitArr(empty, appraisers: 1, fleiss: null, parts: 5, trials: 1, partsWithStandard: 0)), NotEvaluated,
            QrRuleCodes.ArrStandardCoverage, QrRuleCodes.ArrDesignParts, QrRuleCodes.ArrDesignTrials, QrRuleCodes.ArrDesignAppraisers,
            QrRuleCodes.ArrMetricNotAvailable, QrRuleCodes.ArrKappaNotAvailable);
        Is(EvalArr(UnitArr(new AttributeConfusionMatrix(30, 0, 0, 30), appraisers: 2), arr: a => a with { MinAppraisers = 3 }),
            NotEvaluated, QrRuleCodes.ArrDesignAppraisers);
    }

    // ---- AC-QR-04: tất định, không ghi ----

    [Fact]
    public void SameInput_SameOutput_InParallel_AndInputsNotMutated()
    {
        var cases = QrFixtures.GrrCases.Select(c => QrFixtures.BuildGrr(c)).ToArray();
        var arr = QrFixtures.ArrFiles().Select(QrFixtures.BuildArr).ToArray();
        var before = cases.Select(c => JsonSerializer.Serialize(c.Run)).Concat(arr.Select(a => JsonSerializer.Serialize(a.Run))).ToArray();
        var service = QrFixtures.Service(allowConditional: true);
        string Signature(QrEligibilityResult r) => $"{r.Outcome}|{string.Join(",", r.RuleCodes)}|{string.Join("|", r.Reasons)}|{r.CriteriaVersion}|{r.ConfigFingerprint}";
        var first = cases.Select(c => Signature(service.EvaluateGrr(c.Study, c.Run))).Concat(arr.Select(a => Signature(service.EvaluateArr(a.Study, a.Run)))).ToArray();
        var again = new string[50][];
        Parallel.For(0, again.Length, i =>
        {
            var fresh = QrFixtures.Service(allowConditional: true);
            again[i] = cases.Select(c => Signature((i % 2 == 0 ? service : fresh).EvaluateGrr(c.Study, c.Run)))
                .Concat(arr.Select(a => Signature((i % 2 == 0 ? service : fresh).EvaluateArr(a.Study, a.Run)))).ToArray();
        });
        Assert.All(again, x => Assert.Equal(first, x));
        Assert.Equal(before, cases.Select(c => JsonSerializer.Serialize(c.Run)).Concat(arr.Select(a => JsonSerializer.Serialize(a.Run))).ToArray());
    }

    [Fact]
    public void ResultReasons_AreVietnamese_ForEveryRuleCode()
    {
        foreach (var code in QrRuleCodes.Eligibility.Concat(QrRuleCodes.Process))
        {
            Assert.Matches("^QR-[CGAP]-", code);
            Assert.NotEqual(code, QrRuleCodes.Describe(code));
        }
        Assert.Equal(QrRuleCodes.Eligibility.Count, QrRuleCodes.Eligibility.Distinct().Count());
        Assert.Equal("QR-P-NO-EXECUTOR", QrRuleCodes.ProcessNoExecutor);
        Assert.Equal("Mã phân loại GR&R: CLS-NDC-LT5.", QrRuleCodes.Describe("CLS-NDC-LT5"));
        Assert.Equal("KHAC", QrRuleCodes.Describe("KHAC"));
    }
}
