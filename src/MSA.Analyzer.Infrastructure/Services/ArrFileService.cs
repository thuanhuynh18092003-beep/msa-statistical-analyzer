using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using ClosedXML.Excel;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using Microsoft.VisualBasic.FileIO;
using MSA.Analyzer.Core.Studies;

namespace MSA.Analyzer.Infrastructure.Services;

public sealed class ArrFileService
{
    public const int MaximumBytes = 5 * 1024 * 1024;
    public const int MaximumRows = 10_000;
    public const int MaximumExpandedBytes = 32 * 1024 * 1024;
    private static readonly string[] Header = ["RecordType", "PartId", "AppraiserId", "Trial", "Decision"];

    public ArrFileData Read(Stream input, long length, string filename)
    {
        if (length > MaximumBytes) throw new StudyOperationException("Tệp vượt quá giới hạn 5 MiB.");
        var extension = Path.GetExtension(filename);
        try
        {
            if (extension.Equals(".csv", StringComparison.OrdinalIgnoreCase)) return ReadCsv(input);
            if (extension.Equals(".xlsx", StringComparison.OrdinalIgnoreCase)) return ReadXlsx(input);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or XmlException or
            OpenXmlPackageException or ArgumentException or InvalidOperationException or NotSupportedException or MalformedLineException)
        {
            throw new StudyOperationException("Dòng 1: Không thể đọc định dạng tệp CSV/XLSX.");
        }
        throw new StudyOperationException("Chỉ hỗ trợ tệp .csv UTF-8 và .xlsx.");
    }

    private static ArrFileData ReadCsv(Stream input)
    {
        using var reader = new StreamReader(input, new UTF8Encoding(true, true), detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        if (reader.ReadLine() is not string header || !HeaderMatches(ReadCsvLine(header) ?? []))
            return InvalidHeader();
        var rows = new List<ArrFileRow>();
        var issues = new List<ArrFileIssue>();
        for (var line = 2; reader.ReadLine() is string text; line++)
        {
            if (line > MaximumRows + 1) throw RowLimit();
            if (string.IsNullOrWhiteSpace(text)) continue;
            try { ParseRow(line, ReadCsvLine(text) ?? [], rows, issues); }
            catch (MalformedLineException)
            {
                issues.Add(new(line, "Cấu trúc CSV không hợp lệ."));
            }
        }
        return new(rows, issues);
    }

    private static string[]? ReadCsvLine(string text)
    {
        using var parser = new TextFieldParser(new StringReader(text))
        {
            Delimiters = [","], HasFieldsEnclosedInQuotes = true, TrimWhiteSpace = false
        };
        return parser.ReadFields();
    }

    private static ArrFileData ReadXlsx(Stream input)
    {
        using (var package = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: true))
        {
            if (package.Entries.Count > 256 || package.Entries.Sum(x => x.Length) > MaximumExpandedBytes)
                throw new StudyOperationException("Tệp XLSX vượt giới hạn 32 MiB sau giải nén hoặc 256 mục đóng gói.");
            foreach (var entry in package.Entries)
            {
                if (entry.FullName.Contains("vba", StringComparison.OrdinalIgnoreCase) ||
                    entry.FullName.Contains("externalLink", StringComparison.OrdinalIgnoreCase))
                    throw new StudyOperationException("Tệp có macro hoặc liên kết ngoài.");
                if (!entry.FullName.EndsWith(".rels", StringComparison.OrdinalIgnoreCase) &&
                    !entry.FullName.Equals("[Content_Types].xml", StringComparison.OrdinalIgnoreCase)) continue;
                using var stream = entry.Open();
                using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
                while (reader.Read())
                {
                    if (reader.GetAttribute("TargetMode") == "External" ||
                        reader.GetAttribute("ContentType")?.Contains("macroEnabled", StringComparison.OrdinalIgnoreCase) == true)
                        throw new StudyOperationException("Tệp có macro hoặc liên kết ngoài.");
                }
            }
        }

        input.Position = 0;
        using var workbook = new XLWorkbook(input);
        if (!workbook.TryGetWorksheet("Data", out var sheet)) return InvalidHeader();
        var header = sheet.Row(1);
        if (header.CellsUsed().Any(x => x.HasFormula || x.Address.ColumnNumber > Header.Length) ||
            !HeaderMatches(Header.Select((_, i) => header.Cell(i + 1).GetString()).ToArray()))
            return InvalidHeader();

        var rows = new List<ArrFileRow>();
        var issues = new List<ArrFileIssue>();
        foreach (var row in sheet.RowsUsed().Where(x => x.RowNumber() > 1))
        {
            var line = row.RowNumber();
            if (line > MaximumRows + 1) throw RowLimit();
            if (row.CellsUsed().Any(x => x.HasFormula || x.Address.ColumnNumber > Header.Length))
            {
                issues.Add(new(line, "Dòng chứa công thức hoặc dữ liệu ngoài năm cột."));
                continue;
            }
            ParseRow(line, Header.Select((_, i) => row.Cell(i + 1).GetString()).ToArray(), rows, issues);
        }
        return new(rows, issues);
    }

