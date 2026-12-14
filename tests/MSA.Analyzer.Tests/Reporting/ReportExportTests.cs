using System.Text;
using ClosedXML.Excel;
using MigraDoc.DocumentObjectModel;
using MigraDoc.Rendering;
using MSA.Analyzer.Web.Reporting;
using PdfSharp.Pdf.IO;

namespace MSA.Analyzer.Tests.Reporting;

public sealed class ReportExportTests
{
    private const double PointsPerCm = 72 / 2.54;
    private static readonly double BottomMarginPt = ReportExport.BottomMarginCm * PointsPerCm;
    private static readonly double TopMarginPt = ReportExport.PageMarginCm * PointsPerCm;
    private static readonly double[] HeaderShading = [176 / 255d, 196 / 255d, 222 / 255d]; // Colors.LightSteelBlue

    public ReportExportTests() => ReportFixtures.EnsurePdfFont();

    [Fact]
    public void PageSetup_PlacesFooterEntirelyInsideBottomMargin()
    {
        var (studyId, view) = ReportFixtures.ArrLarge(3, 4, 2);
        var report = AnalysisReport.Arr(studyId, view);
        var section = ReportExport.CreatePdfDocument(report).Sections[0];
        var setup = section.PageSetup;
        Assert.Equal(Orientation.Landscape, setup.Orientation);
        Assert.Equal(PageFormat.A4, setup.PageFormat);
        Assert.Equal(ReportExport.PageMarginCm, setup.LeftMargin.Centimeter, 6);
        Assert.Equal(ReportExport.PageMarginCm, setup.RightMargin.Centimeter, 6);
        Assert.Equal(ReportExport.PageMarginCm, setup.TopMargin.Centimeter, 6);
        Assert.Equal(2.0, setup.BottomMargin.Centimeter, 6);
        Assert.Equal(0.8, setup.FooterDistance.Centimeter, 6);
        var footer = Assert.IsType<Paragraph>(section.Footers.Primary.Elements[0]);
        Assert.Equal(ReportExport.FooterFontSizePt, footer.Format.Font.Size.Point, 6);
        // FooterDistance + một dòng chân trang (cỡ chữ × 1,2) phải nằm dưới mép vùng nội dung, có khoảng trống.
        var footerTopCm = setup.FooterDistance.Centimeter + ReportExport.FooterFontSizePt * 1.2 / PointsPerCm;
        Assert.True(footerTopCm + 0.3 <= setup.BottomMargin.Centimeter, $"Đỉnh chân trang {footerTopCm:F3} cm quá sát lề dưới.");
    }

    // TASK-026: thêm bản đã phát hành (3 dòng định danh trong bảng "Thông tin lần phân tích") để kiểm bố cục BUG-009 vẫn đúng.
    public static TheoryData<string> Fixtures => new() { "grr", "grr-no-limits", "grr-historical", "arr-small", "arr-20x3x2", "arr-large-100x30x3",
        "grr-issued", "arr-large-100x30x3-issued" };
    private static readonly MSA.Analyzer.Infrastructure.Services.ReportStamp IssuedStamp =
        new("REPORT-GRR-BC001", 1, new DateTime(2026, 12, 14, 8, 30, 15, DateTimeKind.Utc));

    [Theory]
    [MemberData(nameof(Fixtures))]
    public async Task Pdf_IsValid_AndNoContentOverlapsFooterOrMargins(string fixture)
    {
        var report = await Build(fixture);
        var pdf = ReportExport.Pdf(report);
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(pdf, 0, 5));
        using (var document = PdfReader.Open(new MemoryStream(pdf), PdfDocumentOpenMode.Import))
            Assert.Equal(report.Title, document.Info.Title);

