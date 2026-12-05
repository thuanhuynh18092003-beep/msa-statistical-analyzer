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
/// </summary>
internal static class PdfLayoutInspector
{
    public static IReadOnlyList<PdfPageLayout> Read(byte[] pdf)
    {
        using var stream = new MemoryStream(pdf);
        using var document = PdfReader.Open(stream, PdfDocumentOpenMode.Import);
        var pages = new List<PdfPageLayout>();
        for (var i = 0; i < document.PageCount; i++)
        {
            var page = document.Pages[i];
            var (texts, graphics) = ReadPage(ContentReader.ReadContent(page));
            pages.Add(new PdfPageLayout(i + 1, page.Width.Point, page.Height.Point, texts, graphics));
        }
        return pages;
    }

    private static (List<PdfTextRun>, List<PdfGraphic>) ReadPage(CSequence content)
    {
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
                case "Tf": fontSize = Number(a[1]); break;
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
