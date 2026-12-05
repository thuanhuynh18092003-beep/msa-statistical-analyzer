using System.Text;
using MSA.Analyzer.Core.GRR;
using MSA.Analyzer.Infrastructure.Services;

namespace MSA.Analyzer.Tests.GRR;

public sealed class GrrFileServiceTests
{
    private readonly GrrFileService files = new();
    private static readonly List<GrrWorksheetRow> Rows =
    [
        new("P01", "OP01", 1, 1.123456789m),
        new("P01", "OP01", 2, null)
    ];

    [Fact]
    public void CsvExport_ImportsBackWithExactDecimal()
    {
        var data = files.ExportCsv(Rows);
        var preview = files.Parse("data.csv", data, Rows.Select(x => x with { Measurement = null }).ToList());
        Assert.Empty(preview.Errors);
        Assert.Equal(2, preview.ValidRows);
        Assert.Equal(1.123456789m, preview.Rows[0].Measurement);
    }

    [Fact]
    public void XlsxExportAndTemplate_RoundTrip()
    {
        var preview = files.Parse("data.xlsx", files.ExportXlsx(Rows, false), Rows.Select(x => x with { Measurement = null }).ToList());
        Assert.Empty(preview.Errors);
        Assert.Equal(1.123456789m, preview.Rows[0].Measurement);
        var template = files.Parse("template.xlsx", files.ExportXlsx(Rows, true), Rows);
        Assert.Empty(template.Errors);
        Assert.All(template.Rows, x => Assert.Null(x.Measurement));
    }

    [Theory]
    [InlineData("Wrong,Operator,Trial,Measurement\nP01,OP01,1,1", "Header")]
    [InlineData("Part,Operator,Trial,Measurement\nP01,OP01,1,abc", "Measurement")]
    [InlineData("Part,Operator,Trial,Measurement\nP01,OP01,1,1\nP01,OP01,1,2", "trùng")]
    [InlineData("Part,Operator,Trial,Measurement\nP02,OP01,1,1", "cấu hình")]
    public void CsvValidation_RejectsInvalidInput(string csv, string expected)
    {
        var result = files.Parse("data.csv", Encoding.UTF8.GetBytes(csv), Rows);
        Assert.Contains(result.Errors, x => x.Contains(expected));
    }

    [Fact]
    public void EmptyFile_IsRejected()
    {
        Assert.NotEmpty(files.Parse("data.csv", [], Rows).Errors);
    }

    [Fact]
    public void PreviewCounters_DistinguishDuplicateInvalidAndConflict()
    {
        var csv = "Part,Operator,Trial,Measurement\nP01,OP01,1,2\nP01,OP01,1,3\nP01,OP01,2,bad";
        var preview = files.Parse("data.csv", Encoding.UTF8.GetBytes(csv), Rows);
        Assert.Equal(3, preview.TotalRows);
        Assert.Equal(1, preview.ValidRows);
        Assert.Equal(2, preview.InvalidRows);
        Assert.Equal(1, preview.DuplicateRows);
        Assert.Equal(1, preview.Conflicts);
    }

    [Theory]
    [InlineData(1.12345678901234, "1.12345678901234")]
    [InlineData(0.0, "0")]
    [InlineData(-1.23456789, "-1.23456789")]
    [InlineData(0.000000123456789, "0.000000123456789")]
    [InlineData(123456789.12345, "123456789.12345")]
    [InlineData(1.23E-8, "0.0000000123")]
    public void XlsxNumeric_UsesExcelFifteenSignificantDigitPolicy(double value, string expected)
    {
        using var book = new ClosedXML.Excel.XLWorkbook();
        var sheet = book.AddWorksheet("GRR");
        sheet.Cell(1,1).Value="Part"; sheet.Cell(1,2).Value="Operator"; sheet.Cell(1,3).Value="Trial"; sheet.Cell(1,4).Value="Measurement";
        sheet.Cell(2,1).Value="P01"; sheet.Cell(2,2).Value="OP01"; sheet.Cell(2,3).Value=1; sheet.Cell(2,4).Value=value;
        using var stream = new MemoryStream(); book.SaveAs(stream);
        var preview = files.Parse("test.xlsx", stream.ToArray(), Rows.Select(x => x with { Measurement = null }).ToList());
        Assert.Empty(preview.Errors);
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), preview.Rows[0].Measurement);
    }
}
