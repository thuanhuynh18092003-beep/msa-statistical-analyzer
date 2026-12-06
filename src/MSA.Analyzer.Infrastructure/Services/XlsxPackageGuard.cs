using System.IO.Compression;
using System.Xml;

namespace MSA.Analyzer.Infrastructure.Services;

/// <summary>
/// Kiểm tra gói XLSX trước khi giao cho ClosedXML, để tệp nén nhỏ không thể buộc máy chủ giải nén
/// hoặc nạp một lượng dữ liệu lớn vào bộ nhớ ("zip bomb").
/// Kích thước sau giải nén được đếm theo số byte thực đọc được, không tin kích thước khai báo trong gói.
/// </summary>
public static class XlsxPackageGuard
{
    public sealed record Limits(int MaximumEntries, long MaximumExpandedBytes, int? MaximumSheetRows = null, long? MaximumSheetCells = null);

    public enum Violation { None, PackageTooLarge, MacroOrExternalLink, SheetTooLarge }

    private const string SpreadsheetNamespace = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    /// <summary>
    /// Trả về <see cref="Violation.None"/> nếu gói nằm trong giới hạn. Ném <see cref="InvalidDataException"/>
    /// hoặc <see cref="XmlException"/> nếu gói không đọc được (kể cả khi dữ liệu thực vượt kích thước khai báo).
    /// Vị trí luồng được đặt lại về 0 khi kết thúc.
    /// </summary>
    public static Violation Check(Stream input, Limits limits)
    {
        try
        {
            using var package = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: true);
            if (package.Entries.Count > limits.MaximumEntries ||
                package.Entries.Sum(x => x.Length) > limits.MaximumExpandedBytes)
                return Violation.PackageTooLarge;

            long expanded = 0, rows = 0, cells = 0;
            var buffer = new byte[81920];
            foreach (var entry in package.Entries)
            {
                if (entry.FullName.Contains("vba", StringComparison.OrdinalIgnoreCase) ||
                    entry.FullName.Contains("externalLink", StringComparison.OrdinalIgnoreCase))
                    return Violation.MacroOrExternalLink;

                var isRelationship = entry.FullName.EndsWith(".rels", StringComparison.OrdinalIgnoreCase) ||
                    entry.FullName.Equals("[Content_Types].xml", StringComparison.OrdinalIgnoreCase);
                var isSheet = limits.MaximumSheetRows.HasValue &&
                    entry.FullName.StartsWith("xl/worksheets/", StringComparison.OrdinalIgnoreCase) &&
                    entry.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase);

                using var raw = entry.Open();
                using var counted = new CountingStream(raw, limits.MaximumExpandedBytes - expanded);
                if (isRelationship || isSheet)
                {
                    using var reader = XmlReader.Create(counted, new XmlReaderSettings
                    {
                        DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, CloseInput = false
                    });
                    while (reader.Read())
                    {
                        if (reader.NodeType != XmlNodeType.Element) continue;
                        if (isRelationship &&
                            (reader.GetAttribute("TargetMode") == "External" ||
                             reader.GetAttribute("ContentType")?.Contains("macroEnabled", StringComparison.OrdinalIgnoreCase) == true))
                            return Violation.MacroOrExternalLink;
                        if (!isSheet || reader.NamespaceURI != SpreadsheetNamespace) continue;
                        if (reader.LocalName == "row" && ++rows > limits.MaximumSheetRows) return Violation.SheetTooLarge;
                        if (reader.LocalName == "c" && limits.MaximumSheetCells is long maxCells && ++cells > maxCells)
                            return Violation.SheetTooLarge;
                    }
                }
                while (counted.Read(buffer, 0, buffer.Length) > 0) { }
                if (counted.Exceeded) return Violation.PackageTooLarge;
                expanded += counted.BytesRead;
            }
            return Violation.None;
        }
        catch (ExpandedLimitExceededException)
        {
            return Violation.PackageTooLarge;
        }
        finally
        {
            input.Position = 0;
        }
    }

    private sealed class ExpandedLimitExceededException : Exception;

    private sealed class CountingStream(Stream inner, long remaining) : Stream
    {
        public long BytesRead { get; private set; }
        public bool Exceeded { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => BytesRead; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = inner.Read(buffer, offset, count);
            BytesRead += read;
            if (BytesRead > remaining)
            {
                Exceeded = true;
                throw new ExpandedLimitExceededException();
            }
            return read;
        }
    }
}
