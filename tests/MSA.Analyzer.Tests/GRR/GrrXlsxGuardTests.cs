using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using MSA.Analyzer.Core.GRR;
using MSA.Analyzer.Infrastructure.Services;

namespace MSA.Analyzer.Tests.GRR;

/// <summary>SP-04 (DEV-FIX-027A): chặn XLSX "zip bomb" ở nhập GR&amp;R trước khi nạp ClosedXML.</summary>
public sealed class GrrXlsxGuardTests
{
    private const string SheetEntry = "xl/worksheets/sheet1.xml";
    private readonly GrrFileService files = new();
    private static readonly List<GrrWorksheetRow> Rows = [new("P01", "OP01", 1, null), new("P01", "OP01", 2, null)];

    /// <summary>Thay trang tính của một tệp mẫu hợp lệ bằng trang có <paramref name="rows"/> dòng.</summary>
    internal static byte[] WorkbookWithRows(int rows, Action<ZipArchive>? extra = null)
    {
        var template = new GrrFileService().ExportXlsx(Rows, true);
        var output = new MemoryStream();
        output.Write(template);
        using (var zip = new ZipArchive(output, ZipArchiveMode.Update, leaveOpen: true))
        {
            zip.GetEntry(SheetEntry)!.Delete();
            using (var writer = new StreamWriter(zip.CreateEntry(SheetEntry, CompressionLevel.SmallestSize).Open(), new UTF8Encoding(false)))
            {
                writer.Write("<?xml version=\"1.0\" encoding=\"utf-8\"?><worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>");
                for (var r = 1; r <= rows; r++) writer.Write("<row><c><v>1</v></c></row>"); // thuộc tính r là tùy chọn; lặp lại để nén tốt
                writer.Write("</sheetData></worksheet>");
            }
            extra?.Invoke(zip);
        }
        return output.ToArray();
    }

    /// <summary>Sửa kích thước giải nén khai báo của trang tính (header cục bộ và thư mục trung tâm) thành giá trị nhỏ.</summary>
    internal static byte[] ForgeDeclaredSize(byte[] package, uint declared)
    {
        var bytes = (byte[])package.Clone();
        var name = Encoding.ASCII.GetBytes(SheetEntry);
        var patched = 0;
        for (var i = 0; i + 46 < bytes.Length; i++)
        {
            var signature = BitConverter.ToUInt32(bytes, i);
            if (signature == 0x04034b50 && Matches(bytes, i + 30, BitConverter.ToUInt16(bytes, i + 26), name))
            { BitConverter.GetBytes(declared).CopyTo(bytes, i + 22); patched++; }
            else if (signature == 0x02014b50 && Matches(bytes, i + 46, BitConverter.ToUInt16(bytes, i + 28), name))
            { BitConverter.GetBytes(declared).CopyTo(bytes, i + 24); patched++; }
        }
        Assert.Equal(2, patched);
        return bytes;

        static bool Matches(byte[] data, int offset, int length, byte[] expected) =>
            length == expected.Length && offset + length <= data.Length && data.AsSpan(offset, length).SequenceEqual(expected);
    }

