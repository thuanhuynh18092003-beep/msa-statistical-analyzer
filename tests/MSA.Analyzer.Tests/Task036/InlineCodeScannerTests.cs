namespace MSA.Analyzer.Tests.Task036;

/// <summary>TASK-036: bộ quét mã nội tuyến (ADR-005 §9.2) bắt đúng các dạng CSP đích chặn, không báo nhầm dạng hợp lệ.</summary>
public sealed class InlineCodeScannerTests
{
    [Theory]
    [InlineData("<script>alert(1)</script>")]
    [InlineData("<script type=\"text/javascript\">x()</script>")]
    [InlineData("<script type=\"module\">import './a.js'</script>")]
    [InlineData("<SCRIPT>x()</SCRIPT>")]
    [InlineData("<script src=\"/js/site.js\">x()</script>")]
    [InlineData("<script type=\"importmap\">{}</script>")]
    [InlineData("<form onsubmit=\"return confirm('x')\"></form>")]
    [InlineData("<button type=\"button\" onclick=\"history.back()\">Quay lại</button>")]
    [InlineData("<img src=\"a.png\" ONERROR=\"x()\">")]
    [InlineData("<svg/onload=x()>")]
    [InlineData("<style>body{color:red}</style>")]
    [InlineData("<div style=\"min-width:300px\"></div>")]
    [InlineData("<div class=\"a\" STYLE='height:1px'></div>")]
    [InlineData("<a href=\"javascript:alert(1)\">x</a>")]
    [InlineData("<script type=\"application/json\">{\"a\":\"</b>\"}</script>")]
    public void Find_ReportsInlineCode(string html) =>
        Assert.NotEmpty(InlineCodeScanner.Find("<!DOCTYPE html><html><body>" + html + "</body></html>"));

    [Theory]
    [InlineData("<script src=\"/js/pages/grr-worksheet.js?v=abc\"></script>")]
    [InlineData("<script src=\"/lib/chartjs/chart.umd.min.js\"></script>\n<script src=\"/js/site.js\"> \n </script>")]
    [InlineData("<script type=\"application/json\" id=\"d\">{\"label\":\"GR\\u0026R \\u003C 10\"}</script>")]
    [InlineData("<form method=\"post\" data-confirm=\"Bạn có chắc?\" action=\"/Studies?handler=Archive\"></form>")]
    [InlineData("<div class=\"arr-chart-box\" data-min-width=\"300\" data-onload=\"x\"></div>")]
    [InlineData("<p>Giá trị a &lt; b, onsubmit là tên thuộc tính cũ; style chỉ là chữ.</p>")]
    [InlineData("<link rel=\"stylesheet\" href=\"/css/report-preview.css?v=1\" />")]
    // Chủ ý thận trọng: chuỗi " onclick=" trong giá trị thuộc tính cũng bị báo (đếm thô), nên không có ca hợp lệ dạng đó.
    public void Find_AcceptsCompliantMarkup(string html) =>
        Assert.Empty(InlineCodeScanner.Find("<!DOCTYPE html><html><body>" + html + "</body></html>"));

    [Fact]
    public void PageScripts_ListsPageScriptFilesInOrder() =>
        Assert.Equal(["status-code", "grr-worksheet"], InlineCodeScanner.PageScripts(
            "<script src=\"/js/site.js?v=1\"></script><script src=\"/js/pages/status-code.js?v=a-b_c\"></script><script src=\"/js/pages/grr-worksheet.vf0ttt37re.js\"></script>"));
}
