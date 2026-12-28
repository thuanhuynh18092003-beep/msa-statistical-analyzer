using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Infrastructure.Auditing;
using MSA.Analyzer.Infrastructure.Qr;
using MSA.Analyzer.Web.Hosting;
using MSA.Analyzer.Web.Security;
using MSA.Analyzer.Web.ViewModels;

namespace MSA.Analyzer.Web.Pages.Labels;

/// <summary>
/// TASK-046 (SPEC-QR-PRINT v1.1 §6): trang <c>/q/{mã}</c> mà mã QR trên tem trỏ tới. Chỉ đọc. Không có <c>[QrFeature]</c>: tem đã dán vẫn tra cứu được khi
/// <c>Qr:Enabled=false</c> ([SPEC] §8). Route bắt mọi phần sau <c>/q/</c> để mã sai mẫu nào cũng nhận đúng một trang 404.
/// </summary>
public sealed class LookupModel(LabelLookupService lookup, AuditQueryService audit, LabelLookupLogger log) : PageModel
{
    private static readonly CultureInfo Vietnamese = CultureInfo.GetCultureInfo("vi-VN");

    /// <summary>Ngưỡng phân loại (0,10; 0,30) mà giá trị làm tròn P4 có thể trùng dù giá trị thô nằm ở phía bên kia ([CRIT] E7).</summary>
    private static readonly string[] ThresholdTexts = [0.10.ToString("P4", Vietnamese), 0.30.ToString("P4", Vietnamese)];

    /// <summary>Null: không tìm thấy (404).</summary>
    public LabelLookupView? Label { get; private set; }
    public string ExecutedBy { get; private set; } = ActorDisplay.Unknown;
    public string ApprovedBy { get; private set; } = ActorDisplay.Unknown;

    [RequirePermission(Permissions.StudyRead)]
    public async Task<IActionResult> OnGetAsync(string? code, CancellationToken ct)
    {
        NoCacheHeaders.Apply(Response);
        Label = await lookup.FindAsync(code, ct);
        if (Label is not { } label)
        {
            log.NotFound(HttpContext, code);
            Response.StatusCode = StatusCodes.Status404NotFound;
            return Page();
        }
        var names = await audit.UserLabelsAsync([label.ExecutedByUserId, label.ApprovedByUserId], ct);
        ExecutedBy = ActorDisplay.Of(label.ExecutedByUserId, names);
        ApprovedBy = ActorDisplay.Of(label.ApprovedByUserId, names);
        return Page();
    }

    /// <summary>Tỷ lệ P4; trùng một ngưỡng khi làm tròn thì kèm giá trị thô G9 ([CRIT] E7).</summary>
    public static string Percent(double? value)
    {
        if (value is not double v) return LabelContentBuilder.NotAvailable;
        var text = v.ToString("P4", Vietnamese);
        return ThresholdTexts.Contains(text, StringComparer.Ordinal) ? $"{text} (giá trị thô {Number(v)})" : text;
    }

    public static string Number(double? value) => value?.ToString("G9", Vietnamese) ?? LabelContentBuilder.NotAvailable;
    public static string Number(decimal? value) => value?.ToString("0.############################", Vietnamese) ?? LabelContentBuilder.NotAvailable;
    public static string Number(int? value) => value?.ToString(Vietnamese) ?? LabelContentBuilder.NotAvailable;

    /// <summary>Ngày chụp trên tem kèm nhãn múi giờ (OBS-5); tem cũ không có nhãn thì nói rõ, không suy đoán. Nhãn "a / b": ngày phân tích trước.</summary>
    public static string LabelDate(string date, string? timeZone, bool approval)
    {
        if (string.IsNullOrWhiteSpace(timeZone)) return date + " (tem không ghi múi giờ)";
        var parts = timeZone.Split(" / ");
        return $"{date} ({(parts.Length == 2 ? parts[approval ? 1 : 0] : timeZone)})";
    }
}
