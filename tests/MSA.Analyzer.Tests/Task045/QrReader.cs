using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PdfSharp.Pdf.Content;
using PdfSharp.Pdf.Content.Objects;
using PdfSharp.Pdf.IO;

namespace MSA.Analyzer.Tests.Task045;

/// <summary>Ma trận QR đọc lại từ hình đã vẽ, kèm vị trí (mm) và kích thước module (mm).</summary>
internal sealed record QrImage(bool[,] Modules, double Left, double Top, double ModuleMm)
{
    public int Size => Modules.GetLength(0);
}

/// <summary>
/// TASK-045 (AC-QR-40): bộ đọc QR tối thiểu viết riêng cho test (ISO/IEC 18004, version 1–6, mọi mặt nạ, chế độ số/chữ-số/byte), không dùng
/// thư viện của ứng dụng: đọc hình chữ nhật từ SVG hoặc PDF, lấy mẫu tâm module, đọc thông tin định dạng, gỡ mặt nạ, xếp lại từ mã, giải các đoạn.
/// Không sửa lỗi: ma trận phải đúng từng module dữ liệu.
/// </summary>
internal static partial class QrReader
{
    public sealed record Rect(double X, double Y, double Width, double Height);

    [GeneratedRegex("<path id=\"qr-matrix\" transform=\"translate\\(([0-9.]+) ([0-9.]+)\\) scale\\(([0-9.]+)\\)\"[^>]*? d=\"([^\"]+)\"")]
    private static partial Regex SvgMatrix();

    [GeneratedRegex("M([0-9.]+) ([0-9.]+)h([0-9.]+)v1h-([0-9.]+)z")]
    private static partial Regex SvgRun();

