using System.Globalization;
using System.Text;
using Serilog.Events;
using Serilog.Formatting;
using Serilog.Formatting.Display;

namespace MSA.Analyzer.Web.Hosting;

/// <summary>
/// DEV-FIX-032A (SR-032-03, CWE-117): chống chèn dòng log giả. Giá trị do người dùng gửi không được đưa ký tự xuống dòng hay ký tự điều khiển
/// vào nhật ký: <c>\r</c>, <c>\n</c>, <c>\t</c> thành <c>\r</c>, <c>\n</c>, <c>\t</c> dạng chữ; ký tự điều khiển khác (C0, DEL, C1 gồm U+0085) và
/// U+2028/U+2029 thành <c>\uXXXX</c>. Không đổi ký tự khác (tiếng Việt có dấu, dấu <c>\</c> của đường dẫn Windows giữ nguyên).
/// </summary>
public static class LogText
{
    /// <summary>Độ dài tối đa mặc định của một giá trị người dùng trong log (cắt phần dư, ghi số ký tự bị bỏ).</summary>
    public const int DefaultMaxLength = 200;

    public static bool NeedsEscape(string value)
    {
        foreach (var c in value)
            if (IsUnsafe(c)) return true;
        return false;
    }

    private static bool IsUnsafe(char c) => char.IsControl(c) || c is (char)0x2028 or (char)0x2029;

    /// <summary>Thoát ký tự xuống dòng/điều khiển; chuỗi không có ký tự đó được trả nguyên (không cấp phát).</summary>
    public static string Escape(string value)
    {
        if (!NeedsEscape(value)) return value;
        var builder = new StringBuilder(value.Length + 8);
        foreach (var c in value)
        {
            switch (c)
            {
                case '\r': builder.Append(@"\r"); break;
                case '\n': builder.Append(@"\n"); break;
                case '\t': builder.Append(@"\t"); break;
                default:
                    if (IsUnsafe(c)) builder.Append(@"\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
                    else builder.Append(c);
                    break;
            }
        }
        return builder.ToString();
    }

    /// <summary>
    /// Dùng tại chỗ gọi log cho giá trị người dùng gửi (áp dụng cho mọi nhà cung cấp log: console, Event Log, tệp):
    /// thoát ký tự điều khiển rồi cắt còn <paramref name="maxLength"/> ký tự. null → "-".
    /// </summary>
    public static string Safe(string? value, int maxLength = DefaultMaxLength)
    {
        if (value is null) return "-";
        var cut = value.Length > maxLength ? value[..maxLength] : value;
        var escaped = Escape(cut);
        return value.Length > maxLength
            ? escaped + string.Create(CultureInfo.InvariantCulture, $"…(+{value.Length - maxLength} ký tự)")
            : escaped;
    }

    /// <summary>Thoát mọi chuỗi trong giá trị thuộc tính log Serilog (đệ quy qua chuỗi, cấu trúc, từ điển).</summary>
    public static LogEventPropertyValue Sanitize(LogEventPropertyValue value) => value switch
    {
        ScalarValue scalar => SanitizeScalar(scalar),
        SequenceValue sequence => new SequenceValue(sequence.Elements.Select(Sanitize)),
        StructureValue structure => new StructureValue(
            structure.Properties.Select(p => new LogEventProperty(p.Name, Sanitize(p.Value))), structure.TypeTag),
        DictionaryValue dictionary => new DictionaryValue(
            dictionary.Elements.Select(p => new KeyValuePair<ScalarValue, LogEventPropertyValue>(SanitizeScalar(p.Key), Sanitize(p.Value)))),
        _ => value
    };

    private static ScalarValue SanitizeScalar(ScalarValue scalar)
    {
        switch (scalar.Value)
        {
            case null:
            case bool:
            case Enum:
            case DateTime or DateTimeOffset or TimeSpan or DateOnly or TimeOnly or Guid or decimal:
                return scalar;
            case string text:
                return NeedsEscape(text) ? new ScalarValue(Escape(text)) : scalar;
            case char c:
                return IsUnsafe(c) ? new ScalarValue(Escape(c.ToString())) : scalar;
            case var number when number.GetType().IsPrimitive:
                return scalar;
            default:
                // Kiểu khác (PathString, Uri, đối tượng tự định nghĩa…) được ghi bằng ToString(): thoát kết quả đó.
                var rendered = Convert.ToString(scalar.Value, CultureInfo.InvariantCulture) ?? "";
                return NeedsEscape(rendered) ? new ScalarValue(Escape(rendered)) : scalar;
        }
    }
}

/// <summary>
/// DEV-FIX-032A (SR-032-03): định dạng tệp log Serilog. Mỗi sự kiện đúng <b>một</b> dòng bắt đầu bằng dấu thời gian
/// (<see cref="FileLogging.OutputTemplate"/>), mọi giá trị thuộc tính đã thoát ký tự xuống dòng/điều khiển. Ngoại lệ (nếu có) ghi ở các dòng
/// sau, mỗi dòng thụt <see cref="ExceptionIndent"/> và cũng thoát ký tự điều khiển — thông điệp ngoại lệ chứa xuống dòng không tạo được dòng
/// trông như một sự kiện log thật.
/// </summary>
public sealed class SafeLogFormatter(string outputTemplate, IFormatProvider? formatProvider) : ITextFormatter
{
    public const string ExceptionIndent = "    ";

    private readonly MessageTemplateTextFormatter inner = new(outputTemplate, formatProvider);

    public void Format(LogEvent logEvent, TextWriter output)
    {
        var sanitized = new LogEvent(logEvent.Timestamp, logEvent.Level, exception: null, logEvent.MessageTemplate,
            logEvent.Properties.Select(p => new LogEventProperty(p.Key, LogText.Sanitize(p.Value))), logEvent.TraceId ?? default, logEvent.SpanId ?? default);
        inner.Format(sanitized, output);
        if (logEvent.Exception is not { } exception) return;
        foreach (var line in exception.ToString().Split('\n'))
        {
            var text = line.TrimEnd('\r');
            if (text.Length == 0) continue;
            output.Write(ExceptionIndent);
            output.Write(LogText.Escape(text));
            output.Write(Environment.NewLine);
        }
    }
}
