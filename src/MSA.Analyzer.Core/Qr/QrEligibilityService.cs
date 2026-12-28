using MSA.Analyzer.Core.ARR;
using MSA.Analyzer.Core.GRR;
using MSA.Analyzer.Core.Studies;

namespace MSA.Analyzer.Core.Qr;

/// <summary>
/// TASK-043 (QR-PASS-CRITERIA v1.1 §3–§5, ADR-007 §26.2, AC-QR-01..05): hàm quyết định "đạt" để được tạo tem QR.
/// Hàm thuần, tất định (I-6): không ghi gì, không đọc đồng hồ, CSDL, tệp hay mạng; cùng đầu vào và cùng cấu hình luôn cho cùng kết quả.
/// Chỉ dùng giá trị <b>thô</b> của payload run (I-7, AC-QR-02), không dùng giá trị đã làm tròn để hiển thị.
/// Thứ tự: quy tắc chung QR-C-01..05 rồi nhánh GR&amp;R (QR-G-01..08, quy tắc đầu tiên khớp quyết định) hoặc AR&amp;R
/// (QR-A-01..04 gộp mọi lý do N/A, rồi QR-A-05..08). Nhánh AR&amp;R tắt mặc định (PO-QR-04): mọi run AR&amp;R → <c>QR-A-NE-SPEC</c>.
/// Không xét quy tắc quy trình (bốn mắt, <c>QR-P-NO-EXECUTOR</c>, thu hồi, giới hạn tần suất): thuộc Infrastructure ([SPEC] §3.3, §3.8).
/// </summary>
public sealed class QrEligibilityService
{
    /// <summary>[CRIT] §5.1 QR-C-04: phiên bản đặc tả GR&amp;R bắt buộc của run (viết thẳng, không lấy từ bộ tính).</summary>
    public const string RequiredGrrSpecificationVersion = "SPEC-GRR-ANOVA v1.0";

    /// <summary>Tên thành phần phương sai mang %Tolerance dùng cho cổng tolerance ([CRIT] §3.1).</summary>
    public const string TotalGrrComponent = "Total GR&R";

    // [CRIT] §3.2: biên tolerance trùng biên phân loại đã duyệt; đúng 0,10 và đúng 0,30 thuộc dải có điều kiện.
    internal const double ToleranceAcceptableBelow = 0.10;
    internal const double ToleranceConditionalUpTo = 0.30;

    // [CRIT] §4.3 (AIAG MSA 4th, QCC-06-155 v02): bao gồm biên.
    internal const double AcceptableEffectiveness = 0.90, AcceptableMiss = 0.02, AcceptableFalseAlarm = 0.05;
    internal const double MarginalEffectiveness = 0.80, MarginalMiss = 0.05, MarginalFalseAlarm = 0.10;

    private readonly GrrAcceptanceClassificationService classifier = new();

    public QrEligibilityService() : this(QrCriteriaOptions.Default) { }

    /// <summary>Cấu hình sai cấu trúc → <see cref="QrCriteriaConfigurationException"/>.</summary>
    public QrEligibilityService(QrCriteriaOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        Options = options.EnsureValid();
        ConfigFingerprint = QrCriteriaFingerprint.Compute(options);
    }

    public QrCriteriaOptions Options { get; }

    /// <summary>[CRIT] §5.3: dấu vân tay của <see cref="Options"/>.</summary>
    public string ConfigFingerprint { get; }

    public string CriteriaVersion => QrCriteriaFingerprint.CriteriaVersion;

