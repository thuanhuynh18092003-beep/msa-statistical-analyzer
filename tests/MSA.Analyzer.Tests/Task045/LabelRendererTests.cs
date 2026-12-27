using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using MSA.Analyzer.Infrastructure.Entities;
using MSA.Analyzer.Infrastructure.Qr;
using MSA.Analyzer.Tests.Http;
using MSA.Analyzer.Tests.Reporting;
using MSA.Analyzer.Tests.Task036;
using MSA.Analyzer.Web.Hosting;
using MSA.Analyzer.Web.Reporting;

namespace MSA.Analyzer.Tests.Task045;

/// <summary>TASK-045: bố cục tem, SVG, PDF, QR, <c>Qr:Label:*</c>, stylesheet in (AC-QR-31, 33, 39, 40, 42, 43).</summary>
public sealed partial class LabelRendererTests
{
    internal const string Payload = "HTTPS://MSA.NHAMAY.LOCAL/Q/ABCDEFGHIJKLMNOPQRSTUV2345";

    static LabelRendererTests() => ReportFixtures.EnsurePdfFont();

    private static GrrLabelContent Content(string result = "ĐẠT CÓ ĐIỀU KIỆN", string code = "ĐO-ĐƯỜNG KÍNH-0001", string? zone = "UTC+7") =>
        new("web-v1", "MSA GR&R", result, code, "1a2b3c4d", "27/12/2026", "28/12/2026", "12,3456%", "5", "N/A", zone);

    internal static LabelRenderSource Source(decimal width = 50, decimal height = 30, decimal margin = 2, string payload = Payload, bool metrics = true,
        GrrLabelContent? content = null) => new(Guid.NewGuid(), "QR-20261228-0042", payload, content ?? Content(),
        new QrLabelOptions { WidthMm = width, HeightMm = height, MarginMm = margin, IncludeMetrics = metrics });

    /// <summary>Khổ mặc định, khổ nhỏ nhất qua được kiểm khởi động với URL này, khổ lớn nhất, tem đứng, số lẻ.</summary>
    public static TheoryData<double, double, double> Sizes => new() { { 50, 30, 2 }, { 30, 20.5, 1 }, { 150, 100, 10 }, { 40, 80, 3 }, { 62.5, 29.25, 1.5 }, { 30, 100, 1 } };

    [Theory]
    [MemberData(nameof(Sizes))]
    public void Svg_AndBothPdfs_DecodeToExactPayload_AtExactSize_TextInsideLabel(double width, double height, double margin)
    {
        var source = Source((decimal)width, (decimal)height, (decimal)margin);
        var svg = LabelSvg.Render(source);
        var fromSvg = QrReader.FromSvg(svg);
        Assert.Equal(Payload, QrReader.Decode(fromSvg.Modules).Text);
        Assert.Contains($"width=\"{width.ToString(CultureInfo.InvariantCulture)}mm\" height=\"{height.ToString(CultureInfo.InvariantCulture)}mm\"", svg, StringComparison.Ordinal);
        AssertPlacement(fromSvg, 0);

        var label = QrReader.FromPdf(LabelPdfRenderer.RenderLabel(source));
        Assert.Equal(Payload, QrReader.Decode(label.Qr.Modules).Text);
        Assert.InRange(label.PageWidthMm, width - 0.1, width + 0.1);
        Assert.InRange(label.PageHeightMm, height - 0.1, height + 0.1);
        AssertPlacement(label.Qr, 0);

        var a4 = QrReader.FromPdf(LabelPdfRenderer.RenderA4(source));
        Assert.Equal(Payload, QrReader.Decode(a4.Qr.Modules).Text);
        Assert.InRange(a4.PageWidthMm, 209.9, 210.1);
        Assert.InRange(a4.PageHeightMm, 296.9, 297.1);
        AssertPlacement(a4.Qr, LabelPdfRenderer.A4OffsetMm);
        Assert.Equal(label.Qr.ModuleMm, a4.Qr.ModuleMm, 3); // cùng kích thước thật

        void AssertPlacement(QrImage qr, double offset)
        {
            Assert.True(qr.ModuleMm >= LabelLayout.MinModuleMm - 1e-3, $"module {qr.ModuleMm}");
            var quiet = LabelQrRenderer.QuietZone * qr.ModuleMm;
            // Vùng trống 4 module nằm trong lề tem.
            Assert.True(qr.Left - quiet >= offset + margin - 0.01 && qr.Top - quiet >= offset + margin - 0.01);
            Assert.True(qr.Left + qr.Size * qr.ModuleMm + quiet <= offset + width - margin + 0.01);
            Assert.True(qr.Top + qr.Size * qr.ModuleMm + quiet <= offset + height - margin + 0.01);
        }
        // Chữ nằm trong lề, không đè vùng trống của QR (đo bằng phông thật trong PDF).
        var page = Assert.Single(PdfLayoutInspector.Read(LabelPdfRenderer.RenderLabel(source)));
        const double Mm = 25.4 / 72;
        var layout = LabelLayout.Create(source, fromSvg.Size);
        Assert.Equal(layout.Lines.Count, page.Texts.Count);
        foreach (var line in layout.Lines)
        {
            Assert.InRange(line.X, margin - 0.01, width - margin);
            Assert.True(line.Baseline - 0.95 * line.SizeMm >= margin - 0.01 && line.Baseline + 0.22 * line.SizeMm <= height - margin + 0.01, line.Text);
            Assert.True(line.X >= layout.QrX + layout.QrEdge || line.Baseline - 0.95 * line.SizeMm >= layout.QrY + layout.QrEdge - 0.01, line.Text + " đè QR");
        }
        Assert.All(page.Texts, t => Assert.InRange(t.X * Mm, margin - 0.01, width));
    }