    /// <summary>Đọc QR từ SVG của trang tem (đơn vị 1/100 mm).</summary>
    public static QrImage FromSvg(string html)
    {
        var match = SvgMatrix().Match(html);
        Assert.True(match.Success, "Không thấy #qr-matrix.");
        double N(int group) => double.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);
        double dx = N(1) / 100, dy = N(2) / 100, scale = N(3) / 100;
        var path = match.Groups[4].Value;
        Assert.Equal("", SvgRun().Replace(path, "")); // chỉ gồm các hình chữ nhật cao một module
        return FromRects(SvgRun().Matches(path).Select(m =>
        {
            double V(int g) => double.Parse(m.Groups[g].Value, CultureInfo.InvariantCulture);
            Assert.Equal(V(3), V(4));
            return new Rect(dx + V(1) * scale, dy + V(2) * scale, V(3) * scale, scale);
        }).ToList());
    }

    /// <summary>Đọc QR từ trang PDF (các hình chữ nhật tô của luồng nội dung); trả thêm khổ trang (mm).</summary>
    public static (QrImage Qr, double PageWidthMm, double PageHeightMm) FromPdf(byte[] pdf)
    {
        using var stream = new MemoryStream(pdf);
        using var document = PdfReader.Open(stream, PdfDocumentOpenMode.Import);
        Assert.Equal(1, document.PageCount);
        var page = document.Pages[0];
        const double MmPerPoint = 25.4 / 72;
        var height = page.MediaBox.Height;
        var (a, d, e, f) = (1.0, 1.0, 0.0, 0.0);
        var stack = new Stack<(double, double, double, double)>();
        var rects = new List<Rect>();
        var pending = new List<List<(double X, double Y)>>();
        static double Num(CObject value) => value switch { CReal r => r.Value, CInteger i => i.Value, _ => throw new NotSupportedException(value.GetType().Name) };
        void Walk(CSequence sequence)
        {
            foreach (var item in sequence)
            {
                if (item is CSequence nested && item is not CString) { Walk(nested); continue; }
                if (item is not COperator op) continue;
                var o = op.Operands;
                switch (op.Name)
                {
                    case "q": stack.Push((a, d, e, f)); break;
                    case "Q": (a, d, e, f) = stack.Pop(); break;
                    case "cm":
                        Assert.Equal((0.0, 0.0), (Num(o[1]), Num(o[2]))); // chỉ tỉ lệ và tịnh tiến
                        (e, f) = (Num(o[4]) * a + e, Num(o[5]) * d + f);
                        (a, d) = (Num(o[0]) * a, Num(o[3]) * d);
                        break;
                    case "m": pending.Add([(Num(o[0]) * a + e, Num(o[1]) * d + f)]); break;
                    case "l": pending[^1].Add((Num(o[0]) * a + e, Num(o[1]) * d + f)); break;
                    case "re":
                        double x = Num(o[0]) * a + e, y = Num(o[1]) * d + f, w = Num(o[2]) * a, h = Num(o[3]) * d;
                        pending.Add([(x, y), (x + w, y + h)]);
                        break;
                    case "f" or "f*" or "F":
                        foreach (var points in pending)
                        {
                            double left = points.Min(p => p.X), right = points.Max(p => p.X), low = points.Min(p => p.Y), high = points.Max(p => p.Y);
                            rects.Add(new(left * MmPerPoint, (height - high) * MmPerPoint, (right - left) * MmPerPoint, (high - low) * MmPerPoint));
                        }
                        pending.Clear();
                        break;
                    case "S" or "s" or "n" or "B" or "B*": pending.Clear(); break;
                }
            }
        }
        Walk(ContentReader.ReadContent(page));
        return (FromRects(rects), page.MediaBox.Width * MmPerPoint, height * MmPerPoint);
    }

    private static QrImage FromRects(List<Rect> rects)
    {
        Assert.NotEmpty(rects);
        double left = rects.Min(r => r.X), top = rects.Min(r => r.Y), right = rects.Max(r => r.X + r.Width);
        var module = rects.Min(r => r.Height);
        var size = (int)Math.Round((right - left) / module);
        Assert.True((size - 17) % 4 == 0, $"Kích thước ma trận {size} không phải của QR.");
        module = (right - left) / size;
        var modules = new bool[size, size]; // [hàng, cột]
        for (var row = 0; row < size; row++)
            for (var column = 0; column < size; column++)
            {
                double x = left + (column + 0.5) * module, y = top + (row + 0.5) * module;
                modules[row, column] = rects.Any(r => x > r.X && x < r.X + r.Width && y > r.Y && y < r.Y + r.Height);
            }
        return new QrImage(modules, left, top, module);
    }

    // Mức sửa lỗi M: số khối và số từ mã dữ liệu mỗi khối, số từ mã sửa lỗi mỗi khối (version 1–6; các khối bằng nhau).
    private static readonly (int Blocks, int Data, int Ecc)[] MediumBlocks = [(1, 16, 10), (1, 28, 16), (1, 44, 26), (2, 32, 18), (2, 43, 24), (4, 27, 16)];

    private const string Alphanumeric = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ $%*+-./:";

    public static (string Text, int Version) Decode(bool[,] m)
    {
        var size = m.GetLength(0);
        var version = (size - 17) / 4;
        Assert.InRange(version, 1, MediumBlocks.Length);
        // Thông tin định dạng (bản quanh mắt định vị trên trái), bit cao trước.
        var cells = new List<(int Row, int Column)>();
        for (var i = 0; i < 6; i++) cells.Add((8, i));
        cells.AddRange([(8, 7), (8, 8), (7, 8)]);
        for (var i = 5; i >= 0; i--) cells.Add((i, 8));
        var format = cells.Aggregate(0, (value, c) => (value << 1) | (m[c.Row, c.Column] ? 1 : 0)) ^ 0b101010000010010;
        Assert.Equal(0b00, format >> 13); // mức M
        var mask = (format >> 10) & 7;

        bool Function(int r, int c)
        {
            if (r < 9 && c < 9 || r < 9 && c >= size - 8 || r >= size - 8 && c < 9 || r == 6 || c == 6) return true;
            return version > 1 && Math.Abs(r - (size - 7)) <= 2 && Math.Abs(c - (size - 7)) <= 2;
        }
        bool Masked(int r, int c) => mask switch
        {
            0 => (r + c) % 2 == 0, 1 => r % 2 == 0, 2 => c % 3 == 0, 3 => (r + c) % 3 == 0, 4 => (r / 2 + c / 3) % 2 == 0,
            5 => r * c % 2 + r * c % 3 == 0, 6 => (r * c % 2 + r * c % 3) % 2 == 0, _ => ((r + c) % 2 + r * c % 3) % 2 == 0
        };
        var bits = new List<bool>();
        var up = true;
        for (var column = size - 1; column > 0; column -= 2, up = !up)
        {
            if (column == 6) column--;
            for (var i = 0; i < size; i++)
                for (var side = 0; side < 2; side++)
                {
                    int r = up ? size - 1 - i : i, c = column - side;
                    if (!Function(r, c)) bits.Add(m[r, c] ^ Masked(r, c));
                }
        }
        int Read(List<bool> source, ref int at, int count)
        {
            var value = 0;
            for (var i = 0; i < count; i++) value = (value << 1) | (source[at++] ? 1 : 0);
            return value;
        }
        var codewords = new List<int>();
        for (var at = 0; at + 8 <= bits.Count;) codewords.Add(Read(bits, ref at, 8));
        var (blocks, data, ecc) = MediumBlocks[version - 1];
        Assert.Equal(blocks * (data + ecc), codewords.Count);
        var stream = new List<bool>();
        for (var block = 0; block < blocks; block++)
            for (var i = 0; i < data; i++)
                for (var bit = 7; bit >= 0; bit--) stream.Add((codewords[i * blocks + block] >> bit & 1) == 1);

        var text = new StringBuilder();
        var position = 0;
        while (position + 4 <= stream.Count)
        {
            var mode = Read(stream, ref position, 4);
            if (mode == 0) break;
            switch (mode)
            {
                case 1:
                    for (var left = Read(stream, ref position, 10); left > 0; left -= 3)
                        text.Append(Read(stream, ref position, left >= 3 ? 10 : left == 2 ? 7 : 4).ToString(new string('0', Math.Min(left, 3)), CultureInfo.InvariantCulture));
                    break;
                case 2:
                    for (var left = Read(stream, ref position, 9); left > 0; left -= 2)
                    {
                        if (left == 1) { text.Append(Alphanumeric[Read(stream, ref position, 6)]); break; }
                        var pair = Read(stream, ref position, 11);
                        text.Append(Alphanumeric[pair / 45]).Append(Alphanumeric[pair % 45]);
                    }
                    break;
                case 4:
                    for (var left = Read(stream, ref position, 8); left > 0; left--) text.Append((char)Read(stream, ref position, 8));
                    break;
                default: throw new NotSupportedException($"Chế độ QR {mode}.");
            }
        }
        return (text.ToString(), version);
    }
}
