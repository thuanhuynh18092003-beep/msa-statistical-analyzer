using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using MSA.Analyzer.Core.Qr;

namespace MSA.Analyzer.Infrastructure.Qr;

/// <summary>
/// TASK-044 (SPEC-QR-PRINT v1.1 §4.2, QR-PASS-CRITERIA v1.2 §7.1, ADR-007 §27.1): bản chụp chữ in trên tem GR&amp;R (<c>Labels.ContentJson</c>,
/// ≤ 2 KB, bất biến), dựng ở pha 2 (ngoài giao dịch ghi). Không đặt quy tắc làm tròn mới: tỷ lệ <c>P4</c> và số nguyên theo vi-VN như trang
/// Kết quả GR&amp;R. Hai ngày (phân tích, phê duyệt) đổi từ UTC sang <b>giờ địa phương của máy chủ</b> (<see cref="TimeProvider.LocalTimeZone"/>),
/// <c>dd/MM/yyyy</c>, kèm nhãn múi giờ chụp lúc tạo tem (<c>timeZone</c>, TASK-045/OBS-5, ADR-007 §30.4). Số tem <c>QR-yyyyMMdd-nnnn</c> không nằm trong JSON: phần đếm <c>nnnn</c> chỉ biết trong giao dịch ghi (pha 3), nên số tem
/// được lưu ở cột bất biến <c>Labels.DisplayNumber</c>; trang tem (TASK-045) đọc cột đó. Không có tên người, hạn hiệu lực, giá trị đo.
/// </summary>
public static class LabelContentBuilder
{
    public const string GrrTitle = "MSA GR&R";
    public const string EligibleText = "ĐẠT";
    public const string ConditionalText = "ĐẠT CÓ ĐIỀU KIỆN";
    public const string NotAvailable = "N/A";
    public const int StudyCodeMaxLength = 20;
    public const int RunPrefixLength = 8;
    public const string DatePattern = "dd/MM/yyyy";

    private static readonly CultureInfo Vietnamese = CultureInfo.GetCultureInfo("vi-VN");

    private static readonly JsonSerializerOptions Json = new()
    {
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    /// <summary>Chữ kết luận cho kết quả cho phép tạo tem; kết quả khác → lỗi lập trình.</summary>
    public static string ResultText(QrEligibilityOutcome outcome) => outcome switch
    {
        QrEligibilityOutcome.Eligible => EligibleText,
        QrEligibilityOutcome.RequiresConditionalApproval => ConditionalText,
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "Chỉ tạo tem cho kết quả cho phép.")
    };

    public static LabelContent BuildGrr(string studyCode, Guid runId, DateTime executedAtUtc, DateTimeOffset approvedAt, TimeZoneInfo zone,
        QrEligibilityOutcome outcome, double? grrRatio, int? ndc, double? toleranceRatio)
    {
        ArgumentNullException.ThrowIfNull(zone);
        var resultText = ResultText(outcome);
        var analysisDate = LocalDate(DateTime.SpecifyKind(executedAtUtc, DateTimeKind.Utc), zone);
        var approvalDate = LocalDate(approvedAt.UtcDateTime, zone);
        var content = new GrrLabelContent(
            Entities.Label.WebTemplateVersion, GrrTitle, resultText, CleanStudyCode(studyCode), RunPrefix(runId), analysisDate, approvalDate,
            Percent(grrRatio), ndc?.ToString(Vietnamese) ?? NotAvailable, Percent(toleranceRatio),
            TimeZoneLabel(DateTime.SpecifyKind(executedAtUtc, DateTimeKind.Utc), approvedAt.UtcDateTime, zone));
        var json = JsonSerializer.Serialize(content, Json);
        if (Encoding.UTF8.GetByteCount(json) > Entities.Label.ContentMaxBytes)
            throw new InvalidOperationException("Nội dung tem vượt giới hạn 2 KB.");
        return new LabelContent(resultText, json, analysisDate, approvalDate);
    }

    /// <summary>Tiền tố số tem <c>QR-yyyyMMdd-</c> theo ngày phê duyệt, giờ địa phương máy chủ.</summary>
    public static string DisplayNumberPrefix(DateTimeOffset approvedAt, TimeZoneInfo zone) =>
        "QR-" + TimeZoneInfo.ConvertTimeFromUtc(approvedAt.UtcDateTime, zone).ToString("yyyyMMdd", CultureInfo.InvariantCulture) + "-";

