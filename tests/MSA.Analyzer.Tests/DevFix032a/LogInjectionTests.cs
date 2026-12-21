using System.Globalization;
using System.Net;
using System.Text;
using MSA.Analyzer.Tests.Http;
using MSA.Analyzer.Tests.Task032;
using MSA.Analyzer.Web.Hosting;
using Serilog.Events;
using Serilog.Parsing;

namespace MSA.Analyzer.Tests.DevFix032a;

/// <summary>
/// DEV-FIX-032A (SR-032-03, CWE-117): giá trị người dùng chứa CR/LF hay ký tự điều khiển không tạo được dòng log giả —
/// cả trong tệp log Serilog (bộ định dạng chung <see cref="SafeLogFormatter"/>) lẫn console (<see cref="LogText.Safe"/> tại chỗ gọi).
/// </summary>
public sealed class LogInjectionTests
{
    private const string Forged = "2026-12-21 03:00:00.000Z [ERR] Microsoft.AspNetCore.Server FORGED-LINE admin da xoa CSDL";
    private const string Escaped = @"X\r\n2026-12-21 03:00:00.000Z [ERR]";

    [Theory]
    [InlineData("WG-01", "WG-01")]
    [InlineData("a\r\nb", @"a\r\nb")]
    [InlineData("a\nb\rc\td", @"a\nb\rc\td")]
    [InlineData("x\u0085y\u2028z\u2029", @"x\u0085y\u2028z\u2029")]
    [InlineData("\u001b[31mđỏ\u007f", @"\u001B[31mđỏ\u007F")]
    [InlineData(@"C:\MSAData\msa-analyzer.db", @"C:\MSAData\msa-analyzer.db")]
    [InlineData("Mã nghiên cứu", "Mã nghiên cứu")]
    public void Escape_ReplacesLineBreaksAndControlCharacters_Only(string input, string expected) =>
        Assert.Equal(expected, LogText.Escape(input));

    [Fact]
    public void Safe_EscapesThenTruncates_AndMarksNull()
    {
        Assert.Equal("-", LogText.Safe(null));
        Assert.Equal(@"ab\r\n", LogText.Safe("ab\r\n", 10));
        Assert.Equal("abcd…(+6 ký tự)", LogText.Safe("abcdefghij", 4));
        Assert.Equal(LogText.DefaultMaxLength + "…(+1 ký tự)".Length, LogText.Safe(new string('x', LogText.DefaultMaxLength + 1)).Length);
    }

    private sealed class Weird
    {
        public override string ToString() => "obj\r\n" + Forged;
    }

    private static string Render(LogEvent logEvent)
    {
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        new SafeLogFormatter(FileLogging.OutputTemplate, CultureInfo.InvariantCulture).Format(logEvent, writer);
        return writer.ToString();
    }

    /// <summary>Mọi dạng giá trị thuộc tính (chuỗi, đối tượng ToString, mảng, cấu trúc, từ điển) và thông điệp ngoại lệ đều bị thoát.</summary>
    [Fact]
    public void SafeLogFormatter_EmitsOneEventLine_AndIndentedExceptionLines_ForAnyPropertyShape()
    {
        var template = new MessageTemplateParser().Parse("Không thể tạo {StudyCode} {Obj} {List} {Struct} {Map} {Count}");
        var exception = new InvalidOperationException("Lỗi\r\n" + Forged);
        var logEvent = new LogEvent(new DateTimeOffset(2026, 12, 21, 4, 0, 0, TimeSpan.Zero), LogEventLevel.Warning, exception, template,
        [
            new("StudyCode", new ScalarValue("X\r\n" + Forged)),
            new("Obj", new ScalarValue(new Weird())),
            new("List", new SequenceValue([new ScalarValue("l\n" + Forged)])),
            new("Struct", new StructureValue([new LogEventProperty("P", new ScalarValue("s\n" + Forged))], "T")),
            new("Map", new DictionaryValue([new(new ScalarValue("k\n" + Forged), new ScalarValue("v\n" + Forged))])),
            new("Count", new ScalarValue(42)),
            new("SourceContext", new ScalarValue("MSA.Test")),
            new("CorrelationId", new ScalarValue("c1"))
        ]);

        var text = Render(logEvent);
        var lines = text.Split(Environment.NewLine).Where(l => l.Length > 0).ToArray();
        Assert.StartsWith("2026-12-21 04:00:00.000Z [WRN] MSA.Test", lines[0]);
        Assert.All(lines.Skip(1), l => Assert.StartsWith(SafeLogFormatter.ExceptionIndent, l));
        Assert.DoesNotContain(lines, l => l.StartsWith("2026-12-21 03:00", StringComparison.Ordinal));
        Assert.Contains(@"X\r\n" + Forged, lines[0]);
        Assert.Contains(@"obj\r\n" + Forged, lines[0]);
        // Chuỗi trong mảng/cấu trúc/từ điển được dựng dạng JSON (dấu \ nhân đôi), vẫn trên cùng một dòng.
        Assert.Equal(6, lines[0].Split("FORGED-LINE").Length - 1);
        Assert.Contains(" 42", lines[0]);
        Assert.Contains(SafeLogFormatter.ExceptionIndent + "System.InvalidOperationException: Lỗi" + Environment.NewLine, text);
        Assert.Contains(SafeLogFormatter.ExceptionIndent + Forged, text);
        Assert.Equal(new[] { '\n' }, text.Where(c => char.IsControl(c) && c != '\r').Distinct().ToArray());
    }

    /// <summary>
    /// Tái hiện SR-032-03 qua HTTP (Production, log tệp bật): <c>Input.Code</c> chứa CR/LF và một dòng log giả. Tệp log và console không có
    /// dòng nào bắt đầu bằng dòng giả; giá trị nằm trên đúng dòng Warning của <c>CreateModel</c>, đã thoát.
    /// </summary>
    [Fact]
    public async Task ForgedLineInStudyCode_DoesNotCreateLogLine_InFileOrConsole()
    {
        using var temp = new Task032Support.TempDir();
        var logs = Directory.CreateDirectory(temp.Combine("logs")).FullName;
        await using var app = await WebAppProcess.StartAsync(["--Logging:File:Path", Path.Combine(logs, "msa-.log")]);
        using var client = app.CreateClient();
        var form = Task032Support.StudyForm(WebAppProcess.Antiforgery(await client.GetStringAsync("/Studies/Create")), "SR-032-03");
        form["Input.Code"] = "X\r\n" + Forged;
        using (var response = await client.PostAsync("/Studies/Create", new FormUrlEncodedContent(form)))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        string all = "";
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            all = string.Concat(Directory.GetFiles(logs, "msa-*.log").Order(StringComparer.Ordinal).Select(ReadShared));
            if (all.Contains(Escaped, StringComparison.Ordinal) && app.Log.Contains(Escaped, StringComparison.Ordinal)) break;
            await Task.Delay(200);
        }
        foreach (var (name, text) in new[] { ("tệp log", all), ("console", app.Log) })
        {
            var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
            Assert.DoesNotContain(lines, l => l.TrimStart().StartsWith(Forged, StringComparison.Ordinal));
            var line = Assert.Single(lines, l => l.Contains(Escaped, StringComparison.Ordinal));
            // Giá trị đã thoát và cắt còn 64 ký tự (LogText.Safe tại CreateModel).
            Assert.Contains("ký tự)", line);
            Assert.True(line.Contains("Không thể tạo nghiên cứu", StringComparison.Ordinal), $"{name}: {line}");
        }
    }

    private static string ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
