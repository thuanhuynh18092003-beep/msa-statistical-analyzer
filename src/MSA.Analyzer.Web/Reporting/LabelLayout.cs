using System.Globalization;
using System.Text;
using MSA.Analyzer.Infrastructure.Qr;

namespace MSA.Analyzer.Web.Reporting;

/// <summary>Một dòng chữ trên tem; tọa độ và cỡ chữ theo mm, gốc ở góc trên trái của tem.</summary>
public sealed record LabelLine(string Text, double X, double Baseline, double SizeMm, bool Bold);

/// <summary>Bố cục tem (mm). <see cref="QrEdge"/> gồm cả vùng trống 4 module mỗi bên.</summary>
public sealed record LabelLayout(double Width, double Height, double QrX, double QrY, double QrEdge, double TextWidth, IReadOnlyList<LabelLine> Lines)
{
    /// <summary>[SPEC] §4.4: module QR nhỏ nhất (mm). Ước lượng, NOT VERIFIED với máy in và thiết bị quét thật.</summary>
    public const double MinModuleMm = 0.5;

    private const double Gap = 1;
    /// <summary>Bề rộng dành cho chữ khi xếp ngang, trước khi thu nhỏ QR.</summary>
    private const double PreferredTextWidth = 18;
    /// <summary>Tem cao hơn rộng ít nhất chừng này (mm, sau khi trừ lề) thì đặt chữ dưới QR.</summary>
    private const double StackedMinTextHeight = 15;
    private const double LineHeight = 1.25;
    private const double Ascent = 1.0;
    private const double MaxSizeMm = 4;

    public double ModuleMm(int qrSize) => QrEdge / (qrSize + 2 * LabelQrRenderer.QuietZone);

    public double SmallestTextMm => Lines.Count == 0 ? 0 : Lines.Min(x => x.SizeMm);

    private sealed record Item(string Text, double Weight, bool Bold, string[]? Split = null);

    /// <param name="source">Dữ liệu tem (ba cột bất biến và cấu hình <c>Qr:Label:*</c>).</param>
    /// <param name="qrSize">Số module mỗi cạnh của ma trận QR (không tính vùng trống).</param>
    public static LabelLayout Create(LabelRenderSource source, int qrSize)
    {
        var (width, height, margin) = ((double)source.Label.WidthMm, (double)source.Label.HeightMm, (double)source.Label.MarginMm);
        double innerWidth = width - 2 * margin, innerHeight = height - 2 * margin;
        var smallest = MinModuleMm * (qrSize + 2 * LabelQrRenderer.QuietZone);
        double qrX, qrY, edge, textX, textY, textWidth, textHeight;
        if (innerHeight - innerWidth >= StackedMinTextHeight)
        {
            edge = innerWidth;
            (qrX, qrY) = (margin, margin);
            (textX, textY, textWidth, textHeight) = (margin, margin + edge, innerWidth, innerHeight - edge);
        }
        else
        {
            // Mặc định cạnh QR = chiều cao tem − 2 × lề ([SPEC] §4.2); tem hẹp thì nhường chỗ cho chữ, không nhỏ hơn module tối thiểu.
            edge = Math.Min(innerHeight, Math.Max(smallest, innerWidth - Gap - PreferredTextWidth));
            (qrX, qrY) = (margin, (height - edge) / 2);
            (textX, textY, textWidth, textHeight) = (margin + edge + Gap, margin, innerWidth - edge - Gap, innerHeight);
        }
        return new(width, height, qrX, qrY, edge, textWidth, Fit(Items(source), textX, textY, textWidth, textHeight));
    }

    private static List<Item> Items(LabelRenderSource source)
    {
        var c = source.Content;
        var words = c.ResultText.Split(' ');
        var items = new List<Item>
        {
            new(c.Title, 1.1, true),
            new(c.ResultText, 1.4, true, words.Length < 4 ? null : [string.Join(' ', words[..2]), string.Join(' ', words[2..])]),
            new(c.StudyCode, 1.1, true),
            new(source.DisplayNumber, 1.1, false),
            new("Run " + c.Run, 1, false),
            new("Phân tích " + c.AnalysisDate, 1, false, ["Phân tích", c.AnalysisDate]),
            new("Phê duyệt " + c.ApprovalDate, 1, false, ["Phê duyệt", c.ApprovalDate])
        };
        // Tem tạo trước TASK-045 không có nhãn múi giờ: không in, không suy đoán (ADR-007 §30.4).
        if (!string.IsNullOrWhiteSpace(c.TimeZone)) items.Add(new("Giờ " + c.TimeZone, 1, false));
        if (source.Label.IncludeMetrics)
        {
            items.Add(new("%GRR " + c.GrrPercent, 1, false, ["%GRR", c.GrrPercent]));
            items.Add(new("ndc " + c.Ndc, 1, false));
            items.Add(new("%Tolerance " + c.TolerancePercent, 1, false, ["%Tolerance", c.TolerancePercent]));
        }
        items.RemoveAll(x => string.IsNullOrWhiteSpace(x.Text)); // chỉ mã Study có thể rỗng sau khi lọc ký tự
        return items;
    }

