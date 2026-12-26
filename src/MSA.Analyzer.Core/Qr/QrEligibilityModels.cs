using MSA.Analyzer.Core.ARR;
using MSA.Analyzer.Core.GRR;
using MSA.Analyzer.Core.Studies;

namespace MSA.Analyzer.Core.Qr;

/// <summary>[CRIT] §1: bốn kết quả của hàm quyết định.</summary>
public enum QrEligibilityOutcome
{
    /// <summary>Đạt thống kê, không cần điều kiện thêm.</summary>
    Eligible,
    /// <summary>Chấp nhận có điều kiện và <c>AllowConditional = true</c>; cần lý do của người phê duyệt.</summary>
    RequiresConditionalApproval,
    /// <summary>Không đạt, hoặc trạng thái run/Study không cho phép.</summary>
    NotEligible,
    /// <summary>Thiếu dữ liệu, chỉ số N/A, dữ liệu run không toàn vẹn, hoặc nhánh đang tắt.</summary>
    NotEvaluated
}

/// <summary>
/// Trạng thái Study tại thời điểm quyết định, do người gọi đọc lại từ CSDL ở mỗi bước ([CRIT] §5.2).
/// <paramref name="EffectiveAnalysisToken"/>: token phân tích hiệu lực (Infrastructure <c>StudyTokens.Effective</c>, ADR-003 §4.1.1, TASK-039).
/// </summary>
public sealed record QrStudyState(Guid StudyId, StudyType Type, bool IsArchived, Guid EffectiveAnalysisToken);

/// <summary>
/// Run GR&amp;R đã lưu, giá trị thô từ payload (<c>GrrAnalysisSnapshot</c>). <paramref name="Statistics"/> hoặc <paramref name="Classification"/>
/// null nghĩa là payload không đọc được (QR-C-05). <paramref name="Lsl"/>/<paramref name="Usl"/> là giới hạn đã lưu trong payload.
/// </summary>
public sealed record QrGrrRunInput(
    Guid RunId,
    Guid StudyId,
    Guid SnapshotToken,
    string AlgorithmVersion,
    string? SpecificationVersion,
    int Parts,
    int Operators,
    int Trials,
    decimal? Lsl,
    decimal? Usl,
    GrrResult? Statistics,
    GrrClassificationResult? Classification);

/// <summary>Run AR&amp;R đã lưu. <paramref name="Statistics"/> null nghĩa là payload không đọc được (QR-C-05).</summary>
public sealed record QrArrRunInput(
    Guid RunId,
    Guid StudyId,
    Guid SnapshotToken,
    string AlgorithmVersion,
    AttributeResult? Statistics);

/// <summary>
/// [CRIT] §1: kết quả quyết định. <see cref="RuleCodes"/> là các mã đã áp dụng theo thứ tự (mã <c>QR-*</c>, kèm mã phân loại <c>CLS-*</c> khi
/// quyết định theo phân loại GR&amp;R); <see cref="Reasons"/> là câu tiếng Việt tương ứng từng mã.
/// </summary>
public sealed record QrEligibilityResult(
    QrEligibilityOutcome Outcome,
    IReadOnlyList<string> RuleCodes,
    IReadOnlyList<string> Reasons,
    string CriteriaVersion,
    string ConfigFingerprint)
{
    /// <summary>QR-G-01/QR-C-05: dữ liệu run không toàn vẹn; người gọi ghi kiểm toán ([CRIT] E19).</summary>
    public bool IsIntegrityFailure => RuleCodes.Contains(QrRuleCodes.Integrity, StringComparer.Ordinal);
}