    private static bool HeaderMatches(string[] fields)
    {
        if (fields.Length > 0) fields[0] = fields[0].TrimStart('\uFEFF');
        return fields.SequenceEqual(Header, StringComparer.Ordinal);
    }

    private static ArrFileData InvalidHeader() =>
        new([], [new(1, "Cần đúng năm cột theo mẫu. Với XLSX, nhập trên trang tính Data.")]);

    private static StudyOperationException RowLimit() =>
        new("Tệp vượt giới hạn 10.000 dòng dữ liệu. Hãy chia tệp và xem trước từng phần.");

    private static void ParseRow(int line, string[] fields, List<ArrFileRow> rows, List<ArrFileIssue> issues)
    {
        if (fields.All(string.IsNullOrWhiteSpace)) return;
        if (fields.Length != Header.Length)
        {
            issues.Add(new(line, "Dòng phải có đúng năm cột."));
            return;
        }
        var values = fields.Select(x => x.Trim()).ToArray();
        var appraiser = 0;
        var trial = 0;
        var partValid = PositiveInteger(values[1], out var part);
        var otherKeysValid = values[0] switch
        {
            "Reference" => values[2] == "" && values[3] == "",
            "Assessment" => PositiveInteger(values[2], out appraiser) && PositiveInteger(values[3], out trial),
            _ => false
        };
        if (!partValid || !otherKeysValid)
        {
            issues.Add(new(line, "RecordType hoặc khóa không hợp lệ."));
            return;
        }
        if (values[4] is not ("" or "OK" or "NG"))
            issues.Add(new(line, "Decision phải là OK, NG hoặc để trống."));
        rows.Add(new(line, new(part, appraiser, trial), values[4] switch { "OK" => true, "NG" => false, _ => null }));
    }

    private static bool PositiveInteger(string value, out int result) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out result) && result > 0;

    public async Task WriteAsync(Stream stream, bool xlsx, IAsyncEnumerable<ArrFileRow> rows, CancellationToken ct)
    {
        if (!xlsx)
        {
            await using var writer = new StreamWriter(stream, new UTF8Encoding(true), leaveOpen: true);
            await writer.WriteLineAsync(string.Join(',', Header).AsMemory(), ct);
            await foreach (var row in rows.WithCancellation(ct))
                await writer.WriteLineAsync(string.Join(',', ToFields(row)).AsMemory(), ct);
            return;
        }

        using var document = SpreadsheetDocument.Create(stream, SpreadsheetDocumentType.Workbook);
        var workbook = document.AddWorkbookPart();
        workbook.Workbook = new Workbook();
        var sheet = workbook.AddNewPart<WorksheetPart>();
        workbook.Workbook.AppendChild(new Sheets()).Append(new Sheet
        {
            Id = workbook.GetIdOfPart(sheet), SheetId = 1, Name = "Data"
        });
        using (var writer = OpenXmlWriter.Create(sheet))
        {
            writer.WriteStartElement(new Worksheet());
            writer.WriteStartElement(new SheetData());
            WriteRow(writer, Header);
            await foreach (var row in rows.WithCancellation(ct)) WriteRow(writer, ToFields(row));
            writer.WriteEndElement();
            writer.WriteEndElement();
        }
        workbook.Workbook.Save();
    }

    private static void WriteRow(OpenXmlWriter writer, string[] fields)
    {
        writer.WriteStartElement(new Row());
        foreach (var field in fields)
            writer.WriteElement(new Cell { DataType = CellValues.InlineString, InlineString = new InlineString(new Text(field)) });
        writer.WriteEndElement();
    }

    private static string[] ToFields(ArrFileRow row) =>
    [
        row.Key.IsReference ? "Reference" : "Assessment", row.Key.PartId.ToString(CultureInfo.InvariantCulture),
        row.Key.IsReference ? "" : row.Key.AppraiserId.ToString(CultureInfo.InvariantCulture),
        row.Key.IsReference ? "" : row.Key.Trial.ToString(CultureInfo.InvariantCulture),
        row.Decision is bool decision ? (decision ? "OK" : "NG") : ""
    ];

    public static async IAsyncEnumerable<ArrFileRow> TemplateAsync()
    {
        await Task.CompletedTask;
        yield return new(2, new(1), null);
        yield return new(3, new(1, 1, 1), null);
    }
}
