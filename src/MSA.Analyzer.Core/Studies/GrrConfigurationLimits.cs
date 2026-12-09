using System.Globalization;

namespace MSA.Analyzer.Core.Studies;

/// <summary>Lỗi kiểm tra gắn với một trường của <see cref="StudySaveRequest"/>; <c>Field = null</c> là lỗi chung của biểu mẫu.</summary>
public sealed record StudyFieldError(string? Field, string Code, string Message);

/// <summary>Cấu hình đã lưu của Study (dùng cho LIM-025: Study cũ giữ nguyên loại/a/b/r).</summary>
public sealed record StoredStudyConfiguration(StudyType Type, int NumberOfParts, int NumberOfAppraisers, int NumberOfTrials);

/// <summary>
/// Giới hạn cấu hình Study GR&amp;R theo SPEC-GRR-LIMITS v1.0 (APPROVED 07/12/2026), LIM-001..LIM-004, LIM-010..LIM-012, LIM-025.
/// Một hằng số duy nhất <see cref="MaxTotalRows"/> dùng cho cấu hình, lưu, nhập tệp, phân tích và giới hạn trường form (AC-07).
/// Không đổi công thức thống kê, ngưỡng phân loại hay quy tắc làm tròn.
/// </summary>
public static class GrrConfigurationLimits
{
    public const int MinParts = 2;
    public const int MaxParts = 500;
    public const int MinAppraisers = 2;
    public const int MaxAppraisers = 100;
    public const int MinTrials = 2;
    public const int MaxTrials = 20;
    /// <summary>LIM-004: N = a × b × r tối đa.</summary>
    public const int MaxTotalRows = 10_000;

    /// <summary>Mức khuyến nghị điển hình AIAG/Minitab (Q4, chỉ cảnh báo, không chặn).</summary>
    public const int RecommendedParts = 10;
    public const int RecommendedAppraisers = 3;
    public const int RecommendedTrials = 2;

    public const string PartsCode = "E-LIM-PARTS";
    public const string AppraisersCode = "E-LIM-APPRAISERS";
    public const string TrialsCode = "E-LIM-TRIALS";
    public const string TotalCode = "E-LIM-TOTAL";
    public const string DuplicateCode = "E-LIM-DUPLICATE";
    public const string LegacyCode = "E-LIM-LEGACY";
    /// <summary>Mã vấn đề trong <c>GrrReadinessResult.IssueCodes</c> khi cấu hình đã lưu nằm ngoài giới hạn.</summary>
    public const string OutOfLimitsIssueCode = "GRR_CONFIGURATION_OUT_OF_LIMITS";

    public static readonly string PartsMessage = $"Số lượng chi tiết của nghiên cứu GR&R phải từ {MinParts} đến {MaxParts}.";
    public static readonly string AppraisersMessage = $"Số người đánh giá của nghiên cứu GR&R phải từ {MinAppraisers} đến {MaxAppraisers}.";
    public static readonly string TrialsMessage = $"Số lần thử của nghiên cứu GR&R phải từ {MinTrials} đến {MaxTrials}.";
    public static readonly string BelowRecommendedMessage =
        $"Thiết kế nhỏ hơn mức khuyến nghị ({RecommendedParts} chi tiết × {RecommendedAppraisers} người × 2–3 lần). Ước lượng biến thiên có thể kém tin cậy.";

    private static readonly CultureInfo Vietnamese = CultureInfo.GetCultureInfo("vi-VN");

    /// <summary>Số theo vi-VN (dấu chấm phân nhóm), ví dụ 10.028, 100.000.</summary>
    public static string FormatNumber(Int128 value) => value.ToString("N0", Vietnamese);

    /// <summary>LIM-004/LIM-012: tích tính bằng số nguyên 128 bit, không tràn với mọi giá trị <see cref="int"/> (kể cả dữ liệu cũ bất thường).</summary>
    public static Int128 TotalRows(int parts, int appraisers, int trials) => (Int128)parts * appraisers * trials;

    public static bool IsWithinLimits(int parts, int appraisers, int trials) =>
        parts is >= MinParts and <= MaxParts &&
        appraisers is >= MinAppraisers and <= MaxAppraisers &&
        trials is >= MinTrials and <= MaxTrials &&
        TotalRows(parts, appraisers, trials) <= MaxTotalRows;

    /// <summary>LIM-027: Study GR&amp;R có cấu hình đã lưu nằm ngoài giới hạn hiện hành. AR&amp;R luôn <c>false</c>.</summary>
    public static bool IsOutsideLimits(StudyType type, int parts, int appraisers, int trials) =>
        type == StudyType.Grr && !IsWithinLimits(parts, appraisers, trials);