    /// <summary>
    /// Chọn cách ngắt dòng (không ngắt, chỉ ngắt kết luận, ngắt mọi dòng ngắt được) theo cỡ chữ nhỏ nhất và cỡ chữ của kết luận: chữ nhỏ nhất
    /// phải đọc được, kết luận phải nổi bật.
    /// </summary>
    private static List<LabelLine> Fit(List<Item> items, double x, double y, double width, double height)
    {
        List<LabelLine>? best = null;
        double bestScore = 0;
        foreach (var split in new Func<Item, bool>[] { _ => false, i => i.Bold, _ => true })
        {
            var lines = items.SelectMany(i => i.Split is { } parts && split(i) ? parts.Select(p => i with { Text = p }) : [i]).ToList();
            var candidate = Arrange(lines, x, y, width, height);
            var score = candidate.Min(l => l.SizeMm) + 0.5 * candidate[1].SizeMm; // dòng thứ hai luôn là (phần đầu của) kết luận
            if (best is null || score > bestScore * 1.02) (best, bestScore) = (candidate, score);
        }
        return best!;
    }

    private static List<LabelLine> Arrange(List<Item> items, double x, double y, double width, double height)
    {
        var limits = items.Select(i => width / LabelText.WidthEm(i.Text, i.Bold)).ToArray();
        double Size(int i, double scale) => Math.Min(items[i].Weight * scale, limits[i]);
        double Total(double scale) => Enumerable.Range(0, items.Count).Sum(i => Size(i, scale) * LineHeight);
        double low = 0, high = MaxSizeMm;
        if (Total(high) <= height) low = high;
        else
            for (var step = 0; step < 40; step++)
            {
                var middle = (low + high) / 2;
                if (Total(middle) <= height) low = middle; else high = middle;
            }
        var top = y + (height - Total(low)) / 2;
        var lines = new List<LabelLine>(items.Count);
        for (var i = 0; i < items.Count; i++)
        {
            var size = Size(i, low);
            lines.Add(new(items[i].Text, x, top + size * Ascent, size, items[i].Bold));
            top += size * LineHeight;
        }
        return lines;
    }
}

/// <summary>
/// Độ rộng chữ ước lượng (em) theo bảng của Arial/Helvetica, dùng cho SVG vì máy chủ không biết phông của trình duyệt (có thể không có phông nào
/// trên máy chủ). Chữ có dấu tính theo chữ gốc; ký tự ngoài bảng tính 1 em. Kết quả đã cộng 4 % dự phòng.
/// </summary>
internal static class LabelText
{
    private const double Reserve = 1.04;

    private static readonly int[] Regular =
    [
        278, 278, 355, 556, 556, 889, 667, 191, 333, 333, 389, 584, 278, 333, 278, 278, 556, 556, 556, 556, 556, 556, 556, 556, 556, 556, 278, 278, 584, 584, 584, 556,
        1015, 667, 667, 722, 722, 667, 611, 778, 722, 278, 500, 667, 556, 833, 722, 778, 667, 778, 722, 667, 611, 722, 667, 944, 667, 667, 611, 278, 278, 278, 469, 556,
        333, 556, 556, 500, 556, 556, 278, 556, 556, 222, 222, 500, 222, 833, 556, 556, 556, 556, 333, 500, 278, 556, 500, 722, 500, 500, 500, 334, 260, 334, 584
    ];

    private static readonly int[] Bold =
    [
        278, 333, 474, 556, 556, 889, 722, 238, 333, 333, 389, 584, 278, 333, 278, 278, 556, 556, 556, 556, 556, 556, 556, 556, 556, 556, 333, 333, 584, 584, 584, 611,
        975, 722, 722, 722, 722, 667, 611, 778, 722, 278, 556, 722, 611, 833, 722, 778, 667, 778, 722, 667, 611, 722, 667, 944, 667, 667, 611, 333, 278, 333, 584, 556,
        333, 556, 611, 556, 611, 556, 333, 611, 611, 278, 278, 556, 278, 889, 611, 611, 611, 611, 389, 556, 333, 611, 556, 778, 556, 556, 500, 389, 280, 389, 584
    ];

    public static double WidthEm(string text, bool bold)
    {
        var table = bold ? Bold : Regular;
        var total = 0;
        foreach (var rune in text.Normalize(NormalizationForm.FormD).EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) == UnicodeCategory.NonSpacingMark)
            {
                if (rune.Value == 0x031B) total += 100; // móc của ơ, ư làm chữ rộng thêm
                continue;
            }
            var value = rune.Value switch { 'Đ' => 'D', 'đ' => 'd', 0xA0 or 0x202F => ' ', _ => rune.Value };
            total += value is >= 32 and < 127 ? table[value - 32] : 1000;
        }
        return Math.Max(total, 1) / 1000.0 * Reserve;
    }
}