    /// <summary>Quyết định cho một run GR&amp;R. <paramref name="study"/>/<paramref name="run"/> null: run hoặc Study không tồn tại (QR-C-01).</summary>
    public QrEligibilityResult EvaluateGrr(QrStudyState? study, QrGrrRunInput? run)
    {
        var g = Options.Grr;
        // QR-C-01..03
        if (study is null || run is null || run.StudyId != study.StudyId || study.Type != StudyType.Grr)
            return Result(QrEligibilityOutcome.NotEligible, QrRuleCodes.RunMismatch);
        if (study.IsArchived) return Result(QrEligibilityOutcome.NotEligible, QrRuleCodes.Archived);
        if (run.SnapshotToken != study.EffectiveAnalysisToken) return Result(QrEligibilityOutcome.NotEligible, QrRuleCodes.Historical);
        // [CRIT] §5.1.1 (v1.3, BUG-085), bước 1..4. Phiên bản thuật toán là cột của run nên xét được cả khi payload hỏng; phiên bản đặc tả nằm trong
        // payload nên chỉ xét khi payload đọc được (không biết phiên bản không phải là khác phiên bản).
        if (!g.AllowedAlgorithmVersions.Contains(run.AlgorithmVersion, StringComparer.Ordinal))
            return Result(QrEligibilityOutcome.NotEligible, QrRuleCodes.Algorithm);
        if (run.Statistics is not { } statistics || run.Classification is not { } stored) return Integrity();
        if (!string.Equals(run.SpecificationVersion, RequiredGrrSpecificationVersion, StringComparison.Ordinal))
            return Result(QrEligibilityOutcome.NotEligible, QrRuleCodes.Algorithm);

        // Bước 4 (QR-C-05, vế giá trị): giá trị hữu hạn, tolerance nhất quán với LSL/USL đã lưu.
        if (statistics.Components is null) return Integrity();
        if (NotFinite(statistics.GrrRatio) || NotFinite(statistics.NdcRaw)) return Integrity();
        var totals = statistics.Components.Where(c => c is not null && c.Name == TotalGrrComponent).ToArray();
        if (totals.Length > 1 || statistics.Components.Any(c => c is null)) return Integrity();
        var tolerance = totals.Length == 1 ? totals[0].ToleranceRatio : null;
        if (tolerance is double t && (!double.IsFinite(t) || t < 0)) return Integrity();
        var toleranceSpecified = run.Lsl is decimal lsl && run.Usl is decimal usl && usl > lsl;
        if (tolerance is not null && !toleranceSpecified) return Integrity();

        // QR-G-01: phân loại lại bằng dịch vụ đã duyệt phải trùng phân loại đã lưu.
        var classification = classifier.Classify(new GrrClassificationMetrics(statistics.GrrRatio, statistics.NdcRaw));
        if (classification.Status != stored.Status || !string.Equals(classification.RuleId, stored.RuleId, StringComparison.Ordinal) ||
            classification.NdcInteger != stored.NdcInteger)
            return Integrity();
        // QR-G-02, QR-G-03
        if (classification.Status == GrrClassificationStatus.NotEvaluated)
            return Result(QrEligibilityOutcome.NotEvaluated, QrRuleCodes.GrrNotEvaluated, classification.RuleId);
        if (classification.Status == GrrClassificationStatus.Failed)
            return Result(QrEligibilityOutcome.NotEligible, QrRuleCodes.GrrFailed, classification.RuleId);
        // Đã đánh giá (Passed/C.Passed) thì phải có thành phần Total GR&R.
        if (totals.Length != 1) return Integrity();
        // QR-G-04
        if (run.Parts < g.MinParts || run.Operators < g.MinOperators || run.Trials < g.MinTrials)
            return Result(QrEligibilityOutcome.NotEligible, QrRuleCodes.GrrDesign);

        // LSL/USL hợp lệ mà bộ tính không biểu diễn được %Tolerance (vượt phạm vi double) → coi là +∞ (lớn hơn mọi ngưỡng).
        var ratio = tolerance ?? double.PositiveInfinity;
        // QR-G-05. TASK-044 (QS-43-5): %Tolerance null (không biểu diễn được) chỉ đổi câu lý do, không đổi mã hay kết quả.
        if (g.ToleranceGate && toleranceSpecified && ratio > ToleranceConditionalUpTo)
            return tolerance is null
                ? Result(QrEligibilityOutcome.NotEligible, toleranceUnrepresentable: true, QrRuleCodes.GrrToleranceAbove30)
                : Result(QrEligibilityOutcome.NotEligible, QrRuleCodes.GrrToleranceAbove30);
        // QR-G-06
        if (!toleranceSpecified && g.RequireTolerance)
            return Result(QrEligibilityOutcome.NotEvaluated, QrRuleCodes.GrrToleranceMissing);
        // QR-G-07
        var toleranceAcceptable = !g.ToleranceGate || !toleranceSpecified || ratio < ToleranceAcceptableBelow;
        if (classification.Status == GrrClassificationStatus.Passed && toleranceAcceptable)
            return Result(QrEligibilityOutcome.Eligible, QrRuleCodes.GrrPass);
        // QR-G-08: C.Passed, hoặc Passed với 0,10 ≤ %Tolerance ≤ 0,30.
        return g.AllowConditional
            ? Result(QrEligibilityOutcome.RequiresConditionalApproval, QrRuleCodes.GrrConditional)
            : Result(QrEligibilityOutcome.NotEligible, QrRuleCodes.GrrConditionalDisabled);
    }