    /// <summary>Q4: cảnh báo không chặn khi a &lt; 10, b &lt; 3 hoặc r &lt; 2 (chỉ cho Study GR&amp;R).</summary>
    public static bool IsBelowRecommended(StudyType type, int parts, int appraisers, int trials) =>
        type == StudyType.Grr && (parts < RecommendedParts || appraisers < RecommendedAppraisers || trials < RecommendedTrials);

    /// <summary>
    /// LIM-001..LIM-004, LIM-012: kiểm từng chiều trước rồi kiểm tích. Khi một chiều sai vẫn báo lỗi tích nếu tích
    /// tính được (mọi chiều ≥ 1) và vượt <see cref="MaxTotalRows"/>.
    /// </summary>
    public static IReadOnlyList<StudyFieldError> Validate(int parts, int appraisers, int trials)
    {
        var errors = new List<StudyFieldError>();
        if (parts is < MinParts or > MaxParts)
            errors.Add(new(nameof(StudySaveRequest.NumberOfParts), PartsCode, PartsMessage));
        if (appraisers is < MinAppraisers or > MaxAppraisers)
            errors.Add(new(nameof(StudySaveRequest.NumberOfAppraisers), AppraisersCode, AppraisersMessage));
        if (trials is < MinTrials or > MaxTrials)
            errors.Add(new(nameof(StudySaveRequest.NumberOfTrials), TrialsCode, TrialsMessage));
        if (parts >= 1 && appraisers >= 1 && trials >= 1)
        {
            var total = TotalRows(parts, appraisers, trials);
            if (total > MaxTotalRows) errors.Add(new(null, TotalCode, TotalMessage(parts, appraisers, trials)));
        }
        return errors;
    }

    /// <summary>
    /// LIM-010, LIM-011, LIM-025: lỗi giới hạn GR&amp;R cho một yêu cầu tạo/sửa. Áp theo loại trong yêu cầu.
    /// Bỏ qua khi yêu cầu giữ nguyên loại, a, b, r so với cấu hình đã lưu (Study cũ được sửa các trường khác).
    /// </summary>
    public static IReadOnlyList<StudyFieldError> ValidateRequest(StudySaveRequest request, StoredStudyConfiguration? stored = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Type != StudyType.Grr || KeepsStoredConfiguration(request, stored)) return [];
        return Validate(request.NumberOfParts, request.NumberOfAppraisers, request.NumberOfTrials);
    }

    /// <summary>LIM-025: yêu cầu giữ nguyên loại, a, b, r đã lưu.</summary>
    public static bool KeepsStoredConfiguration(StudySaveRequest request, StoredStudyConfiguration? stored) =>
        stored is not null &&
        request.Type == stored.Type &&
        request.NumberOfParts == stored.NumberOfParts &&
        request.NumberOfAppraisers == stored.NumberOfAppraisers &&
        request.NumberOfTrials == stored.NumberOfTrials;

    public static string TotalMessage(int parts, int appraisers, int trials) =>
        $"Tổng số dòng đo = {parts} × {appraisers} × {trials} = {FormatNumber(TotalRows(parts, appraisers, trials))} vượt giới hạn {FormatNumber(MaxTotalRows)} dòng của nghiên cứu GR&R. Hãy giảm số chi tiết, số người đánh giá hoặc số lần thử.";

    public static string DuplicateMessage(int parts, int appraisers, int trials) =>
        $"Không thể nhân bản: cấu hình {parts} × {appraisers} × {trials} = {FormatNumber(TotalRows(parts, appraisers, trials))} dòng nằm ngoài giới hạn nghiên cứu GR&R (mỗi chiều từ {MinParts}, tổng tối đa {FormatNumber(MaxTotalRows)} dòng). Hãy tạo nghiên cứu mới với cấu hình trong giới hạn.";

    public static string LegacyMessage(int parts, int appraisers, int trials) =>
        $"Cấu hình nghiên cứu này ({parts} × {appraisers} × {trials} = {FormatNumber(TotalRows(parts, appraisers, trials))} dòng) nằm ngoài giới hạn hiện hành của GR&R (mỗi chiều từ {MinParts} đến {MaxParts}/{MaxAppraisers}/{MaxTrials}, tổng tối đa {FormatNumber(MaxTotalRows)} dòng). Dữ liệu và kết quả cũ vẫn được giữ nguyên. Hãy chỉnh sửa cấu hình để nhập, lưu và phân tích.";
}