        var pages = PdfLayoutInspector.Read(pdf);
        Assert.NotEmpty(pages);
        if (fixture.StartsWith("arr-large", StringComparison.Ordinal)) Assert.True(pages.Count >= 10, $"Chỉ có {pages.Count} trang.");
        AssertLayout(report, pages);
    }

    [Fact]
    public void Pdf_LargeArr_RepeatsHeaderRowOnEveryContinuationPage()
    {
        var (studyId, view) = ReportFixtures.ArrLarge();
        var pages = PdfLayoutInspector.Read(ReportExport.Pdf(AnalysisReport.Arr(studyId, view)));
        foreach (var page in pages.Skip(1))
        {
            var tableGraphics = page.Graphics.Where(g => g.MinY >= BottomMarginPt - 1).ToArray();
            Assert.NotEmpty(tableGraphics);
            var top = tableGraphics.Max(g => g.MaxY);
            // Hình vẽ trên cùng của trang (hàng đầu tiên của bảng đầu trang) phải là hàng tiêu đề tô màu.
            Assert.Contains(tableGraphics, g => g.Filled && IsHeaderShading(g.FillColor) && g.MaxY >= top - 1);
        }
    }

    [Fact]
    public void Inspector_DetectsFooterOverlap_WithPreviousPageSetup()
    {
        // Kiểm chứng chính bộ kiểm tra: cấu hình cũ (BottomMargin = FooterDistance = 1,25 cm) phải bị phát hiện là chồng lấn.
        var (studyId, view) = ReportFixtures.ArrLarge();
        var document = ReportExport.CreatePdfDocument(AnalysisReport.Arr(studyId, view));
        document.Sections[0].PageSetup.BottomMargin = Unit.FromCentimeter(1.25);
        document.Sections[0].PageSetup.FooterDistance = Unit.FromCentimeter(1.25);
        var renderer = new PdfDocumentRenderer { Document = document };
        renderer.RenderDocument();
        using var stream = new MemoryStream();
        renderer.PdfDocument.Save(stream, false);
        var pages = PdfLayoutInspector.Read(stream.ToArray());
        Assert.Contains(pages, page =>
        {
            var footer = page.Footer!;
            var body = page.BodyTexts.Select(x => x.Bottom).Concat(page.Graphics.Select(g => g.MinY));
            return body.Min() < footer.Top;
        });
    }

    [Theory]
    [InlineData("grr")]
    [InlineData("grr-no-limits")]
    [InlineData("arr-small")]
    [InlineData("arr-large-100x30x3")]
    public async Task Excel_HasOneSheetPerTable_WithTypedCells(string fixture)
    {
        var report = await Build(fixture);
        using var workbook = new XLWorkbook(new MemoryStream(ReportExport.Excel(report)));
        Assert.Equal(report.Tables.Select(t => t.Title), workbook.Worksheets.Select(s => s.Name));
        foreach (var table in report.Tables)
        {
            var sheet = workbook.Worksheet(table.Title);
            Assert.Equal(1, sheet.SheetView.SplitRow);
            Assert.Equal(table.Rows.Count + 1, sheet.LastRowUsed()!.RowNumber());
            for (var c = 0; c < table.Headers.Length; c++)
            {
                Assert.Equal(table.Headers[c], sheet.Cell(1, c + 1).GetString());
                Assert.True(sheet.Cell(1, c + 1).Style.Font.Bold);
            }
            for (var r = 0; r < table.Rows.Count; r++)
            for (var c = 0; c < table.Headers.Length; c++)
            {
                var cell = sheet.Cell(r + 2, c + 1);
                switch (table.Rows[r][c])
                {
                    case ReportRatio ratio:
                        Assert.Equal(XLDataType.Number, cell.DataType);
                        AssertClose(ratio.Value, cell.GetDouble());
                        Assert.Equal("0.0000%", cell.Style.NumberFormat.Format);
                        break;
                    case double d:
                        Assert.Equal(XLDataType.Number, cell.DataType);
                        AssertClose(d, cell.GetDouble());
                        break;
                    case int i:
                        Assert.Equal(XLDataType.Number, cell.DataType);
                        Assert.Equal(i, cell.GetDouble());
                        break;
                    case decimal m:
                        Assert.Equal(XLDataType.Number, cell.DataType);
                        AssertClose((double)m, cell.GetDouble());
                        break;
                    case null:
                        Assert.Equal("N/A", cell.GetString());
                        break;
                    default:
                        Assert.Equal(AnalysisReport.Format(table.Rows[r][c]), cell.GetString());
                        break;
                }
            }
        }
    }

    private static void AssertLayout(AnalysisReport report, IReadOnlyList<PdfPageLayout> pages)
    {
        foreach (var page in pages)
        {
            var where = $"{report.FileName} trang {page.Number}/{pages.Count}";
            Assert.Equal(841.89, page.Width, 1);
            Assert.Equal(595.28, page.Height, 1);

            var footer = page.Footer;
            Assert.True(footer is not null, $"{where}: không tìm thấy chân trang.");
            var footerText = footer.Text.Replace(" ", "", StringComparison.Ordinal);
            Assert.Contains(report.FileName, footerText);
            Assert.EndsWith($"Trang{page.Number}/{pages.Count}", footerText);
            // Chân trang nằm hẳn trong lề dưới.
            Assert.True(footer.Bottom >= 0, $"{where}: chân trang tràn khỏi mép giấy.");
            Assert.True(footer.Top <= BottomMarginPt - 2, $"{where}: đỉnh chân trang {footer.Top:F2} pt vượt vào vùng nội dung (lề {BottomMarginPt:F2} pt).");

            // Không chữ/hình nào của nội dung nằm trong lề dưới, lề trên hoặc giao với dải chân trang.
            var body = page.BodyTexts;
            Assert.NotEmpty(body);
            var lowestText = body.MinBy(x => x.Bottom)!;
            Assert.True(lowestText.Bottom >= BottomMarginPt - 0.5,
                $"{where}: chữ nội dung '{lowestText.Text}' xuống tới {lowestText.Bottom:F2} pt, dưới lề {BottomMarginPt:F2} pt.");
            Assert.True(lowestText.Bottom > footer.Top, $"{where}: chữ nội dung giao với chân trang.");
            if (page.Graphics.Count > 0)
            {
                var lowestGraphic = page.Graphics.Min(g => g.MinY);
                Assert.True(lowestGraphic >= BottomMarginPt - 0.5, $"{where}: đường kẻ/ô bảng xuống tới {lowestGraphic:F2} pt.");
                Assert.True(lowestGraphic > footer.Top, $"{where}: bảng giao với chân trang.");
                Assert.True(page.Graphics.Max(g => g.MaxY) <= page.Height - TopMarginPt + 0.5, $"{where}: bảng vượt lề trên.");
            }
            Assert.True(body.Max(x => x.Y) <= page.Height - TopMarginPt, $"{where}: chữ vượt lề trên.");
            Assert.True(body.Min(x => x.X) >= ReportExport.PageMarginCm * PointsPerCm - 0.5, $"{where}: chữ vượt lề trái.");
        }
    }

    // XLSX lưu số dạng văn bản thập phân; cho phép sai lệch ở chữ số có nghĩa thứ 15 trở đi.
    private static void AssertClose(double expected, double actual) =>
        Assert.True(Math.Abs(expected - actual) <= 1e-13 * Math.Max(1, Math.Abs(expected)), $"Kỳ vọng {expected:R}, thực tế {actual:R}");

    private static bool IsHeaderShading(double[]? color) =>
        color is { Length: 3 } && color.Zip(HeaderShading).All(x => Math.Abs(x.First - x.Second) < 0.01);

    private static async Task<AnalysisReport> Build(string fixture)
    {
        switch (fixture)
        {
            case "grr": { var (id, view) = await ReportFixtures.GrrBenchmarkAsync(true); return AnalysisReport.Grr(id, view); }
            case "grr-no-limits": { var (id, view) = await ReportFixtures.GrrBenchmarkAsync(false); return AnalysisReport.Grr(id, view); }
            case "grr-historical": { var (id, view) = await ReportFixtures.GrrBenchmarkAsync(true, true); return AnalysisReport.Grr(id, view); }
            case "arr-small": { var (id, view) = await ReportFixtures.ArrSmallAsync(); return AnalysisReport.Arr(id, view); }
            case "arr-20x3x2": { var (id, view) = ReportFixtures.ArrLarge(3, 20, 2); return AnalysisReport.Arr(id, view); }
            case "arr-large-100x30x3": { var (id, view) = ReportFixtures.ArrLarge(); return AnalysisReport.Arr(id, view); }
            case "grr-issued": { var (id, view) = await ReportFixtures.GrrBenchmarkAsync(true); return AnalysisReport.Grr(id, view, IssuedStamp); }
            case "arr-large-100x30x3-issued": { var (id, view) = ReportFixtures.ArrLarge(); return AnalysisReport.Arr(id, view, IssuedStamp); }
            default: throw new ArgumentOutOfRangeException(nameof(fixture));
        }
    }
}
