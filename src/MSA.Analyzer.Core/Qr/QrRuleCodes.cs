namespace MSA.Analyzer.Core.Qr;

/// <summary>
/// TASK-043 (QR-PASS-CRITERIA v1.1 §3–§5, SPEC-QR-PRINT v1.1 §3.8): mã quy tắc của hàm quyết định "đạt" để tạo tem QR.
/// Mã là hằng số ổn định (ghi vào <c>QrEligibilityDecisions.RuleCodes</c> ở TASK-044); không đổi mã đã ghi.
/// <list type="bullet">
/// <item><c>QR-C-*</c>: quy tắc chung cho mọi run ([CRIT] §5.1), chạy trước nhánh GR&amp;R/AR&amp;R.</item>
/// <item><c>QR-G-*</c>: nhánh GR&amp;R ([CRIT] §3.2).</item>
/// <item><c>QR-A-*</c>: nhánh AR&amp;R ([CRIT] §4.3), tắt mặc định (PO-QR-04).</item>
/// <item><c>QR-P-*</c>: quy tắc quy trình (Infrastructure, [SPEC] §3.8); không do <see cref="QrEligibilityService"/> trả, không vào dấu vân tay.</item>
/// </list>
/// </summary>
public static class QrRuleCodes
{
    /// <summary>QR-C-01: run không tồn tại, không thuộc Study, hoặc loại run khác loại Study.</summary>
    public const string RunMismatch = "QR-C-RUN-MISMATCH";
    /// <summary>QR-C-02: Study đã lưu trữ.</summary>
    public const string Archived = "QR-C-ARCHIVED";
    /// <summary>QR-C-03: run lịch sử (token phân tích của Study đã đổi sau khi chạy).</summary>
    public const string Historical = "QR-C-HISTORICAL";
    /// <summary>QR-C-04: phiên bản thuật toán không được phép, hoặc (GR&amp;R) phiên bản đặc tả khác SPEC-GRR-ANOVA v1.0.</summary>
    public const string Algorithm = "QR-C-ALGO";
    /// <summary>QR-C-05 và QR-G-01: payload không đọc được, giá trị không hữu hạn, hoặc phân loại đã lưu khác phân loại lại.</summary>
    public const string Integrity = "QR-C-INTEGRITY";

    /// <summary>QR-G-02: phân loại GR&amp;R là Not Evaluated (<c>CLS-NE-*</c>). Mã đặt tên ở TASK-043 ([CRIT] chỉ ghi số quy tắc).</summary>
    public const string GrrNotEvaluated = "QR-G-NE-CLS";
    /// <summary>QR-G-03: phân loại GR&amp;R là Failed (<c>CLS-NDC-LT5</c> hoặc <c>CLS-GRR-GT30</c>). Mã đặt tên ở TASK-043.</summary>
    public const string GrrFailed = "QR-G-FAIL-CLS";
    /// <summary>QR-G-04: thiết kế nhỏ hơn MinParts × MinOperators × MinTrials.</summary>
    public const string GrrDesign = "QR-G-DESIGN";
    /// <summary>QR-G-05: có tolerance hợp lệ và %Tolerance Total GR&amp;R &gt; 0,30.</summary>
    public const string GrrToleranceAbove30 = "QR-G-TOL-GT30";
    /// <summary>QR-G-06: không có tolerance hợp lệ trong khi <c>RequireTolerance = true</c>.</summary>
    public const string GrrToleranceMissing = "QR-G-TOL-NA";
    /// <summary>QR-G-07: Passed và (không có tolerance, hoặc %Tolerance &lt; 0,10).</summary>
    public const string GrrPass = "QR-G-PASS";
    /// <summary>QR-G-08 khi <c>AllowConditional = false</c>.</summary>
    public const string GrrConditionalDisabled = "QR-G-COND-DISABLED";
    /// <summary>QR-G-08 khi <c>AllowConditional = true</c>.</summary>
    public const string GrrConditional = "QR-G-COND";

