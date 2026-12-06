using System.Text.RegularExpressions;
using ClosedXML.Excel;
using MSA.Analyzer.Web.Reporting;
using MSA.Analyzer.Web.ViewModels;

namespace MSA.Analyzer.Tests.Reporting;

/// <summary>BUG-012 (DEV-FIX-027A): thời điểm chạy dùng định dạng vi-VN dd/MM/yyyy HH:mm:ss, giữ UTC.</summary>
public sealed partial class TimestampFormatTests
{
    private const string Label = "Thời điểm chạy (UTC)";

    public TimestampFormatTests() => ReportFixtures.EnsurePdfFont();

    [GeneratedRegex(@"\d{4}-\d{2}-\d{2}\s?\d{2}:\d{2}:\d{2}Z")]
    private static partial Regex Iso();

    [Fact]
    public void SharedFormatter_UsesVietnameseDateOrder_AndKeepsUtc()
    {
        var utc = new DateTime(2026, 12, 5, 16, 30, 50, DateTimeKind.Utc);
        Assert.Equal("05/12/2026 16:30:50", DisplayFormat.UtcTimestamp(utc));
        Assert.Equal("05/12/2026 16:30:50 UTC", DisplayFormat.UtcTimestampWithZone(utc));
        // Không đổi sang giờ địa phương.
        Assert.Equal("01/01/2027 00:00:01", DisplayFormat.UtcTimestamp(new DateTime(2027, 1, 1, 0, 0, 1, DateTimeKind.Utc)));
    }

    public static TheoryData<string> Kinds => new() { "grr", "arr" };

    private static async Task<(AnalysisReport Report, DateTime Executed)> Build(string kind)
    {
        if (kind == "grr")
        {
            var (studyId, view) = await ReportFixtures.GrrBenchmarkAsync(true);
            return (AnalysisReport.Grr(studyId, view), view.ExecutedAtUtc);
        }
        var (arrStudy, arrView) = ReportFixtures.ArrLarge(3, 4, 2);
        return (AnalysisReport.Arr(arrStudy, arrView), arrView.Run.ExecutedAtUtc);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task ReportTrace_PreviewExcelAndPdf_UseVietnameseTimestamp(string kind)
    {
        var (report, executed) = await Build(kind);
        var expected = DisplayFormat.UtcTimestamp(executed);
        Assert.Matches(@"^\d{2}/\d{2}/\d{4} \d{2}:\d{2}:\d{2}$", expected);

        // Xem trước dùng AnalysisReport.Format cho mọi ô.
        var trace = report.Tables.Single(t => t.Title == "Thông tin lần phân tích");
        var value = trace.Rows.Single(r => (string)r[0]! == Label)[1];
        Assert.Equal(expected, AnalysisReport.Format(value));

        // Excel: ô thời điểm là chuỗi theo định dạng mới (báo cáo không có ô kiểu ngày nào khác).
        using var workbook = new XLWorkbook(new MemoryStream(ReportExport.Excel(report)));
        var cell = workbook.Worksheets.SelectMany(s => s.CellsUsed()).Single(c => c.GetString() == Label).CellRight();
        Assert.Equal(XLDataType.Text, cell.DataType);
        Assert.Equal(expected, cell.GetString());
        Assert.DoesNotContain(workbook.Worksheets.SelectMany(s => s.CellsUsed()), c => Iso().IsMatch(c.GetString()));

        // PDF: dòng "Thời điểm chạy (UTC)" chứa giá trị mới, không còn dạng ISO.
        // Bộ đọc PDF bỏ khoảng trắng và không giải mã mọi glyph tiếng Việt, nên so phần chữ số/ký tự ASCII của giá trị.
        var lines = PdfLayoutInspector.Read(ReportExport.Pdf(report)).SelectMany(p => p.Lines).Select(l => l.Text.Replace(" ", "")).ToList();
        Assert.Single(lines, l => l.Contains(expected.Replace(" ", ""), StringComparison.Ordinal) && l.Contains("(UTC)", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => Iso().IsMatch(l));
    }
}