    /// <summary>Quyết định cho một run AR&amp;R. Nhánh tắt (<c>Arr.Enabled = false</c>) → <c>NotEvaluated</c> <c>QR-A-NE-SPEC</c> với mọi run.</summary>
    public QrEligibilityResult EvaluateArr(QrStudyState? study, QrArrRunInput? run)
    {
        var a = Options.Arr;
        // [CRIT] §4.1: điều kiện tiên quyết chặn toàn bộ nhánh AR&R (AC-QR-05: mọi run AR&R).
        if (!a.Enabled) return Result(QrEligibilityOutcome.NotEvaluated, QrRuleCodes.ArrSpecMissing);
        // QR-C-01..04
        if (study is null || run is null || run.StudyId != study.StudyId || study.Type != StudyType.Arr)
            return Result(QrEligibilityOutcome.NotEligible, QrRuleCodes.RunMismatch);
        if (study.IsArchived) return Result(QrEligibilityOutcome.NotEligible, QrRuleCodes.Archived);
        if (run.SnapshotToken != study.EffectiveAnalysisToken) return Result(QrEligibilityOutcome.NotEligible, QrRuleCodes.Historical);
        if (!a.AllowedAlgorithmVersions.Contains(run.AlgorithmVersion, StringComparer.Ordinal))
            return Result(QrEligibilityOutcome.NotEligible, QrRuleCodes.Algorithm);
        // QR-C-05
        if (run.Statistics is not { } s || s.Appraisers is null || s.Confusion is null || s.Appraisers.Any(x => x?.Confusion is null) ||
            NotFinite(s.FleissKappa))
            return Integrity();

        var scopes = new List<AttributeConfusionMatrix> { s.Confusion };
        scopes.AddRange(s.Appraisers.Select(x => x.Confusion));
        var bands = scopes.Select(Band).ToArray();
        var kappas = scopes.Select(x => x.CohenKappa).ToArray();

        // QR-A-01..04: gộp mọi lý do N/A.
        var missing = new List<string>();
        if (s.PartsWithStandard != s.Parts) missing.Add(QrRuleCodes.ArrStandardCoverage);
        if (s.Parts < a.MinParts) missing.Add(QrRuleCodes.ArrDesignParts);
        if (s.Trials < a.MinTrials) missing.Add(QrRuleCodes.ArrDesignTrials);
        if (s.Appraisers.Count < a.MinAppraisers) missing.Add(QrRuleCodes.ArrDesignAppraisers);
        if (bands.Contains(ArrBand.NotAvailable)) missing.Add(QrRuleCodes.ArrMetricNotAvailable);
        if (kappas.Any(k => k is null || NotFinite(k)) || (a.RequireFleiss && s.FleissKappa is null)) missing.Add(QrRuleCodes.ArrKappaNotAvailable);
        if (missing.Count > 0) return Result(QrEligibilityOutcome.NotEvaluated, [.. missing]);

        // QR-A-05
        if (bands.Contains(ArrBand.Unacceptable)) return Result(QrEligibilityOutcome.NotEligible, QrRuleCodes.ArrFailAiagTable);
        // QR-A-06: so sánh chặt "> KappaMin".
        if (kappas.Any(k => !(k > a.KappaMin)) || (a.RequireFleiss && !(s.FleissKappa > a.KappaMin)))
            return Result(QrEligibilityOutcome.NotEligible, QrRuleCodes.ArrFailKappa);
        // QR-A-07
        if (bands.Contains(ArrBand.Marginal))
            return a.AllowConditional
                ? Result(QrEligibilityOutcome.RequiresConditionalApproval, QrRuleCodes.ArrMarginal)
                : Result(QrEligibilityOutcome.NotEligible, QrRuleCodes.ArrConditionalDisabled);
        // QR-A-08
        return Result(QrEligibilityOutcome.Eligible, QrRuleCodes.ArrPass);
    }

    /// <summary>Bảng AIAG cho một phạm vi. Effectiveness = DecisionAgreement, Miss rate = FalseAcceptance, False alarm = FalseRejection ([CRIT] §2).</summary>
    internal static ArrBand Band(AttributeConfusionMatrix matrix)
    {
        if (matrix.DecisionAgreement.Ratio is not double effectiveness || matrix.FalseAcceptance.Ratio is not double miss ||
            matrix.FalseRejection.Ratio is not double falseAlarm)
            return ArrBand.NotAvailable;
        if (effectiveness >= AcceptableEffectiveness && miss <= AcceptableMiss && falseAlarm <= AcceptableFalseAlarm) return ArrBand.Acceptable;
        if (effectiveness >= MarginalEffectiveness && miss <= MarginalMiss && falseAlarm <= MarginalFalseAlarm) return ArrBand.Marginal;
        return ArrBand.Unacceptable;
    }

    internal enum ArrBand { NotAvailable, Acceptable, Marginal, Unacceptable }

    private static bool NotFinite(double? value) => value is double v && !double.IsFinite(v);

    private QrEligibilityResult Integrity() => Result(QrEligibilityOutcome.NotEvaluated, QrRuleCodes.Integrity);

    private QrEligibilityResult Result(QrEligibilityOutcome outcome, params string[] codes) =>
        Result(outcome, toleranceUnrepresentable: false, codes);

    private QrEligibilityResult Result(QrEligibilityOutcome outcome, bool toleranceUnrepresentable, params string[] codes) =>
        new(outcome, codes, codes.Select(c => QrRuleCodes.Describe(c, toleranceUnrepresentable)).ToArray(), CriteriaVersion, ConfigFingerprint)
        {
            ToleranceUnrepresentable = toleranceUnrepresentable
        };
}