    /// <summary>[CRIT] §4.1: <c>Arr.Enabled = false</c>.</summary>
    public const string ArrSpecMissing = "QR-A-NE-SPEC";
    public const string ArrStandardCoverage = "QR-A-NE-STD-COVERAGE";
    public const string ArrDesignParts = "QR-A-NE-DESIGN-PARTS";
    public const string ArrDesignTrials = "QR-A-NE-DESIGN-TRIALS";
    public const string ArrDesignAppraisers = "QR-A-NE-DESIGN-APPRAISERS";
    public const string ArrMetricNotAvailable = "QR-A-NE-METRIC-NA";
    public const string ArrKappaNotAvailable = "QR-A-NE-KAPPA-NA";
    public const string ArrFailAiagTable = "QR-A-FAIL-AIAG-TABLE";
    public const string ArrFailKappa = "QR-A-FAIL-KAPPA";
    public const string ArrConditionalDisabled = "QR-A-COND-DISABLED";
    public const string ArrMarginal = "QR-A-MARGINAL";
    public const string ArrPass = "QR-A-PASS";

    /// <summary>[SPEC] §3.8: run không có người chạy (trước TASK-035). Quy tắc quy trình của Infrastructure (TASK-044).</summary>
    public const string ProcessNoExecutor = "QR-P-NO-EXECUTOR";

    /// <summary>Mọi mã của bộ quyết định thống kê (QR-C, QR-G, QR-A) theo thứ tự khai báo.</summary>
    public static readonly IReadOnlyList<string> Eligibility =
    [
        RunMismatch, Archived, Historical, Algorithm, Integrity,
        GrrNotEvaluated, GrrFailed, GrrDesign, GrrToleranceAbove30, GrrToleranceMissing, GrrPass, GrrConditionalDisabled, GrrConditional,
        ArrSpecMissing, ArrStandardCoverage, ArrDesignParts, ArrDesignTrials, ArrDesignAppraisers, ArrMetricNotAvailable,
        ArrKappaNotAvailable, ArrFailAiagTable, ArrFailKappa, ArrConditionalDisabled, ArrMarginal, ArrPass
    ];

    // TASK-045 ([SPEC] §3.3, AC-QR-23, AC-QR-41): lý do quy trình khi mở/tải tem.
    /// <summary>Tem đã bị thu hồi.</summary>
    public const string ProcessLabelRevoked = "QR-P-LABEL-REVOKED";
    /// <summary>Tem đã được thay bằng tem in lại.</summary>
    public const string ProcessLabelSuperseded = "QR-P-LABEL-SUPERSEDED";
    /// <summary>Lần phê duyệt đã tạo tem không còn là sự kiện phê duyệt cuối của run (đã thu hồi).</summary>
    public const string ProcessApprovalNotInForce = "QR-P-APPROVAL-REVOKED";
    /// <summary>Theo cấu hình hiện hành kết quả chỉ đạt có điều kiện, nhưng lần phê duyệt không có lý do chấp nhận có điều kiện.</summary>
    public const string ProcessNoConditionalReason = "QR-P-NO-COND-REASON";

    /// <summary>Mã quy tắc quy trình (QR-P).</summary>
    public static readonly IReadOnlyList<string> Process =
        [ProcessNoExecutor, ProcessLabelRevoked, ProcessLabelSuperseded, ProcessApprovalNotInForce, ProcessNoConditionalReason];

    /// <summary>
    /// TASK-044 (QS-43-5): câu lý do của <see cref="GrrToleranceAbove30"/> khi LSL/USL hợp lệ nhưng %Tolerance của Total GR&amp;R không biểu diễn
    /// được (null). Nguyên văn câu trung tính của [CRIT] v1.2 (ghi chú dưới §3.2, APPROVED 27/12/2026), thay câu đề xuất ở ADR-007 §34 mục 2.
    /// </summary>
    public const string GrrToleranceUnrepresentableReason =
        "Không tính được %Tolerance của Total GR&R: giá trị vượt giới hạn biểu diễn số (lớn hơn rất nhiều so với 30 %). " +
        "Hệ thống xử lý như %Tolerance lớn hơn 30 % nên không tạo tem QR. Kiểm lại LSL, USL, đơn vị đo và số đo của Study.";

    /// <summary>
    /// Câu tiếng Việt của một mã trong kết quả quyết định, có xét ngữ cảnh: <see cref="GrrToleranceAbove30"/> khi %Tolerance không biểu diễn
    /// được dùng <see cref="GrrToleranceUnrepresentableReason"/>; mọi trường hợp khác như <see cref="Describe(string)"/>.
    /// </summary>
    public static string Describe(string code, bool toleranceUnrepresentable) =>
        toleranceUnrepresentable && code == GrrToleranceAbove30 ? GrrToleranceUnrepresentableReason : Describe(code);

