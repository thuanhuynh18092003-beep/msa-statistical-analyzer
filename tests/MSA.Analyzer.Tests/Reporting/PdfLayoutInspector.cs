using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Content;
using PdfSharp.Pdf.Content.Objects;
using PdfSharp.Pdf.IO;

namespace MSA.Analyzer.Tests.Reporting;

/// <summary>Một lệnh vẽ chữ: gốc (X, Y) là baseline trong hệ tọa độ PDF (gốc ở góc dưới trái, đơn vị point).</summary>
internal sealed record PdfTextRun(double X, double Y, double Size, string Text)
{
    // Ước lượng hộp chữ: phần dưới baseline ~0,25 cỡ chữ, phần trên ~1,0 cỡ chữ (bảo thủ).
    public double Bottom => Y - 0.25 * Size;
    public double Top => Y + Size;
}

internal sealed record PdfGraphic(double MinX, double MinY, double MaxX, double MaxY, bool Filled, double[]? FillColor);

internal sealed record PdfTextLine(double Y, IReadOnlyList<PdfTextRun> Runs)
{
    public string Text => string.Concat(Runs.OrderBy(x => x.X).Select(x => x.Text));
    public double Bottom => Runs.Min(x => x.Bottom);
    public double Top => Runs.Max(x => x.Top);
}

internal sealed record PdfPageLayout(int Number, double Width, double Height,
    IReadOnlyList<PdfTextRun> Texts, IReadOnlyList<PdfGraphic> Graphics)
{
    public IReadOnlyList<PdfTextLine> Lines => Texts.GroupBy(x => Math.Round(x.Y * 2) / 2)
        .Select(g => new PdfTextLine(g.Key, g.ToArray())).OrderByDescending(x => x.Y).ToArray();

    /// <summary>Dòng chân trang: dòng thấp nhất có chứa "Trang".</summary>
    public PdfTextLine? Footer => Lines.Where(x => x.Text.Contains("Trang", StringComparison.Ordinal))
        .OrderBy(x => x.Y).FirstOrDefault();

    public IReadOnlyList<PdfTextRun> BodyTexts
    {
        get
        {
            var footer = Footer;
            return footer is null ? Texts : Texts.Where(x => !footer.Runs.Contains(x)).ToArray();
        }
    }
}

/// <summary>
/// Đọc vị trí chữ và hình vẽ từ luồng nội dung PDF (bộ phân tích ContentReader có sẵn trong PDFsharp).
/// Chỉ hỗ trợ tập toán tử mà PDFsharp/MigraDoc sinh ra cho báo cáo: q/Q, cm, BT/ET, Tf, TL, Td, TD, Tm, T*,
/// Tj, TJ, ', ", rg/g, re, m, l, c và các lệnh tô/viền.
/// TASK-045: phông ghép (Type0, Identity-H: PDFsharp dùng cho chuỗi có ký tự ngoài WinAnsi, như chữ Việt có dấu) lưu mã glyph 2 byte; đổi sang chữ
/// bằng bảng <c>/ToUnicode</c> của chính PDF, như trình đọc PDF làm khi chép/tìm chữ. Thiếu bảng hoặc thiếu mã → lỗi, không trả ký tự rác.
/// </summary>
internal static partial class PdfLayoutInspector
{
    public static IReadOnlyList<PdfPageLayout> Read(byte[] pdf)
    {
        using var stream = new MemoryStream(pdf);
        using var document = PdfReader.Open(stream, PdfDocumentOpenMode.Import);
        var pages = new List<PdfPageLayout>();
        for (var i = 0; i < document.PageCount; i++)
        {
            var page = document.Pages[i];
            var (texts, graphics) = ReadPage(ContentReader.ReadContent(page), ToUnicodeMaps(page));
            pages.Add(new PdfPageLayout(i + 1, page.Width.Point, page.Height.Point, texts, graphics));
        }
        return pages;
    }

