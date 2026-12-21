using System.Net;
using System.Text.RegularExpressions;
using MSA.Analyzer.Tests.Http;

namespace MSA.Analyzer.Tests.Task036;

/// <summary>
/// TASK-036 (ADR-005 §9.2): tìm mã nội tuyến mà CSP đích (<c>script-src 'self'; style-src 'self'</c>) sẽ chặn trong HTML đã render:
/// <c>&lt;script&gt;</c> có nội dung (trừ <c>type="application/json"</c>), thuộc tính sự kiện <c>on*=</c>, <c>&lt;style&gt;</c>,
/// thuộc tính <c>style</c>, URL <c>javascript:</c>. Ngoài phân tích thẻ, còn đếm thô <c>&lt;script</c>/<c>&lt;style</c>/<c>on*=</c>
/// để thẻ viết lệch cú pháp (không khớp bộ phân tích) vẫn bị phát hiện.
/// </summary>
internal static partial class InlineCodeScanner
{
    [GeneratedRegex(@"<(?<name>[a-zA-Z][a-zA-Z0-9:-]*)(?<attrs>(?:\s+[^\s""'>/=]+(?:\s*=\s*(?:""[^""]*""|'[^']*'|[^\s""'=<>`]+))?)*)\s*/?>", RegexOptions.CultureInvariant)]
    private static partial Regex Tag();

    [GeneratedRegex(@"\s+(?<name>[^\s""'>/=]+)(?:\s*=\s*(?:""(?<value>[^""]*)""|'(?<value>[^']*)'|(?<value>[^\s""'=<>`]+)))?", RegexOptions.CultureInvariant)]
    private static partial Regex Attribute();

    [GeneratedRegex(@"<script\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RawScript();

    [GeneratedRegex(@"<style\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RawStyle();

    [GeneratedRegex(@"<[a-zA-Z][^<>]*?[\s""'/]on[a-zA-Z]+\s*=", RegexOptions.CultureInvariant)]
    private static partial Regex RawEventHandler();

    [GeneratedRegex(@"<[a-zA-Z][^<>]*?[\s""'/]style\s*=", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RawStyleAttribute();

    /// <summary>Danh sách vi phạm (rỗng nếu HTML tuân thủ ADR-005 §4.1).</summary>
    public static List<string> Find(string html)
    {
        var violations = new List<string>();
        var scripts = 0;
        foreach (Match tag in Tag().Matches(html))
        {
            var name = tag.Groups["name"].Value.ToLowerInvariant();
            var attributes = Attribute().Matches(tag.Groups["attrs"].Value)
                .Select(a => (Name: a.Groups["name"].Value.ToLowerInvariant(), Value: WebUtility.HtmlDecode(a.Groups["value"].Value))).ToList();
            foreach (var (attribute, value) in attributes)
            {
                if (attribute.StartsWith("on", StringComparison.Ordinal))
                    violations.Add($"Thuộc tính sự kiện {attribute}= trong <{name}>: {Snippet(tag.Value)}");
                if (attribute == "style")
                    violations.Add($"Thuộc tính style trong <{name}>: {Snippet(tag.Value)}");
                if (value.TrimStart().StartsWith("javascript:", StringComparison.OrdinalIgnoreCase))
                    violations.Add($"URL javascript: trong <{name} {attribute}>: {Snippet(tag.Value)}");
            }
            if (name == "style") violations.Add($"Khối <style>: {Snippet(tag.Value)}");
            if (name != "script") continue;
            scripts++;
            var close = html.IndexOf("</script", tag.Index + tag.Length, StringComparison.OrdinalIgnoreCase);
            var content = close < 0 ? html[(tag.Index + tag.Length)..] : html[(tag.Index + tag.Length)..close];
            var type = attributes.Where(a => a.Name == "type").Select(a => a.Value.Trim()).FirstOrDefault();
            var isData = string.Equals(type, "application/json", StringComparison.OrdinalIgnoreCase);
            if (!isData && content.Trim().Length > 0)
                violations.Add($"<script> nội tuyến ({content.Trim().Length} ký tự): {Snippet(tag.Value + content)}");
            if (isData && content.Contains('<'))
                violations.Add($"Dữ liệu JSON chứa '<' chưa thoát: {Snippet(content)}");
        }
        var rawScripts = RawScript().Matches(html).Count;
        if (rawScripts != scripts) violations.Add($"Có {rawScripts} chuỗi <script nhưng chỉ phân tích được {scripts} thẻ script.");
        if (RawStyle().IsMatch(html) && !violations.Any(v => v.StartsWith("Khối <style>", StringComparison.Ordinal)))
            violations.Add("Có chuỗi <style trong HTML.");
        if (RawEventHandler().IsMatch(html) && !violations.Any(v => v.StartsWith("Thuộc tính sự kiện", StringComparison.Ordinal)))
            violations.Add($"Có thuộc tính on*= không phân tích được: {Snippet(RawEventHandler().Match(html).Value)}");
        if (RawStyleAttribute().IsMatch(html) && !violations.Any(v => v.StartsWith("Thuộc tính style", StringComparison.Ordinal)))
            violations.Add($"Có thuộc tính style= không phân tích được: {Snippet(RawStyleAttribute().Match(html).Value)}");
        return violations;
    }

    private static string Snippet(string text) => text.Length <= 160 ? text : text[..160] + "…";

    [GeneratedRegex(@"<script src=""(?<src>/js/pages/(?<name>[a-z0-9-]+)(?:\.[a-z0-9]{6,})?\.js(?:\?v=[^""]+)?)""></script>", RegexOptions.CultureInvariant)]
    private static partial Regex PageScriptTag();

    /// <summary>Tên các tệp <c>/js/pages/*.js</c> mà trang nạp (theo thứ tự xuất hiện).</summary>
    public static string[] PageScripts(string html) => PageScriptTag().Matches(html).Select(m => m.Groups["name"].Value).ToArray();

    /// <summary>
    /// Tải tệp <c>/js/pages/<paramref name="name"/>.js</c> mà trang đã render tham chiếu (đúng URL trong thẻ, gồm <c>?v=</c>),
    /// khẳng định 200 và <c>text/javascript</c>. Thay cho việc đọc script nội tuyến trước TASK-036.
    /// </summary>
    public static async Task<string> PageScriptAsync(HttpClient client, string html, string name)
    {
        var match = PageScriptTag().Matches(html).SingleOrDefault(m => m.Groups["name"].Value == name);
        Assert.True(match is not null, $"Trang không nạp /js/pages/{name}.js.");
        using var response = await client.GetAsync(match.Groups["src"].Value);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/javascript", response.Content.Headers.ContentType?.MediaType);
        var text = await response.Content.ReadAsStringAsync();
        Assert.False(string.IsNullOrWhiteSpace(text), $"/js/pages/{name}.js rỗng.");
        return text;
    }
}