    /// <summary>Câu tiếng Việt cho người dùng của một mã quy tắc (mã lạ: trả lại chính mã).</summary>
    public static string Describe(string code) => code switch
    {
        RunMismatch => "Lần phân tích không tồn tại, không thuộc nghiên cứu này, hoặc khác loại nghiên cứu.",
        Archived => "Nghiên cứu đã lưu trữ.",
        Historical => "Kết quả lịch sử: dữ liệu của nghiên cứu đã thay đổi sau lần phân tích này.",
        Algorithm => "Lần phân tích dùng phiên bản thuật toán hoặc đặc tả không được phép tạo tem QR. Hãy phân tích lại.",
        Integrity => "Dữ liệu của lần phân tích không toàn vẹn (không đọc được, giá trị không hữu hạn hoặc phân loại đã lưu không khớp).",
        GrrNotEvaluated => "Phân loại GR&R là Not Evaluated (thiếu hoặc không xác định được %GRR/ndc).",
        GrrFailed => "Phân loại GR&R là Failed.",
        GrrDesign => "Thiết kế nghiên cứu nhỏ hơn mức tối thiểu để tạo tem QR (số chi tiết × số người × số lần).",
        GrrToleranceAbove30 => "%Tolerance của Total GR&R lớn hơn 30 %.",
        GrrToleranceMissing => "Cần LSL và USL hợp lệ để tạo tem QR theo cấu hình hiện hành.",
        GrrPass => "Đạt: phân loại Passed và %Tolerance (nếu có) nhỏ hơn 10 %.",
        GrrConditionalDisabled => "Kết quả chỉ chấp nhận có điều kiện (C.Passed hoặc %Tolerance từ 10 % đến 30 %); cấu hình hiện hành không cho tạo tem có điều kiện.",
        GrrConditional => "Kết quả chấp nhận có điều kiện (C.Passed hoặc %Tolerance từ 10 % đến 30 %); cần lý do chấp nhận có điều kiện của người phê duyệt.",
        ArrSpecMissing => "Tem QR cho AR&R đang tắt cho tới khi có đặc tả AR&R được duyệt và kiểm chứng độc lập.",
        ArrStandardCoverage => "Có mẫu không có chuẩn tham chiếu.",
        ArrDesignParts => "Số mẫu nhỏ hơn mức tối thiểu.",
        ArrDesignTrials => "Số lần thử nhỏ hơn mức tối thiểu.",
        ArrDesignAppraisers => "Số người đánh giá nhỏ hơn mức tối thiểu.",
        ArrMetricNotAvailable => "Effectiveness, Miss rate hoặc False alarm rate không xác định ở ít nhất một phạm vi.",
        ArrKappaNotAvailable => "Kappa không xác định ở ít nhất một phạm vi.",
        ArrFailAiagTable => "Ít nhất một phạm vi không chấp nhận được theo bảng AIAG (Effectiveness < 80 %, Miss rate > 5 % hoặc False alarm rate > 10 %).",
        ArrFailKappa => "Kappa không lớn hơn ngưỡng tối thiểu ở ít nhất một phạm vi.",
        ArrConditionalDisabled => "Ít nhất một phạm vi chỉ ở mức Marginal; cấu hình hiện hành không cho tạo tem có điều kiện.",
        ArrMarginal => "Ít nhất một phạm vi ở mức Marginal; cần lý do chấp nhận có điều kiện của người phê duyệt.",
        ArrPass => "Đạt: mọi phạm vi ở mức Acceptable theo bảng AIAG và Kappa đạt.",
        ProcessNoExecutor => "Lần phân tích này được tạo trước khi có đăng nhập nên không xác định được người chạy; không thể phê duyệt bốn mắt để tạo tem QR.",
        ProcessLabelRevoked => "Tem đã bị thu hồi.",
        ProcessLabelSuperseded => "Tem đã được thay thế bằng tem in lại; chỉ mở được tem đang hiệu lực.",
        ProcessApprovalNotInForce => "Phê duyệt tạo ra tem này không còn hiệu lực.",
        ProcessNoConditionalReason => "Theo cấu hình hiện hành kết quả chỉ đạt có điều kiện, nhưng lần phê duyệt không có lý do chấp nhận có điều kiện.",
        _ when code.StartsWith("CLS-", StringComparison.Ordinal) => $"Mã phân loại GR&R: {code}.",
        _ => code
    };
}