    private static (List<PdfTextRun>, List<PdfGraphic>) ReadPage(CSequence content, Dictionary<string, Dictionary<int, string>> fonts)
    {
        Dictionary<int, string>? glyphs = null; // khác null: phông đang chọn là phông ghép
        var texts = new List<PdfTextRun>();
        var graphics = new List<PdfGraphic>();
        var stack = new Stack<(Matrix Ctm, double[]? Fill)>();
        var ctm = Matrix.Identity;
        double[]? fill = null;
        var tm = Matrix.Identity;
        var tlm = Matrix.Identity;
        double fontSize = 0, leading = 0;
        var path = new List<(double X, double Y)>();

        foreach (var op in Flatten(content).OfType<COperator>())
        {
            var a = op.Operands;
            switch (op.Name)
            {
                case "q": stack.Push((ctm, fill)); break;
                case "Q": if (stack.Count > 0) (ctm, fill) = stack.Pop(); break;
                case "cm": ctm = Matrix.From(a).Multiply(ctm); break;
                case "BT": tm = tlm = Matrix.Identity; break;
                case "Tf": fontSize = Number(a[1]); glyphs = fonts.GetValueOrDefault(((CName)a[0]).Name); break;
                case "TL": leading = Number(a[0]); break;
                case "Td": tm = tlm = Matrix.Translate(Number(a[0]), Number(a[1])).Multiply(tlm); break;
                case "TD":
                    leading = -Number(a[1]);
                    tm = tlm = Matrix.Translate(Number(a[0]), Number(a[1])).Multiply(tlm);
                    break;
                case "Tm": tm = tlm = Matrix.From(a); break;
                case "T*": tm = tlm = Matrix.Translate(0, -leading).Multiply(tlm); break;
                case "'":
                case "\"":
                    tm = tlm = Matrix.Translate(0, -leading).Multiply(tlm);
                    AddText(a[^1]);
                    break;
                case "Tj":
                case "TJ": AddText(a[0]); break;
                case "rg": fill = [Number(a[0]), Number(a[1]), Number(a[2])]; break;
                case "g": fill = [Number(a[0]), Number(a[0]), Number(a[0])]; break;
                case "re":
                {
                    double x = Number(a[0]), y = Number(a[1]), w = Number(a[2]), h = Number(a[3]);
                    path.Add(ctm.Apply(x, y)); path.Add(ctm.Apply(x + w, y)); path.Add(ctm.Apply(x, y + h)); path.Add(ctm.Apply(x + w, y + h));
                    break;
                }
                case "m":
                case "l": path.Add(ctm.Apply(Number(a[0]), Number(a[1]))); break;
                case "c": path.Add(ctm.Apply(Number(a[4]), Number(a[5]))); break;
                case "v":
                case "y": path.Add(ctm.Apply(Number(a[2]), Number(a[3]))); break;
                case "f": case "F": case "f*": case "B": case "B*": case "b": case "b*":
                    Emit(true); break;
                case "S": case "s":
                    Emit(false); break;
                case "n": path.Clear(); break; // đường cắt (clip), không vẽ
            }
        }
        return (texts, graphics);

        void AddText(CObject operand)
        {
            var text = operand switch
            {
                CString s => s.Value,
                CArray arr => string.Concat(arr.OfType<CString>().Select(x => x.Value)),
                _ => ""
            };
            if (glyphs is not null)
                text = string.Concat(text.Chunk(2).Select(pair => glyphs.TryGetValue(pair[0] << 8 | pair[1], out var chars)
                    ? chars : throw new InvalidOperationException($"/ToUnicode thiếu mã glyph {pair[0] << 8 | pair[1]:X4}.")));
            var m = tm.Multiply(ctm);
            var scale = Math.Sqrt(Math.Abs(m.A * m.D - m.B * m.C));
            texts.Add(new PdfTextRun(m.E, m.F, fontSize * scale, text));
        }

        void Emit(bool filled)
        {
            if (path.Count > 0)
                graphics.Add(new PdfGraphic(path.Min(p => p.X), path.Min(p => p.Y), path.Max(p => p.X), path.Max(p => p.Y),
                    filled, filled ? fill : null));
            path.Clear();
        }
    }

    [GeneratedRegex(@"begin(bfchar|bfrange)\s(.*?)end\1", RegexOptions.Singleline)]
    private static partial Regex CMapSection();

    [GeneratedRegex("<([0-9A-Fa-f]+)>")]
    private static partial Regex CMapHex();

    /// <summary>Tên phông trong trang → bảng mã glyph → chữ, chỉ cho phông ghép.</summary>
    private static Dictionary<string, Dictionary<int, string>> ToUnicodeMaps(PdfPage page)
    {
        var result = new Dictionary<string, Dictionary<int, string>>(StringComparer.Ordinal);
        if (page.Elements.GetDictionary("/Resources")?.Elements.GetDictionary("/Font") is not { } fonts) return result;
        foreach (var name in fonts.Elements.Keys)
        {
            var font = fonts.Elements.GetDictionary(name)!;
            if (font.Elements.GetName("/Subtype") != "/Type0") continue;
            var stream = font.Elements.GetDictionary("/ToUnicode")?.Stream ?? throw new InvalidOperationException($"Phông {name} không có /ToUnicode.");
            var map = new Dictionary<int, string>();
            foreach (Match section in CMapSection().Matches(Encoding.ASCII.GetString(stream.UnfilteredValue)))
            {
                var hex = CMapHex().Matches(section.Groups[2].Value).Select(m => m.Groups[1].Value).ToArray();
                static int Code(string h) => int.Parse(h, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                static string Chars(string h) => Encoding.BigEndianUnicode.GetString(Convert.FromHexString(h));
                if (section.Groups[1].Value == "bfchar")
                    for (var i = 0; i + 1 < hex.Length; i += 2) map[Code(hex[i])] = Chars(hex[i + 1]);
                else
                    for (var i = 0; i + 2 < hex.Length; i += 3)
                    {
                        var first = Chars(hex[i + 2]);
                        for (var code = Code(hex[i]); code <= Code(hex[i + 1]); code++)
                            map[code] = first[..^1] + (char)(first[^1] + code - Code(hex[i]));
                    }
            }
            result[name] = map;
        }
        return result;
    }

    private static IEnumerable<CObject> Flatten(CSequence sequence)
    {
        foreach (var item in sequence)
        {
            yield return item;
            if (item is CSequence nested and not CArray)
                foreach (var child in Flatten(nested)) yield return child;
        }
    }

    private static double Number(CObject value) => value switch
    {
        CInteger i => i.Value,
        CReal r => r.Value,
        _ => throw new InvalidOperationException($"Toán hạng không phải số: {value}")
    };

    private readonly record struct Matrix(double A, double B, double C, double D, double E, double F)
    {
        public static Matrix Identity => new(1, 0, 0, 1, 0, 0);
        public static Matrix Translate(double x, double y) => new(1, 0, 0, 1, x, y);
        public static Matrix From(CSequence a) => new(Number(a[0]), Number(a[1]), Number(a[2]), Number(a[3]), Number(a[4]), Number(a[5]));

        // this × other (quy ước vector hàng của PDF).
        public Matrix Multiply(Matrix o) => new(
            A * o.A + B * o.C, A * o.B + B * o.D,
            C * o.A + D * o.C, C * o.B + D * o.D,
            E * o.A + F * o.C + o.E, E * o.B + F * o.D + o.F);

        public (double X, double Y) Apply(double x, double y) => (x * A + y * C + E, x * B + y * D + F);
    }
}