    /// <summary>[SPEC] §4.2: đủ trường, đúng thứ tự, tiếng Việt có dấu, cả trong PDF; số tem từ cột riêng; hai ngày có nhãn múi giờ.</summary>
    [Fact]
    public void AllFields_AppearInSvgAndPdf_VietnameseWithDiacritics()
    {
        var source = Source();
        string[] expected = ["MSA GR&R", "ĐẠT CÓ", "ĐIỀU KIỆN", "ĐO-ĐƯỜNG KÍNH-0001", "QR-20261228-0042", "Run 1a2b3c4d", "Phân tích 27/12/2026",
            "Phê duyệt 28/12/2026", "Giờ UTC+7", "%GRR 12,3456%", "ndc 5", "%Tolerance N/A"];
        Assert.Equal(expected, Texts(LabelSvg.Render(source)));
        var page = Assert.Single(PdfLayoutInspector.Read(LabelPdfRenderer.RenderLabel(source)));
        Assert.Equal(expected, page.Lines.Select(l => l.Text));

        var pass = Texts(LabelSvg.Render(Source(content: Content("ĐẠT"))));
        Assert.Equal("ĐẠT", pass[1]);
        Assert.DoesNotContain(Texts(LabelSvg.Render(Source(metrics: false))), t => t.Contains('%') || t.StartsWith("ndc", StringComparison.Ordinal));
        // Tem tạo trước TASK-045: không có nhãn, không suy đoán.
        var old = Texts(LabelSvg.Render(Source(content: Content(zone: null))));
        Assert.DoesNotContain(old, t => t.Contains("UTC", StringComparison.Ordinal) || t.StartsWith("Giờ", StringComparison.Ordinal));
        Assert.Contains("Phân tích 27/12/2026", old);
    }

    [GeneratedRegex("<text[^>]*>([^<]*)</text>")]
    private static partial Regex TextElement();

    internal static string[] Texts(string svg) => TextElement().Matches(svg).Select(m => WebUtility.HtmlDecode(m.Groups[1].Value)).ToArray();

