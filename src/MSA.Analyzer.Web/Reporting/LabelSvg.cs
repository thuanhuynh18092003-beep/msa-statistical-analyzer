using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Unicode;
using MSA.Analyzer.Infrastructure.Qr;

namespace MSA.Analyzer.Web.Reporting;

/// <summary>
/// TASK-045 (SPEC-QR-PRINT v1.1 §4.3; ADR-005): tem dưới dạng một phần tử SVG đúng kích thước mm, đặt trong HTML của trang tem. Chỉ dùng thuộc
/// tính trình bày, không <c>style</c>, không script. Tọa độ theo 1/100 mm để cỡ chữ không bị "cỡ chữ tối thiểu" của trình duyệt làm sai.
/// </summary>
public static class LabelSvg
{
    private const double Scale = 100;
    private static readonly HtmlEncoder Html = HtmlEncoder.Create(UnicodeRanges.All);

    public static string Render(LabelRenderSource source)
    {
        var code = LabelQrRenderer.Encode(source.QrPayload);
        var layout = LabelLayout.Create(source, code.Size);
        var svg = new StringBuilder(8192);
        svg.Append(CultureInfo.InvariantCulture,
            $"""<svg xmlns="http://www.w3.org/2000/svg" id="qr-label" width="{Mm(layout.Width)}mm" height="{Mm(layout.Height)}mm" viewBox="0 0 {Unit(layout.Width)} {Unit(layout.Height)}" role="img" aria-label="Tem {Html.Encode(source.DisplayNumber)}">""");
        svg.Append(CultureInfo.InvariantCulture, $"""<rect width="{Unit(layout.Width)}" height="{Unit(layout.Height)}" fill="#fff"/>""");
        var module = (layout.ModuleMm(code.Size) * Scale).ToString("0.######", CultureInfo.InvariantCulture);
        svg.Append(CultureInfo.InvariantCulture,
            $"""<path id="qr-matrix" transform="translate({Unit(layout.QrX)} {Unit(layout.QrY)}) scale({module})" fill="#000" shape-rendering="crispEdges" d="{LabelQrRenderer.PathData(code)}"/>""");
        svg.Append("""<g fill="#000" font-family="Arial, Helvetica, 'Liberation Sans', sans-serif">""");
        foreach (var line in layout.Lines)
            svg.Append(CultureInfo.InvariantCulture,
                $"""<text x="{Unit(line.X)}" y="{Unit(line.Baseline)}" font-size="{Unit(line.SizeMm)}"{(line.Bold ? " font-weight=\"bold\"" : "")}>{Html.Encode(line.Text)}</text>""");
        return svg.Append("</g></svg>").ToString();
    }

    private static string Mm(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);
    private static string Unit(double mm) => (mm * Scale).ToString("0.##", CultureInfo.InvariantCulture);
}
