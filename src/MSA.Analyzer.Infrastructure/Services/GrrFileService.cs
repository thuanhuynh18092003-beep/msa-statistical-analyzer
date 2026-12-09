using System.Globalization;
using System.Text;
using ClosedXML.Excel;
using MSA.Analyzer.Core.GRR;
using MSA.Analyzer.Core.Studies;

namespace MSA.Analyzer.Infrastructure.Services;

public sealed record GrrImportRow(int Line, string Part, string Operator, int Trial, decimal? Measurement);
public sealed record GrrImportPreview(IReadOnlyList<GrrImportRow> Rows, IReadOnlyList<string> Errors, int Conflicts, int TotalRows, int DuplicateRows)
{
    public int ValidRows => Rows.Count;
    public int InvalidRows => TotalRows - ValidRows;
}

public sealed class GrrFileService
{
    private static readonly string[] Headers = ["Part", "Operator", "Trial", "Measurement"];
    public const int MaxBytes = 2_000_000;
    /// <summary>SPEC-GRR-LIMITS LIM-004: cùng hằng số với giới hạn cấu hình, lưu và phân tích.</summary>
    public const int MaxRows = GrrConfigurationLimits.MaxTotalRows;
    private static readonly string TooManyRowsMessage = $"Tệp vượt quá {GrrConfigurationLimits.FormatNumber(MaxRows)} dòng dữ liệu.";
    public const int MaxXlsxEntries = 256;
    public const long MaxXlsxExpandedBytes = 32L * 1024 * 1024;
    // Giới hạn thô trên phần tử <row>/<c> của mọi trang tính, kiểm bằng đọc luồng trước khi nạp ClosedXML.
    // Dữ liệu hợp lệ cần tối đa 10.001 dòng × 4 ô; giữ dư để chấp nhận dòng/ô chỉ có định dạng.
    public const int MaxXlsxSheetRows = 2 * (MaxRows + 1);
    public const long MaxXlsxSheetCells = 10L * (MaxRows + 1);
    private static readonly XlsxPackageGuard.Limits XlsxLimits =
        new(MaxXlsxEntries, MaxXlsxExpandedBytes, MaxXlsxSheetRows, MaxXlsxSheetCells);