    [Fact]
    public void Svg_HasNoInlineStyleOrScript_AndEncodesStudyCode()
    {
        var svg = LabelSvg.Render(Source(content: Content(code: "<b onx=\"1\">&'")));
        Assert.Empty(InlineCodeScanner.Find(svg));
        Assert.DoesNotContain("style", svg, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<b ", svg, StringComparison.Ordinal);
        Assert.Contains("<b onx=\"1\">&'", Texts(svg));
    }

    [Fact]
    public void QrMatrix_IsVersion3_LevelM_AndDiffersByPayload()
    {
        var qr = QrReader.FromSvg(LabelSvg.Render(Source()));
        Assert.Equal((29, (Payload, 3)), (qr.Size, QrReader.Decode(qr.Modules)));
        Assert.Equal(26 / 37.0, qr.ModuleMm, 4); // cạnh QR mặc định = 30 − 2 × 2
        var other = Payload[..^1] + "6";
        Assert.Equal(other, QrReader.Decode(QrReader.FromSvg(LabelSvg.Render(Source(payload: other))).Modules).Text);
    }

    [Fact]
    public void PdfFileName_IsSafeAscii()
    {
        var source = Source(62.5m, 29.25m);
        Assert.Equal("tem-QR-20261228-0042-62.5x29.25mm.pdf", LabelPdfRenderer.FileName(source, a4: false));
        Assert.Equal("tem-QR-20261228-0042-A4.pdf", LabelPdfRenderer.FileName(source, a4: true));
        Assert.Equal("tem-QR-1-A4.pdf", LabelPdfRenderer.FileName(source with { DisplayNumber = "QR-1\"/\\đ\r\n" }, a4: true));
    }

    [Fact]
    public void A4_HasCropMarksOutsideLabel_AndScaleNote()
    {
        var page = Assert.Single(PdfLayoutInspector.Read(LabelPdfRenderer.RenderA4(Source())));
        Assert.Contains(page.Lines, l => l.Text.Contains("tỉ lệ 100 %", StringComparison.Ordinal) && l.Text.Contains("50 × 30 mm", StringComparison.Ordinal));
        const double Mm = 25.4 / 72;
        var marks = page.Graphics.Where(g => !g.Filled).ToArray();
        Assert.Equal(8, marks.Length);
        foreach (var mark in marks)
        {
            double left = mark.MinX * Mm, right = mark.MaxX * Mm, top = 297 - mark.MaxY * Mm, bottom = 297 - mark.MinY * Mm;
            Assert.True(right <= 10 - 0.9 || left >= 60 + 0.9 || bottom <= 10 - 0.9 || top >= 40 + 0.9, $"dấu cắt đè tem: {left};{top}");
        }
    }

    // ───────────── AC-QR-42: Qr:Label:* ─────────────

    private static QrOptions Read(params (string Key, string? Value)[] values) => QrOptions.FromConfiguration(new ConfigurationBuilder()
        .AddInMemoryCollection(new[] { ("Qr:Enabled", (string?)"true"), ("Qr:PublicBaseUrl", "https://msa.nhamay.local"), ("AllowedHosts", "msa.nhamay.local") }
            .Concat(values).GroupBy(v => v.Item1).Select(g => new KeyValuePair<string, string?>(g.Key, g.Last().Item2))).Build());

    [Fact]
    public void LabelOptions_DefaultsAndInvariantDecimals_UnderVietnameseCulture()
    {
        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("vi-VN");
            Assert.Equal(new QrLabelOptions { WidthMm = 50, HeightMm = 30, MarginMm = 2, IncludeMetrics = true, RenderMaxPerUserPerHour = 10 }, Read().Label);
            var custom = Read(("Qr:Label:WidthMm", "62.5"), ("Qr:Label:HeightMm", "40"), ("Qr:Label:MarginMm", "1.25"), ("Qr:Label:IncludeMetrics", "false"),
                ("Qr:Label:RenderMaxPerUserPerHour", "3")).Label;
            Assert.Equal((62.5m, 40m, 1.25m, false, 3), (custom.WidthMm, custom.HeightMm, custom.MarginMm, custom.IncludeMetrics, custom.RenderMaxPerUserPerHour));
            Assert.Equal("@page { size: 62.5mm 40mm; margin: 0; }\n@media print { html, body, .label-sheet { width: 62.5mm; height: 40mm; } }\n",
                LabelPrinting.Stylesheet(custom));
        }
        finally { CultureInfo.CurrentCulture = culture; }
    }

