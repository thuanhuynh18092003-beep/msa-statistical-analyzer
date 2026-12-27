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

    /// <summary>
    /// TASK-044 (QS-43-5, ADR-007 §34, [CRIT] v1.2 ghi chú dưới §3.2): LSL/USL hợp lệ nhưng %Tolerance của Total GR&amp;R là null (bộ tính không
    /// biểu diễn được giá trị), nên QR-G-05 áp với %Tolerance coi là +∞. Mã quy tắc và kết quả không đổi (<c>QR-G-TOL-GT30</c>, <c>NotEligible</c>);
    /// chỉ câu lý do khác (<see cref="QrRuleCodes.GrrToleranceUnrepresentableReason"/>). Mọi nơi hiển thị lý do dùng <see cref="Reasons"/>.
    /// </summary>
    public bool ToleranceUnrepresentable { get; init; }
}

/// <summary>
/// TASK-044 (QS-43-7, ADR-007 §26.2, SPEC-QR-PRINT v1.1 §4.1): mẫu mã tem — 26 ký tự base32 RFC 4648 chữ hoa không đệm (<c>[A-Z2-7]{26}</c>,
/// 128 bit ngẫu nhiên). Hàm thuần, không phụ thuộc văn hóa. <c>LabelCodeGenerator</c> (Infrastructure) dùng để khẳng định đầu ra; trang tra cứu
/// <c>/q/{mã}</c> (TASK-046) dùng lại để xử lý mã sai mẫu như mã không tồn tại.
/// </summary>
public static class QrLabelCode
{
    public const int Length = 26;

    /// <summary>Bảng chữ base32 RFC 4648 (chữ hoa).</summary>
    public const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    /// <summary>Đúng mẫu <c>[A-Z2-7]{26}</c> (chữ hoa, phân biệt hoa thường; không khoảng trắng).</summary>
    public static bool IsWellFormed(string? code)
    {
        if (code is null || code.Length != Length) return false;
        foreach (var c in code)
            if (c is not ((>= 'A' and <= 'Z') or (>= '2' and <= '7'))) return false;
        return true;
    }

    /// <summary>
    /// Mã nhập từ URL (route <c>/q/</c> không phân biệt hoa thường, [SPEC] §4.1, §6): đổi chữ thường a–z sang chữ hoa rồi kiểm mẫu.
    /// Chỉ đổi ký tự ASCII (không dùng <c>ToUpper</c> theo văn hóa: chữ có dấu hay ký tự Unicode khác không bao giờ thành mã hợp lệ).
    /// </summary>
    public static bool TryNormalize(string? input, out string code)
    {
        code = "";
        if (input is null || input.Length != Length) return false;
        Span<char> buffer = stackalloc char[Length];
        for (var i = 0; i < Length; i++)
        {
            var c = input[i];
            buffer[i] = c is >= 'a' and <= 'z' ? (char)(c - 'a' + 'A') : c;
        }
        var candidate = new string(buffer);
        if (!IsWellFormed(candidate)) return false;
        code = candidate;
        return true;
    }
}
