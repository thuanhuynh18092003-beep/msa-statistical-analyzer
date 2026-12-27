using System.Globalization;
using System.Text;
using MSA.Analyzer.Infrastructure.Qr;
using MSA.Analyzer.Web.Reporting;

namespace MSA.Analyzer.Web.Hosting;

/// <summary>
/// TASK-045: phần khởi động của tem QR ở tầng Web — kiểm kích thước module QR (SPEC-QR-PRINT v1.1 §4.4, AC-QR-42) và stylesheet in
/// <c>/labels/print.css</c> sinh từ <c>Qr:Label:*</c> đã kiểm (ADR-007 §30.2 phương án (a), hợp <c>style-src 'self'</c>).
/// </summary>
public static class LabelPrinting
{
    public const string StylesheetPath = "/labels/print.css";
    public const string LoggerCategory = "MSA.Analyzer.Web.Hosting.LabelPrinting";
    /// <summary>Chữ nhỏ hơn mức này (mm) thì cảnh báo khi khởi động (không chặn).</summary>
    public const double SmallTextMm = 1.2;

    /// <summary>Tem mẫu có URL tra cứu dài nhất của cấu hình (mã tem luôn 26 ký tự) và nội dung dài thường gặp.</summary>
    internal static LabelRenderSource Sample(QrOptions options) => new(Guid.Empty, "QR-20261231-0001",
        options.LookupUrl(new string('A', MSA.Analyzer.Infrastructure.Entities.Label.LookupCodeLength)).ToUpperInvariant(),
        new GrrLabelContent("web-v1", "MSA GR&R", "ĐẠT CÓ ĐIỀU KIỆN", "STUDY-2026-0001", "00000000", "31/12/2026", "31/12/2026", "28,8888%", "10", "28,8888%", "UTC+7"),
        options.Label);

    /// <summary>Module QR nhỏ hơn mức tối thiểu → dừng khởi động, nêu tên khóa, không in giá trị.</summary>
    public static void Validate(QrOptions options)
    {
        if (!options.Enabled) return;
        var sample = Sample(options);
        var size = LabelQrRenderer.Encode(sample.QrPayload).Size;
        if (LabelLayout.Create(sample, size).ModuleMm(size) < LabelLayout.MinModuleMm - 1e-9)
            throw new InvalidOperationException(
                $"Cấu hình '{QrLabelOptions.HeightKey}', '{QrLabelOptions.WidthKey}', '{QrLabelOptions.MarginKey}' không hợp lệ: với '{QrOptions.PublicBaseUrlKey}' " +
                "hiện hành, mỗi ô của mã QR nhỏ hơn 0,5 mm. Tăng kích thước tem, giảm lề hoặc dùng tên máy chủ ngắn hơn.");
    }

    public static void WarnIfTextIsSmall(QrOptions options, ILogger logger)
    {
        if (!options.Enabled) return;
        var sample = Sample(options);
        if (LabelLayout.Create(sample, LabelQrRenderer.Encode(sample.QrPayload).Size).SmallestTextMm < SmallTextMm)
            logger.LogWarning("Khổ tem hiện hành làm chữ trên tem nhỏ hơn 1,2 mm, có thể khó đọc. Tăng {WidthKey}/{HeightKey} hoặc đặt {MetricsKey}=false.",
                QrLabelOptions.WidthKey, QrLabelOptions.HeightKey, QrLabelOptions.IncludeMetricsKey);
    }

    internal static string Stylesheet(QrLabelOptions label)
    {
        var width = label.WidthMm.ToString("0.##", CultureInfo.InvariantCulture);
        var height = label.HeightMm.ToString("0.##", CultureInfo.InvariantCulture);
        return $"@page {{ size: {width}mm {height}mm; margin: 0; }}\n" +
               $"@media print {{ html, body, .label-sheet {{ width: {width}mm; height: {height}mm; }} }}\n";
    }

    /// <summary>GET/HEAD, cần đăng nhập (FallbackPolicy); 404 khi <c>Qr:Enabled=false</c>.</summary>
    public static IEndpointConventionBuilder MapLabelStylesheet(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapMethods(StylesheetPath, [HttpMethods.Get, HttpMethods.Head], (QrOptions options, HttpResponse response) =>
        {
            if (!options.Enabled) return Results.NotFound();
            response.Headers.CacheControl = "no-cache";
            return Results.Text(Stylesheet(options.Label), "text/css", Encoding.UTF8);
        });
}