    [Theory]
    [InlineData("Qr:Label:WidthMm", "29.99")]
    [InlineData("Qr:Label:WidthMm", "150.01")]
    [InlineData("Qr:Label:WidthMm", "62,5")]
    [InlineData("Qr:Label:WidthMm", "1e2")]
    [InlineData("Qr:Label:HeightMm", "19")]
    [InlineData("Qr:Label:HeightMm", "101")]
    [InlineData("Qr:Label:HeightMm", "30.123")]
    [InlineData("Qr:Label:MarginMm", "0.9")]
    [InlineData("Qr:Label:MarginMm", "11")]
    [InlineData("Qr:Label:MarginMm", "-2")]
    [InlineData("Qr:Label:IncludeMetrics", "khong")]
    [InlineData("Qr:Label:RenderMaxPerUserPerHour", "0")]
    [InlineData("Qr:Label:RenderMaxPerUserPerHour", "9999")]
    [InlineData("Qr:Label:Width", "77.7")]
    public void LabelOptions_Invalid_StopStartup_NamingKeyWithoutValue(string key, string value)
    {
        var error = Assert.Throws<InvalidOperationException>(() => Read((key, value)));
        Assert.Contains($"'{key}'", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain($"'{value}'", error.Message, StringComparison.Ordinal);
        if (value.Length > 3) Assert.DoesNotContain(value, error.Message, StringComparison.Ordinal);
        // ADR-007 §31: chỉ kiểm khi bật.
        Assert.False(Read((key, value), ("Qr:Enabled", "false")).Enabled);
    }

    [Theory]
    [InlineData("30", "20.5", "1", true)]   // 18,5 mm / 37 module = đúng 0,5 mm
    [InlineData("30", "20.4", "1", false)]
    [InlineData("50", "30", "5.76", false)]
    [InlineData("50", "30", "5.75", true)]
    [InlineData("150", "20", "2", false)]
    public void ModuleBelowHalfMillimetre_StopsStartup(string width, string height, string margin, bool accepted)
    {
        var options = Read(("Qr:Label:WidthMm", width), ("Qr:Label:HeightMm", height), ("Qr:Label:MarginMm", margin));
        if (accepted) { LabelPrinting.Validate(options); return; }
        var error = Assert.Throws<InvalidOperationException>(() => LabelPrinting.Validate(options));
        foreach (var key in new[] { "Qr:Label:HeightMm", "Qr:Label:WidthMm", "Qr:Label:MarginMm", "Qr:PublicBaseUrl" }) Assert.Contains($"'{key}'", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("nhamay", error.Message, StringComparison.OrdinalIgnoreCase);
        LabelPrinting.Validate(options with { Enabled = false });
    }

    [Fact]
    public void ModuleCheck_UsesRealUrlLength()
    {
        // Tên máy chủ dài làm QR lên version cao hơn: khổ 30 × 20,5 đạt với tên ngắn nhưng không đạt với tên dài.
        var longHost = "may-chu-msa-xuong-co-khi.nhamay.local";
        var options = Read(("Qr:PublicBaseUrl", "https://" + longHost), ("AllowedHosts", longHost), ("Qr:Label:WidthMm", "30"), ("Qr:Label:HeightMm", "20.5"), ("Qr:Label:MarginMm", "1"));
        Assert.Throws<InvalidOperationException>(() => LabelPrinting.Validate(options));
    }

    [Fact]
    public async Task WebApp_ModuleTooSmall_DoesNotStart_NamingKeys()
    {
        var error = await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            await using var app = await WebAppProcess.StartAsync([.. Task044.QrHttpTests.EnabledArgs, "--Qr:Label:HeightMm", "20"]);
        });
        Assert.Contains("Qr:Label:HeightMm", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Now listening", error.Message, StringComparison.Ordinal);
    }

    private sealed class CountingLogger : ILogger
    {
        public int Warnings { get; private set; }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning) Warnings++;
        }
    }

    [Fact]
    public void SmallText_IsWarnedAtStartup_DefaultSizeIsNot()
    {
        int Warnings(QrOptions options)
        {
            var logger = new CountingLogger();
            LabelPrinting.WarnIfTextIsSmall(options, logger);
            return logger.Warnings;
        }
        Assert.Equal(0, Warnings(Read()));
        Assert.Equal(1, Warnings(Read(("Qr:Label:WidthMm", "30"), ("Qr:Label:HeightMm", "20.5"), ("Qr:Label:MarginMm", "1"))));
        Assert.Equal(0, Warnings(new QrOptions()));
    }

    // ───────────── AC-QR-33, AC-QR-43: test tĩnh ─────────────

    private static string Root()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "MSA.StatisticalAnalyzer.slnx"))) return dir.FullName;
        throw new InvalidOperationException("Không tìm thấy thư mục gốc.");
    }

    [Fact]
    public void QrLibrary_IsReferencedByWebOnly_PinnedCentrally_PdfSharpUnchanged()
    {
        var props = File.ReadAllText(Path.Combine(Root(), "Directory.Packages.props"));
        Assert.Contains("<PackageVersion Include=\"Net.Codecrete.QrCodeGenerator\" Version=\"3.2.1\" />", props, StringComparison.Ordinal);
        Assert.Contains("<PackageVersion Include=\"PDFsharp-MigraDoc\" Version=\"6.2.4\" />", props, StringComparison.Ordinal);
        var users = Directory.EnumerateFiles(Root(), "*.csproj", SearchOption.AllDirectories)
            .Where(f => File.ReadAllText(f).Contains("Net.Codecrete.QrCodeGenerator", StringComparison.Ordinal)).Select(Path.GetFileName);
        Assert.Equal(["MSA.Analyzer.Web.csproj"], users);
    }

    [GeneratedRegex(@"\b(HttpClient|WebClient|WebRequest|Socket|TcpClient|UdpClient|Dns|NamedPipe\w*|Process)\b|\bFile\.(?!ReadAllBytes)\w+|\bFileStream\b|\bStreamWriter\b|\bDirectory\.\w+|https?://(?!www\.w3\.org/2000/svg)")]
    private static partial Regex NetworkOrDiskAccess();

    [Fact]
    public void LabelCode_HasNoNetworkOrDiskAccess()
    {
        var src = Path.Combine(Root(), "src");
        string[] files =
        [
            "MSA.Analyzer.Infrastructure/Qr/LabelRenderService.cs", "MSA.Analyzer.Infrastructure/Qr/QrRunEvaluator.cs", "MSA.Analyzer.Infrastructure/Qr/LabelContentBuilder.cs",
            "MSA.Analyzer.Web/Reporting/LabelLayout.cs", "MSA.Analyzer.Web/Reporting/LabelQrRenderer.cs", "MSA.Analyzer.Web/Reporting/LabelSvg.cs",
            "MSA.Analyzer.Web/Reporting/LabelPdfRenderer.cs", "MSA.Analyzer.Web/Hosting/LabelPrinting.cs", "MSA.Analyzer.Web/Pages/Labels/Label.cshtml",
            "MSA.Analyzer.Web/Pages/Labels/Label.cshtml.cs", "MSA.Analyzer.Web/Pages/Shared/_LabelLayout.cshtml", "MSA.Analyzer.Web/wwwroot/js/pages/label-print.js"
        ];
        var found = files.SelectMany(f => NetworkOrDiskAccess().Matches(File.ReadAllText(Path.Combine(src, f))).Select(m => $"{f}: {m.Value}")).ToList();
        Assert.True(found.Count == 0, string.Join("\n", found));
        Assert.Equal("new HttpClient", "new " + NetworkOrDiskAccess().Match("var c = new HttpClient();").Value);
        Assert.Matches(NetworkOrDiskAccess(), "File.WriteAllBytes(x, y)");
        // Mọi tệp nguồn dùng thư viện QR nằm trong danh sách trên (tệp mới phải được thêm vào).
        var users = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories).Where(f => !Regex.IsMatch(f, @"[\\/](bin|obj)[\\/]"))
            .Where(f => File.ReadAllText(f).Contains("Net.Codecrete", StringComparison.Ordinal)).Select(f => Path.GetRelativePath(src, f).Replace('\\', '/'));
        Assert.Equal(["MSA.Analyzer.Web/Reporting/LabelQrRenderer.cs"], users);
    }
}