    public GrrImportPreview Parse(string fileName, byte[] bytes, IReadOnlyList<GrrWorksheetRow> current)
    {
        var errors = new List<string>();
        var rows = new List<GrrImportRow>();
        if (bytes.Length is 0 or > MaxBytes) return new(rows, ["Tệp rỗng hoặc vượt quá 2 MB."], 0, 0, 0);
        var allowed = current.Select(x => (x.PartId, x.OperatorId, x.Trial)).ToHashSet();
        var existing = current.Where(x => x.Measurement.HasValue).ToDictionary(x => (x.PartId, x.OperatorId, x.Trial), x => x.Measurement);
        var seen = new HashSet<(string, string, int)>();
        var records = fileName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) ? ReadCsv(bytes, errors) :
            fileName.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase) ? ReadXlsx(bytes, errors) : [];
        if (records.Count == 0 && errors.Count == 0) errors.Add("Định dạng tệp phải là CSV hoặc XLSX.");
        if (records.Count > MaxRows + 1) errors.Add(TooManyRowsMessage);
        if (records.Count == 0 || errors.Count > 0) return new(rows, errors, 0, Math.Max(0, records.Count - 1), 0);
        if (records[0].Length != 4 || !records[0].SequenceEqual(Headers, StringComparer.OrdinalIgnoreCase))
            errors.Add("Header phải là Part,Operator,Trial,Measurement theo đúng thứ tự.");
        if (errors.Count > 0) return new(rows, errors, 0, Math.Max(0, records.Count - 1), 0);
        var duplicateRows = 0;
        for (var i = 1; i < records.Count && i <= MaxRows; i++)
        {
            var cells = records[i];
            if (cells.Length != 4) { errors.Add($"Dòng {i + 1}: cần đúng 4 cột."); continue; }
            var part = cells[0].Trim(); var op = cells[1].Trim();
            if (!int.TryParse(cells[2], NumberStyles.None, CultureInfo.InvariantCulture, out var trial))
            { errors.Add($"Dòng {i + 1}: Trial phải là số nguyên."); continue; }
            var key = (part, op, trial);
            if (!allowed.Contains(key)) { errors.Add($"Dòng {i + 1}: tổ hợp không thuộc cấu hình Study."); continue; }
            if (!seen.Add(key)) { duplicateRows++; errors.Add($"Dòng {i + 1}: tổ hợp bị trùng trong tệp."); continue; }
            decimal? value = null;
            if (!string.IsNullOrWhiteSpace(cells[3]))
            {
                if (!decimal.TryParse(cells[3], NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out var parsed))
                { errors.Add($"Dòng {i + 1}: Measurement không hợp lệ; dùng dấu chấm thập phân."); continue; }
                value = parsed;
            }
            rows.Add(new(i + 1, part, op, trial, value));
        }
        var conflicts = rows.Count(x => existing.TryGetValue((x.Part, x.Operator, x.Trial), out var old) && old != x.Measurement);
        return new(rows, errors, conflicts, records.Count - 1, duplicateRows);
    }

    private static List<string[]> ReadCsv(byte[] bytes, List<string> errors)
    {
        string text;
        try { text = new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF'); }
        catch (DecoderFallbackException) { errors.Add("CSV phải dùng UTF-8."); return []; }
        var output = new List<string[]>(); var row = new List<string>(); var cell = new StringBuilder(); bool quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '"') { if (quoted && i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; } else quoted = !quoted; }
            else if (c == ',' && !quoted) { row.Add(cell.ToString()); cell.Clear(); }
            else if ((c == '\n' || c == '\r') && !quoted) { if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++; row.Add(cell.ToString()); cell.Clear(); if (row.Any(x => x.Length > 0)) output.Add([.. row]); row.Clear(); }
            else cell.Append(c);
        }
        if (quoted) errors.Add("CSV có dấu nháy kép chưa đóng.");
        row.Add(cell.ToString()); if (row.Any(x => x.Length > 0)) output.Add([.. row]);
        return output;
    }

    private static List<string[]> ReadXlsx(byte[] bytes, List<string> errors)
    {
        try
        {
            using var stream = new MemoryStream(bytes);
            switch (XlsxPackageGuard.Check(stream, XlsxLimits))
            {
                case XlsxPackageGuard.Violation.PackageTooLarge:
                    errors.Add($"Tệp XLSX vượt giới hạn {MaxXlsxExpandedBytes / (1024 * 1024)} MiB sau giải nén hoặc {MaxXlsxEntries} mục đóng gói. Hãy lưu lại tệp chỉ gồm dữ liệu cần nhập.");
                    return [];
                case XlsxPackageGuard.Violation.SheetTooLarge:
                    errors.Add(TooManyRowsMessage);
                    return [];
                case XlsxPackageGuard.Violation.MacroOrExternalLink:
                    errors.Add("Tệp XLSX có macro hoặc liên kết ngoài, không được hỗ trợ.");
                    return [];
            }
            using var book = new XLWorkbook(stream);
            var sheet = book.Worksheets.FirstOrDefault(); if (sheet is null) return [];
            var last = sheet.LastRowUsed()?.RowNumber() ?? 0;
            var output = new List<string[]>();
            for (var r = 1; r <= Math.Min(last, MaxRows + 1); r++)
            {
                var values = new string[4];
                for (var c = 1; c <= 4; c++)
                {
                    var cell = sheet.Cell(r, c);
                    if (cell.HasFormula) { errors.Add($"Dòng {r}, cột {c}: không hỗ trợ ô công thức."); continue; }
                    values[c - 1] = cell.DataType == XLDataType.Number ? cell.GetDouble().ToString("G15", CultureInfo.InvariantCulture) : cell.GetString();
                }
                if (values.Any(x => !string.IsNullOrWhiteSpace(x))) output.Add(values);
            }
            if (last > MaxRows + 1) errors.Add(TooManyRowsMessage);
            return output;
        }
        catch (Exception) { errors.Add("Không thể đọc tệp XLSX hợp lệ."); return []; }
    }

    public byte[] ExportCsv(IReadOnlyList<GrrWorksheetRow> rows)
    {
        static string Escape(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";
        var lines = new List<string> { string.Join(',', Headers) };
        lines.AddRange(rows.Select(x => string.Join(',', Escape(x.PartId), Escape(x.OperatorId), x.Trial.ToString(CultureInfo.InvariantCulture), x.Measurement?.ToString(CultureInfo.InvariantCulture) ?? "")));
        return new UTF8Encoding(true).GetBytes(string.Join("\r\n", lines) + "\r\n");
    }

    public byte[] ExportXlsx(IReadOnlyList<GrrWorksheetRow> rows, bool template)
    {
        using var book = new XLWorkbook(); var sheet = book.AddWorksheet("GRR");
        for (var c = 1; c <= 4; c++) sheet.Cell(1, c).Value = Headers[c - 1];
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i]; var r = i + 2;
            sheet.Cell(r, 1).Value = row.PartId; sheet.Cell(r, 2).Value = row.OperatorId;
            sheet.Cell(r, 3).Value = row.Trial;
            if (!template && row.Measurement.HasValue) sheet.Cell(r, 4).Value = row.Measurement.Value;
        }
        sheet.Row(1).Style.Font.Bold = true; sheet.Columns(1, 4).AdjustToContents();
        using var stream = new MemoryStream(); book.SaveAs(stream); return stream.ToArray();
    }
}