    [Fact]
    public void Bomb_WithOneMillionRows_IsRejectedQuickly()
    {
        var bomb = WorkbookWithRows(1_000_001);
        Assert.True(bomb.Length < GrrFileService.MaxBytes, $"Tệp thử {bomb.Length} B phải nhỏ hơn giới hạn tải lên.");
        var watch = Stopwatch.StartNew();
        var preview = files.Parse("bomb.xlsx", bomb, Rows);
        watch.Stop();
        Assert.Equal(["Tệp vượt quá 10.000 dòng dữ liệu."], preview.Errors);
        Assert.Empty(preview.Rows);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"Mất {watch.Elapsed.TotalSeconds:F1} s.");
    }

    [Fact]
    public void Bomb_LargerThanExpandedLimit_IsRejected()
    {
        var bomb = WorkbookWithRows(1_400_000); // khoảng 36 MB XML sau giải nén
        Assert.True(bomb.Length < GrrFileService.MaxBytes);
        var preview = files.Parse("big.xlsx", bomb, Rows);
        Assert.Contains(preview.Errors, x => x.Contains("sau giải nén", StringComparison.Ordinal));
    }

    [Fact]
    public void Bomb_WithForgedDeclaredSize_IsRejectedWithoutTrustingHeader()
    {
        var forged = ForgeDeclaredSize(WorkbookWithRows(1_000_001), 4096);
        var watch = Stopwatch.StartNew();
        var preview = files.Parse("forged.xlsx", forged, Rows);
        watch.Stop();
        Assert.NotEmpty(preview.Errors);
        Assert.Empty(preview.Rows);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"Mất {watch.Elapsed.TotalSeconds:F1} s.");
    }

    [Fact]
    public void SheetWithTooManyRowElements_IsRejectedBeforeLoading()
    {
        var preview = files.Parse("rows.xlsx", WorkbookWithRows(GrrFileService.MaxXlsxSheetRows + 1), Rows);
        Assert.Contains("Tệp vượt quá 10.000 dòng dữ liệu.", preview.Errors);
    }

    /// <summary>Trang tính hợp lệ (header + 1 dòng dữ liệu) cộng <paramref name="emptyRows"/> phần tử <c>&lt;row/&gt;</c> rỗng, không có ô.</summary>
    internal static byte[] WorkbookWithEmptyRows(int emptyRows)
    {
        var template = new GrrFileService().ExportXlsx(Rows, true);
        var output = new MemoryStream();
        output.Write(template);
        using (var zip = new ZipArchive(output, ZipArchiveMode.Update, leaveOpen: true))
        {
            zip.GetEntry(SheetEntry)!.Delete();
            using var writer = new StreamWriter(zip.CreateEntry(SheetEntry, CompressionLevel.SmallestSize).Open(), new UTF8Encoding(false));
            writer.Write("<?xml version=\"1.0\" encoding=\"utf-8\"?><worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>");
            writer.Write("<row r=\"1\"><c r=\"A1\" t=\"inlineStr\"><is><t>Part</t></is></c><c r=\"B1\" t=\"inlineStr\"><is><t>Operator</t></is></c>" +
                "<c r=\"C1\" t=\"inlineStr\"><is><t>Trial</t></is></c><c r=\"D1\" t=\"inlineStr\"><is><t>Measurement</t></is></c></row>");
            writer.Write("<row r=\"2\"><c r=\"A2\" t=\"inlineStr\"><is><t>P01</t></is></c><c r=\"B2\" t=\"inlineStr\"><is><t>OP01</t></is></c>" +
                "<c r=\"C2\"><v>1</v></c><c r=\"D2\"><v>1.5</v></c></row>");
            for (var r = 0; r < emptyRows; r++) writer.Write("<row/>");
            writer.Write("</sheetData></worksheet>");
        }
        return output.ToArray();
    }

    /// <summary>
    /// DEV-FIX-027B (mutant M20): tệp có rất nhiều dòng rỗng nhưng ít ô chỉ bị chặn bởi giới hạn số phần tử <c>row</c>.
    /// Nếu bỏ đếm dòng, giới hạn số ô không chạm tới, ClosedXML bỏ qua dòng rỗng và tệp sẽ được chấp nhận.
    /// </summary>
    [Fact]
    public void ManyEmptyRows_WithFewCells_AreRejectedByRowLimit()
    {
        var control = files.Parse("ok.xlsx", WorkbookWithEmptyRows(10), Rows);
        Assert.Empty(control.Errors);
        Assert.Equal(1, control.ValidRows);

        var flood = WorkbookWithEmptyRows(GrrFileService.MaxXlsxSheetRows); // + 2 dòng có dữ liệu = vượt giới hạn
        var preview = files.Parse("empty-rows.xlsx", flood, Rows);
        Assert.Equal(["Tệp vượt quá 10.000 dòng dữ liệu."], preview.Errors);
        Assert.Empty(preview.Rows);
    }

    [Theory]
    [InlineData(3, XlsxPackageGuard.Violation.None)]
    [InlineData(4, XlsxPackageGuard.Violation.SheetTooLarge)]
    public void Guard_CountsRowElements_AgainstSheetRowLimit(int emptyRows, XlsxPackageGuard.Violation expected)
    {
        // 2 dòng có dữ liệu + emptyRows dòng rỗng; giới hạn 5 dòng, giới hạn ô rộng rãi.
        using var stream = new MemoryStream(WorkbookWithEmptyRows(emptyRows));
        var limits = new XlsxPackageGuard.Limits(256, 32L * 1024 * 1024, MaximumSheetRows: 5, MaximumSheetCells: 1_000);
        Assert.Equal(expected, XlsxPackageGuard.Check(stream, limits));
        Assert.Equal(0, stream.Position);
    }

    [Fact]
    public void MacroPart_IsRejected()
    {
        var package = WorkbookWithRows(3, zip =>
        {
            using var stream = zip.CreateEntry("xl/vbaProject.bin").Open();
            stream.Write([1, 2, 3]);
        });
        Assert.Contains(files.Parse("macro.xlsx", package, Rows).Errors, x => x.Contains("macro", StringComparison.Ordinal));
    }

    [Fact]
    public void MaximumSupportedWorkbook_StillImports()
    {
        var rows = Enumerable.Range(1, 100).SelectMany(p => Enumerable.Range(1, 10).SelectMany(o => Enumerable.Range(1, 10)
            .Select(t => new GrrWorksheetRow($"P{p:00}", $"OP{o:00}", t, 1.5m + p)))).ToList();
        Assert.Equal(10_000, rows.Count);
        var preview = files.Parse("full.xlsx", files.ExportXlsx(rows, false), rows.Select(x => x with { Measurement = null }).ToList());
        Assert.Empty(preview.Errors);
        Assert.Equal(10_000, preview.ValidRows);
    }
}
