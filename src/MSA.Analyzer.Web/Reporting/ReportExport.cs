using ClosedXML.Excel;
using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Tables;
using MigraDoc.Rendering;
using PdfSharp.Fonts;

namespace MSA.Analyzer.Web.Reporting;

public sealed class ReportFontResolver(string fontPath) : IFontResolver
{
    public FontResolverInfo? ResolveTypeface(string familyName, bool bold, bool italic) =>
        familyName.Equals("MSA Report", StringComparison.OrdinalIgnoreCase) ? new FontResolverInfo("report", bold, italic) : null;

    public byte[]? GetFont(string faceName) => faceName == "report" ? File.ReadAllBytes(fontPath) : null;

    public static string? FindFont(string? configuredPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath)) return System.IO.File.Exists(configuredPath) ? configuredPath : null;
        return new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "arial.ttf"),
            "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf",
            "/System/Library/Fonts/Supplemental/Arial.ttf" }.FirstOrDefault(path => Path.IsPathRooted(path) && System.IO.File.Exists(path));
    }
}

public static class ReportExport
{
    public static byte[] Excel(AnalysisReport report)
    {
        using var workbook = new XLWorkbook();
        foreach (var table in report.Tables)
        {
            var sheet = workbook.AddWorksheet(table.Title);
            for (var col = 0; col < table.Headers.Length; col++) sheet.Cell(1, col + 1).Value = table.Headers[col];
            var heading = sheet.Range(1, 1, 1, table.Headers.Length);
            heading.Style.Font.Bold = true;
            heading.Style.Font.FontColor = XLColor.White;
            heading.Style.Fill.BackgroundColor = XLColor.FromHtml("#17365D");
            sheet.SheetView.FreezeRows(1);
            for (var row = 0; row < table.Rows.Count; row++)
            for (var col = 0; col < table.Headers.Length; col++)
            {
                var cell = sheet.Cell(row + 2, col + 1);
                switch (table.Rows[row][col])
                {
                    case ReportRatio ratio:
                        cell.Value = ratio.Value;
                        cell.Style.NumberFormat.Format = "0.0000%";
                        break;
                    case double d: cell.Value = d; break;
                    case int i: cell.Value = i; break;
                    case decimal d: cell.Value = d; break;
                    default: cell.Value = AnalysisReport.Format(table.Rows[row][col]); break;
                }
            }
            sheet.ColumnsUsed().AdjustToContents(12, 64);
            sheet.CellsUsed().Style.Alignment.WrapText = true;
        }
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    // Bố cục trang PDF (cm). MigraDoc không tự nới vùng nội dung theo chiều cao chân trang:
    // nội dung kết thúc tại BottomMargin, còn chân trang được đặt phía trên mốc FooterDistance
    // tính từ mép dưới và mọc lên trên. Vì vậy BottomMargin phải lớn hơn FooterDistance
    // cộng chiều cao dòng chân trang, nếu không chân trang sẽ đè lên nội dung (BUG-009).
    public const double PageMarginCm = 1.25;
    public const double BottomMarginCm = 2.0;
    public const double FooterDistanceCm = 0.8;
    public const double BodyFontSizePt = 9;
    public const double FooterFontSizePt = 8;

    public static byte[] Pdf(AnalysisReport report)
    {
        var renderer = new PdfDocumentRenderer { Document = CreatePdfDocument(report) };
        renderer.RenderDocument();
        using var stream = new MemoryStream();
        renderer.PdfDocument.Save(stream, false);
        return stream.ToArray();
    }

    public static Document CreatePdfDocument(AnalysisReport report)
    {
        var document = new Document();
        document.Info.Title = report.Title;
        document.Styles["Normal"]!.Font.Name = "MSA Report";
        document.Styles["Normal"]!.Font.Size = Unit.FromPoint(BodyFontSizePt);
        var section = document.AddSection();
        section.PageSetup.Orientation = Orientation.Landscape;
        section.PageSetup.PageFormat = PageFormat.A4;
        section.PageSetup.LeftMargin = Unit.FromCentimeter(PageMarginCm);
        section.PageSetup.RightMargin = Unit.FromCentimeter(PageMarginCm);
        section.PageSetup.TopMargin = Unit.FromCentimeter(PageMarginCm);
        section.PageSetup.BottomMargin = Unit.FromCentimeter(BottomMarginCm);
        section.PageSetup.FooterDistance = Unit.FromCentimeter(FooterDistanceCm);
        var footer = section.Footers.Primary.AddParagraph(report.FileName + "  ·  Trang ");
        footer.Format.Font.Size = Unit.FromPoint(FooterFontSizePt);
        footer.Format.SpaceBefore = Unit.Zero;
        footer.Format.SpaceAfter = Unit.Zero;
        footer.AddPageField();
        footer.AddText(" / ");
        footer.AddNumPagesField();
        var title = section.AddParagraph(report.Title);
        title.Format.Font.Size = 18;
        title.Format.Font.Bold = true;
        foreach (var data in report.Tables)
        {
            var heading = section.AddParagraph(data.Title);
            heading.Format.SpaceBefore = Unit.FromPoint(9);
            heading.Format.SpaceAfter = Unit.FromPoint(4);
            heading.Format.Font.Bold = true;
            heading.Format.KeepWithNext = true;
            var table = section.AddTable();
            table.Borders.Width = Unit.FromPoint(0.35);
            table.Borders.Color = Colors.LightGray;
            for (var i = 0; i < data.Headers.Length; i++)
                table.AddColumn(Unit.FromCentimeter(data.Headers.Length == 2 ? (i == 0 ? 7 : 20) : 27d / data.Headers.Length));
            var header = table.AddRow();
            header.HeadingFormat = true;
            header.Format.Font.Bold = true;
            header.Shading.Color = Colors.LightSteelBlue;
            for (var i = 0; i < data.Headers.Length; i++) header.Cells[i].AddParagraph(data.Headers[i]);
            foreach (var cells in data.Rows)
            {
                var row = table.AddRow();
                for (var i = 0; i < cells.Length; i++) row.Cells[i].AddParagraph(AnalysisReport.Format(cells[i]));
            }
        }
        return document;
    }
}
