using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Tests.Http;
using MSA.Analyzer.Web.Hosting;

namespace MSA.Analyzer.Tests.Task039;

/// <summary>
/// TASK-039 mục 4 (R4-1..R4-4, IM-D5): giá trị/tên biểu mẫu có NUL (<c>%00</c>) → 400 "Biểu mẫu chứa ký tự hoặc dữ liệu không hợp lệ",
/// log <c>LimitKind=FormMalformed</c>; không còn ghi <c>FormValueLength</c>. Tiến trình riêng để đếm log không lẫn test khác.
/// </summary>
public sealed class FormMalformedTests(WebAppFixture fixture) : IClassFixture<WebAppFixture>
{
    private WebAppProcess App => fixture.App;

    /// <summary>R4-1: thành phần từ chối là FormPipeReader của FormFeature (đọc form urlencoded thật), đúng thông điệp đã xác định.</summary>
    [Theory]
    [InlineData("a=%00")]
    [InlineData("a=b%00c&d=e")]
    [InlineData("a%00=b")]
    public async Task Diagnose_RealFormFeature_NulIsFormMalformed(string body)
    {
        var http = new DefaultHttpContext();
        http.Request.Method = "POST";
        http.Request.ContentType = "application/x-www-form-urlencoded";
        var bytes = Encoding.ASCII.GetBytes(body);
        http.Request.Body = new MemoryStream(bytes);
        http.Request.ContentLength = bytes.Length;
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => new FormFeature(http.Request).ReadFormAsync(default));
        Assert.Equal(RequestFailureFilter.InvalidCharactersMessage, error.Message);
        Assert.Contains("FormPipeReader", error.StackTrace);

        http.Request.Body = new MemoryStream(bytes);
        http.Features.Set<IFormFeature>(null);
        var diagnosis = await RequestFailureFilter.DiagnoseAsync(http);
        Assert.Equal(new RequestFailureDiagnosis(RequestFailureReason.FormMalformed, RequestLimitKind.FormMalformed), diagnosis);
    }

    [Theory]
    [InlineData("Input.UserName=quan%00tri&Input.Password=x", "/Account/Login", "Path=/Account/Login Handler=-")]
    [InlineData("Note=ghi%00chu", "/GRR/{id}/Worksheet?handler=Save", "Path=/GRR/{id}/Worksheet Handler=Save")]
    public async Task Post_WithNul_Shows400FormMalformed_AndLogsNewKind(string fields, string path, string logPath)
    {
        var id = await Http.DevFix027bHttpTests.CreateGrrStudyAsync(App);
        using var client = path.StartsWith("/Account", StringComparison.Ordinal) ? App.CreateAnonymousClient() : App.CreateClient();
        var html = await client.GetStringAsync(path.StartsWith("/Account", StringComparison.Ordinal) ? "/Account/Login" : $"/GRR/{id}/Worksheet");
        var body = $"__RequestVerificationToken={Uri.EscapeDataString(WebAppProcess.Antiforgery(html))}&{fields}";
        using var response = await client.PostAsync(path.Replace("{id}", id.ToString()),
            new StringContent(body, Encoding.ASCII, "application/x-www-form-urlencoded"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var page = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        Assert.Contains("<title>Biểu mẫu chứa ký tự hoặc dữ liệu không hợp lệ - MSA Phân tích thống kê</title>", page);
        Assert.Contains("Hãy tải lại trang rồi nhập lại dữ liệu, không dán ký tự đặc biệt.", page);
        Assert.Contains("Dữ liệu chưa được lưu", page);
        Assert.DoesNotContain("quá dài", page);
        Assert.Contains("id=\"status-code-message\" data-status-code=\"400\"", page);

        var expectedPath = logPath.Replace("{id}", id.ToString());
        var log = await App.WaitForLogAsync(expectedPath);
        var line = Regex.Match(log, $@"[^\n]*{Regex.Escape(expectedPath)}[^\n]*").Value;
        Assert.Contains($"LimitKind=FormMalformed Limit=- Method=POST {expectedPath}", line);
        Assert.Contains("StatusCode=400", line);
        Assert.DoesNotContain("FormValueLength", line);
        Assert.DoesNotContain("quan", line);
        await using var db = App.CreateDbContext();
        Assert.Equal(0, await db.GrrObservations.CountAsync(x => x.StudyId == id));
    }
}
