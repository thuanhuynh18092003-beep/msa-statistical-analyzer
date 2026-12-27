using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Infrastructure.Qr;
using MSA.Analyzer.Tests.Http;
using MSA.Analyzer.Tests.Task026;
using MSA.Analyzer.Tests.Task034;
using MSA.Analyzer.Tests.Task035;
using MSA.Analyzer.Tests.Task036;
using MSA.Analyzer.Tests.Task043;
using MSA.Analyzer.Tests.Task044;
using static MSA.Analyzer.Tests.Task044.QrSupport;

namespace MSA.Analyzer.Tests.Task045;

/// <summary>TASK-045, tiến trình thật: BUG-081 (cổng khác 443 trong <c>AllowedHosts</c>), QS-44-2, QS-44-3.</summary>
public sealed class QrFixesHttpTests
{
    private const string PortUrl = "https://msa.nhamay.local:8443";

    private static string[] Args(string hosts, string url = PortUrl) => ["--AllowedHosts", hosts, "--Qr:Enabled", "true", "--Qr:PublicBaseUrl", url];

    private static async Task<HttpStatusCode> StatusAsync(HttpClient client, string host)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/Account/Login") { Headers = { Host = host } };
        using var response = await client.SendAsync(request);
        return response.StatusCode;
    }

    /// <summary>Cấu hình được chấp nhận thì Host của <c>Qr:PublicBaseUrl</c> trả 200; Host lạ 400.</summary>
    [Theory]
    [InlineData("127.0.0.1;msa.nhamay.local;msa.nhamay.local:8443", PortUrl, "msa.nhamay.local:8443")]
    [InlineData("127.0.0.1;*.nhamay.local;MSA.nhamay.local:8443", PortUrl, "msa.nhamay.local:8443")]
    [InlineData("127.0.0.1;msa.nhamay.local", "https://msa.nhamay.local", "msa.nhamay.local")]
    public async Task Bug081_AcceptedConfiguration_ServesTheHostPrintedOnLabels(string hosts, string url, string host)
    {
        await using var app = await WebAppProcess.StartAsync(Args(hosts, url));
        using var client = app.CreateAnonymousClient();
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(client, host));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(client, "la.khac.local:8443"));
    }

    /// <summary>Thiếu một trong hai mục, hoặc mục có khoảng trắng thừa (bộ lọc Host không khớp) → không khởi động; thông điệp nêu đủ hai mục, không in giá trị.</summary>
    [Theory]
    [InlineData("127.0.0.1;msa.nhamay.local:8443")]
    [InlineData("127.0.0.1;msa.nhamay.local")]
    [InlineData("127.0.0.1; msa.nhamay.local;msa.nhamay.local:8443")]
    [InlineData("127.0.0.1;msa.nhamay.local;*.nhamay.local:8443")]
    public async Task Bug081_MissingEntry_DoesNotStart(string hosts)
    {
        var error = await Assert.ThrowsAnyAsync<Exception>(async () => { await using var app = await WebAppProcess.StartAsync(Args(hosts)); });
        foreach (var part in new[] { "Qr:PublicBaseUrl", "AllowedHosts", "(1) tên máy chủ không kèm cổng", "(2) đúng mục tên:cổng" })
            Assert.Contains(part, error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Now listening", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("nhamay", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Căn cứ của BUG-081: Host Filtering không khớp mục có cổng và không cắt khoảng trắng quanh mục.</summary>
    [Fact]
    public async Task Bug081_HostFiltering_IgnoresEntriesWithPortOrSpaces()
    {
        await using var app = await WebAppProcess.StartAsync(["--AllowedHosts", "127.0.0.1;msa.nhamay.local:8443; cach.nhamay.local"]);
        using var client = app.CreateAnonymousClient();
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(client, "msa.nhamay.local:8443"));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(client, "msa.nhamay.local"));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(client, "cach.nhamay.local"));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(client, "127.0.0.1"));
    }

    private static FormUrlEncodedContent Form(string token, params (string Key, string Value)[] fields) =>
        new(new[] { new KeyValuePair<string, string>("__RequestVerificationToken", token) }.Concat(fields.Select(f => new KeyValuePair<string, string>(f.Key, f.Value))));

    /// <summary>QS-44-2: đề nghị cho run AR&amp;R qua đường dẫn GR&amp;R → 409, 0 dòng, nêu đúng lý do và mã quy tắc (AC-QR-06), không báo "không tìm thấy".</summary>
    [Fact]
    public async Task Qs442_ArrRunThroughGrrPath_Is409_WithRuleCode()
    {
        await using var app = await WebAppProcess.StartAsync(QrHttpTests.EnabledArgs);
        Guid study, run;
        await using (var db = app.CreateDbContext()) (study, run) = await Task026Data.ArrWithRunAsync(db, "QS442-ARR");
        using var client = app.CreateClient(TestUser.Engineer);
        var token = WebAppProcess.Antiforgery(await client.GetStringAsync("/Account/ChangePassword"));
        var before = await RoleMatrixHttpTests.SnapshotAsync(app.DatabasePath);
        using (var response = await client.PostAsync($"/GRR/{study}/Results/{run}?handler=QrRequest", Form(token, ("expectedSequence", "0"))))
        {
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            var raw = await response.Content.ReadAsStringAsync();
            Assert.Empty(InlineCodeScanner.Find(raw));
            var body = WebUtility.HtmlDecode(raw);
            Assert.Contains(QrApprovalService.NotEligibleMessage, body, StringComparison.Ordinal);
            Assert.Contains("<code>QR-A-NE-SPEC</code>", body, StringComparison.Ordinal);
            Assert.DoesNotContain("Không tìm thấy", body, StringComparison.Ordinal);
        }
        // Run không tồn tại: vẫn là "không tìm thấy" (404), kèm mã quy tắc.
        using (var response = await client.PostAsync($"/GRR/{study}/Results/{Guid.NewGuid()}?handler=QrRequest", Form(token, ("expectedSequence", "0"))))
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            var body = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
            Assert.Contains(QrApprovalService.NotFoundMessage, body, StringComparison.Ordinal);
            Assert.Contains("QR-C-RUN-MISMATCH", body, StringComparison.Ordinal);
        }
        Assert.Equal(before, await RoleMatrixHttpTests.SnapshotAsync(app.DatabasePath));
    }

    private static string TextArea(string html, string id) =>
        WebUtility.HtmlDecode(Regex.Match(html, $"<textarea[^>]*id=\"{id}\"[^>]*>([^<]*)</textarea>") is { Success: true } m ? m.Groups[1].Value : "(không có ô)");

    /// <summary>QS-44-3: lý do bị từ chối thì trang giữ nguyên nội dung đã gõ (đã mã hóa HTML), đúng ô, cho cả từ chối và phê duyệt có điều kiện.</summary>
    [Fact]
    public async Task Qs443_ShortReason_KeepsWhatWasTyped()
    {
        await using var app = await WebAppProcess.StartAsync([.. QrHttpTests.EnabledArgs, "--Qr:Criteria:Grr:AllowConditional", "true"]);
        var (study, run) = await SeedGrrAsync(app.CreateDbContext, "QS443", QrEligibilityUnitTests.Grr(0.15, 8), executedBy: "u-nguoi-chay");
        await using (var db = app.CreateDbContext())
            Assert.True((await new QrApprovalService(db, Eligibility(allowConditional: true), Options, TestAudit.Trail("u-nguoi-de-nghi")).RequestAsync(study, run, 0, default)).Succeeded);
        using var client = app.CreateClient(TestUser.Approver);
        var page = await client.GetStringAsync($"/GRR/{study}/Results/{run}");
        Assert.Equal("", TextArea(page, "qr-reject-reason"));
        Assert.Equal("", TextArea(page, "qr-conditional-reason"));
        var token = WebAppProcess.Antiforgery(page);
        var before = await RoleMatrixHttpTests.SnapshotAsync(app.DatabasePath);
        foreach (var (handler, field, own, other, typed) in new[]
                 {
                     ("QrReject", "reason", "qr-reject-reason", "qr-conditional-reason", "<b>&\"ký"),
                     ("QrApprove", "conditionalReason", "qr-conditional-reason", "qr-reject-reason", "Khách </textarea>")
                 })
        {
            using var response = await client.PostAsync($"/GRR/{study}/Results/{run}?handler={handler}", Form(token, ("expectedSequence", "1"), (field, typed)));
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var html = await response.Content.ReadAsStringAsync();
            Assert.Contains("Lý do phải có ít nhất", WebUtility.HtmlDecode(html), StringComparison.Ordinal);
            Assert.Equal(typed, TextArea(html, own));
            Assert.Equal("", TextArea(html, other));
            Assert.Empty(InlineCodeScanner.Find(html));
        }
        Assert.Equal(before, await RoleMatrixHttpTests.SnapshotAsync(app.DatabasePath));
    }
}