    /// <summary><c>QR-yyyyMMdd-nnnn</c>; quá 9999 tem trong một ngày thì phần đếm dài hơn 4 chữ số (vẫn ≤ 20 ký tự).</summary>
    public static string DisplayNumber(string prefix, int sequence) => prefix + sequence.ToString("0000", CultureInfo.InvariantCulture);

    /// <summary>8 ký tự đầu của RunId (chữ thường, như "Run …" trên trang Kết quả).</summary>
    public static string RunPrefix(Guid runId) => runId.ToString("D")[..RunPrefixLength];

    /// <summary>Bỏ ký tự điều khiển/định dạng, cắt ≤ 20 phần tử văn bản (không cắt đôi cặp surrogate hay chữ có dấu tổ hợp).</summary>
    internal static string CleanStudyCode(string? code)
    {
        var filtered = new string((code ?? "").Where(c => !char.IsControl(c) &&
            CharUnicodeInfo.GetUnicodeCategory(c) is not UnicodeCategory.Format).ToArray()).Trim();
        var info = new StringInfo(filtered);
        return info.LengthInTextElements <= StudyCodeMaxLength ? filtered : info.SubstringByTextElements(0, StudyCodeMaxLength);
    }

    private static string LocalDate(DateTime utc, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTimeFromUtc(utc, zone).ToString(DatePattern, CultureInfo.InvariantCulture);

    private static string Percent(double? value) => value is double v && double.IsFinite(v) ? v.ToString("P4", Vietnamese) : NotAvailable;

    /// <summary>
    /// TASK-045 (OBS-5, ADR-007 §30.4): nhãn múi giờ của hai ngày trên tem (<c>UTC+7</c>, <c>UTC+5:30</c>), theo độ lệch của giờ địa phương máy chủ
    /// tại đúng thời điểm được hiển thị. Hai thời điểm có độ lệch khác nhau (giờ mùa hè) thì ghi cả hai, ngày phân tích trước.
    /// </summary>
    internal static string TimeZoneLabel(DateTime executedAtUtc, DateTime approvedAtUtc, TimeZoneInfo zone)
    {
        var analysis = Offset(zone.GetUtcOffset(executedAtUtc));
        var approval = Offset(zone.GetUtcOffset(approvedAtUtc));
        return analysis == approval ? approval : analysis + " / " + approval;
    }

    private static string Offset(TimeSpan offset) =>
        "UTC" + (offset < TimeSpan.Zero ? "-" : "+") + offset.ToString(offset.Minutes == 0 ? "%h" : @"h\:mm", CultureInfo.InvariantCulture);

    /// <summary>TASK-045: đọc bản chụp của tem để dựng trang tem/PDF; null khi JSON hỏng hoặc thiếu trường bắt buộc.</summary>
    public static GrrLabelContent? ReadGrr(string contentJson)
    {
        try
        {
            var content = JsonSerializer.Deserialize<GrrLabelContent>(contentJson, Json);
            return content is { Title: not null, ResultText: not null, StudyCode: not null, Run: not null, AnalysisDate: not null, ApprovalDate: not null,
                GrrPercent: not null, Ndc: not null, TolerancePercent: not null } ? content : null;
        }
        catch (JsonException) { return null; }
    }
}

/// <summary>
/// Chữ in trên tem GR&amp;R (<c>Labels.ContentJson</c>). <see cref="TimeZone"/> có từ TASK-045; tem tạo trước đó không có trường này (null): vẫn mở
/// được, tem không in nhãn múi giờ (không suy đoán).
/// </summary>
public sealed record GrrLabelContent(
    string TemplateVersion, string Title, string ResultText, string StudyCode, string Run, string AnalysisDate, string ApprovalDate,
    string GrrPercent, string Ndc, string TolerancePercent, string? TimeZone = null);

/// <summary>Kết quả dựng nội dung tem: chữ kết luận, JSON bản chụp, hai ngày đã định dạng.</summary>
public sealed record LabelContent(string ResultText, string ContentJson, string AnalysisDate, string ApprovalDate);
