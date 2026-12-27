using System.Globalization;
using MSA.Analyzer.Infrastructure.Qr;
using PdfSharp.Drawing;
using PdfSharp.Pdf;

namespace MSA.Analyzer.Web.Reporting;

/// <summary>
/// TASK-045 (SPEC-QR-PRINT v1.1 §4.3, AC-QR-31): PDF tem trong bộ nhớ, QR vector, phông <c>Reports:FontPath</c>. Khổ tem: một trang đúng kích thước
/// tem. A4: một tem đúng kích thước thật ở góc trên trái, có dấu cắt và dòng nhắc tỉ lệ. Không ghi tệp.
/// </summary>
public static class LabelPdfRenderer
{
    /// <summary>Vị trí tem trên trang A4 (mm từ mép trái và mép trên).</summary>
    public const double A4OffsetMm = 10;
    private const double CropGapMm = 1;
    private const double CropLengthMm = 5;
    private const string FontFamily = "MSA Report";

    public static byte[] RenderLabel(LabelRenderSource source) => Render(source, (double)source.Label.WidthMm, (double)source.Label.HeightMm, 0, a4: false);

    public static byte[] RenderA4(LabelRenderSource source) => Render(source, 210, 297, A4OffsetMm, a4: true);

    /// <summary>Tên tệp tải về: chỉ chữ, số ASCII, dấu gạch và dấu chấm.</summary>
    public static string FileName(LabelRenderSource source, bool a4)
    {
        var number = new string(source.DisplayNumber.Where(c => char.IsAsciiLetterOrDigit(c) || c == '-').ToArray());
        var size = a4 ? "A4" : string.Create(CultureInfo.InvariantCulture, $"{source.Label.WidthMm:0.##}x{source.Label.HeightMm:0.##}mm");
        return $"tem-{number}-{size}.pdf";
    }

    private static byte[] Render(LabelRenderSource source, double pageWidth, double pageHeight, double offset, bool a4)
    {
        var code = LabelQrRenderer.Encode(source.QrPayload);
        var layout = LabelLayout.Create(source, code.Size);
        using var document = new PdfDocument();
        document.Info.Title = "Tem " + source.DisplayNumber;
        var page = document.AddPage();
        page.Width = XUnit.FromMillimeter(pageWidth);
        page.Height = XUnit.FromMillimeter(pageHeight);
        using (var graphics = XGraphics.FromPdfPage(page))
        {
            // Một đường dẫn duy nhất cho mọi module: không có khe giữa các hình khi raster hóa.
            var module = layout.ModuleMm(code.Size);
            var matrix = new XGraphicsPath { FillMode = XFillMode.Winding };
            foreach (var (x, y, length) in LabelQrRenderer.Runs(code))
                matrix.AddRectangle(Pt(offset + layout.QrX + (x + LabelQrRenderer.QuietZone) * module),
                    Pt(offset + layout.QrY + (y + LabelQrRenderer.QuietZone) * module), Pt(length * module), Pt(module));
            graphics.DrawPath(XBrushes.Black, matrix);
            foreach (var line in layout.Lines)
                Text(graphics, line.Text, offset + line.X, offset + line.Baseline, line.SizeMm, line.Bold, layout.TextWidth);
            if (a4)
            {
                CropMarks(graphics, layout, offset);
                Text(graphics, string.Create(CultureInfo.GetCultureInfo("vi-VN"),
                        $"In ở tỉ lệ 100 % (không \"Vừa trang\"). Sau khi in, đo tem phải đúng {layout.Width:0.##} × {layout.Height:0.##} mm rồi cắt theo dấu."),
                    offset, offset + layout.Height + CropGapMm + CropLengthMm + 5, 3, false, pageWidth - 2 * offset);
            }
        }
        using var stream = new MemoryStream();
        document.Save(stream, false);
        return stream.ToArray();
    }

    private static double Pt(double mm) => XUnit.FromMillimeter(mm).Point;

    /// <summary>Phông thật trên máy chủ có thể rộng hơn bảng ước lượng: thu nhỏ để chữ không ra ngoài tem.</summary>
    private static void Text(XGraphics graphics, string text, double x, double baseline, double sizeMm, bool bold, double maxWidthMm)
    {
        var style = bold ? XFontStyleEx.Bold : XFontStyleEx.Regular;
        var font = new XFont(FontFamily, Pt(sizeMm), style);
        var width = graphics.MeasureString(text, font).Width;
        if (width > Pt(maxWidthMm)) font = new XFont(FontFamily, Pt(sizeMm) * Pt(maxWidthMm) / width, style);
        graphics.DrawString(text, font, XBrushes.Black, new XPoint(Pt(x), Pt(baseline)));
    }

    private static void CropMarks(XGraphics graphics, LabelLayout layout, double offset)
    {
        var pen = new XPen(XColors.Black, 0.25);
        double left = offset, top = offset, right = offset + layout.Width, bottom = offset + layout.Height;
        foreach (var (x, y, dx, dy) in new[] { (left, top, -1, -1), (right, top, 1, -1), (left, bottom, -1, 1), (right, bottom, 1, 1) })
        {
            graphics.DrawLine(pen, Pt(x + dx * CropGapMm), Pt(y), Pt(x + dx * (CropGapMm + CropLengthMm)), Pt(y));
            graphics.DrawLine(pen, Pt(x), Pt(y + dy * CropGapMm), Pt(x), Pt(y + dy * (CropGapMm + CropLengthMm)));
        }
    }
}
