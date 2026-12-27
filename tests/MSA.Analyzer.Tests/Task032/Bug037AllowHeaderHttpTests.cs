using System.Net;
using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Tests.Http;
using MSA.Analyzer.Tests.Task026;
using MSA.Analyzer.Web.Hosting;

namespace MSA.Analyzer.Tests.Task032;

/// <summary>
/// BUG-037 (TASK-032): header <c>Allow</c> của 405 thống nhất trên cùng URL giữa PUT/DELETE/PATCH (SP-11) và POST (BUG-033):
/// liệt kê phương thức tài nguyên đích hỗ trợ. Mọi trang Razor (danh sách lấy từ assembly), tệp tĩnh, <c>/healthz</c>, URL không tồn tại.
/// SP-11 giữ nguyên: mọi phương thức ngoài GET/HEAD/POST vẫn 405 kèm nội dung tiếng Việt.
/// </summary>
[Collection(Task026Collection.Name)]
public sealed class Bug037AllowHeaderHttpTests(WebAppFixture fixture)
{
    private WebAppProcess App => fixture.App;
    private static readonly string[] GetHead = ["GET", "HEAD"];
    private static readonly string[] GetHeadPost = ["GET", "HEAD", "POST"];
    private static readonly string[] OtherMethods = ["PUT", "DELETE", "PATCH", "TRACE", "OPTIONS", "PROPFIND"];

    [Fact]
    public async Task AllowHeader_OfUnsupportedMethods_MatchesResource_AndPost405_OnEveryPage()
    {
        Guid grr, grrRun, arr, arrRun;
        await using (var db = App.CreateDbContext())
        {
            (grr, grrRun) = await Task026Data.GrrWithRunAsync(db, "B037-G");
            (arr, arrRun) = await Task026Data.ArrWithRunAsync(db, "B037-A");
        }
        using var client = App.CreateClient();
        var token = await Task026Http.AntiforgeryAsync(client);
        using (var export = await Task026Http.ExportAsync(client, "grr", grr, grrRun, "xlsx", token))
            Assert.Equal(HttpStatusCode.OK, export.StatusCode);
        Guid version;
        await using (var db = App.CreateDbContext()) version = await db.ReportRecords.Where(x => x.StudyId == grr).Select(x => x.Id).SingleAsync();
        var adminId = await Task034.TestAuth.EnsureUserAsync(App.DatabasePath, Task034.TestUser.Admin);
        using var admin = App.CreateClient(Task034.TestUser.Admin);
        var adminToken = WebAppProcess.Antiforgery(await admin.GetStringAsync("/Admin/Users/Create"));

        // true: trang có handler POST (Allow có POST); false: trang chỉ phục vụ GET (POST trả 405).
        var pages = new Dictionary<string, (string Url, bool HasPost, bool Admin)>
        {
            ["/Pages/Index.cshtml"] = ("/", false, false),
            ["/Pages/Error.cshtml"] = ("/Error", false, false),
            ["/Pages/StatusCode.cshtml"] = ("/StatusCode/404", false, false),
            ["/Pages/Dashboard/Index.cshtml"] = ("/Dashboard", false, false),
            ["/Pages/Studies/Index.cshtml"] = ("/Studies", true, false),
            ["/Pages/Studies/Create.cshtml"] = ("/Studies/Create", true, false),
            ["/Pages/Studies/Details.cshtml"] = ($"/Studies/{grr}", false, false),
            ["/Pages/Studies/Edit.cshtml"] = ($"/Studies/{grr}/Edit", true, false),
            ["/Pages/GRR/Index.cshtml"] = ("/GRR", false, false),
            ["/Pages/GRR/Worksheet.cshtml"] = ($"/GRR/{grr}/Worksheet", true, false),
            ["/Pages/GRR/History.cshtml"] = ($"/GRR/{grr}/History", false, false),
            ["/Pages/GRR/Results.cshtml"] = ($"/GRR/{grr}/Results/{grrRun}", true, false), // TASK-044: handler POST tem QR
            ["/Pages/ARR/Index.cshtml"] = ("/ARR", false, false),
            ["/Pages/ARR/Import.cshtml"] = ($"/ARR/{arr}/Import", true, false),
            ["/Pages/ARR/Worksheet.cshtml"] = ($"/ARR/{arr}/Worksheet", true, false),
            ["/Pages/ARR/Results.cshtml"] = ($"/ARR/{arr}/Results/{arrRun}", false, false),
            ["/Pages/Reports/Index.cshtml"] = ("/Reports", false, false),
            ["/Pages/Reports/Preview.cshtml"] = ($"/Reports/grr/{grr}/{grrRun}", true, false),
            ["/Pages/Reports/Download.cshtml"] = ($"/Reports/Versions/{version}/Download", false, false),
            ["/Pages/Labels/Label.cshtml"] = ($"/Labels/{Guid.NewGuid()}", true, false), // TASK-045
            ["/Pages/Labels/Lookup.cshtml"] = ("/q/ABCDEFGHIJKLMNOPQRSTUV2345", false, false), // TASK-046
            // TASK-034 (trang quản trị gửi bằng client Quản trị)
            ["/Pages/Account/Login.cshtml"] = ("/Account/Login", true, false),
            ["/Pages/Account/Logout.cshtml"] = ("/Account/Logout", true, false),
            ["/Pages/Account/ChangePassword.cshtml"] = ("/Account/ChangePassword", true, false),
            ["/Pages/Admin/Users/Index.cshtml"] = ("/Admin/Users", false, true),
            ["/Pages/Admin/Users/Create.cshtml"] = ("/Admin/Users/Create", true, true),
            ["/Pages/Admin/Users/Edit.cshtml"] = ($"/Admin/Users/{adminId}/Edit", true, true),
            // TASK-035
            ["/Pages/Audit/Index.cshtml"] = ("/Audit", false, true),
        };
        Assert.Equal(DevFix027cUnmatchedHandlerHttpTests.CompiledPages(), pages.Keys.Order(StringComparer.Ordinal).ToArray());

        long studies;
        await using (var db = App.CreateDbContext()) studies = await db.AnalysisStudies.CountAsync();
        foreach (var (page, (url, hasPost, isAdmin)) in pages)
        {
            var by = isAdmin ? admin : client;
            var expected = hasPost ? GetHeadPost : GetHead;
            foreach (var method in OtherMethods)
            {
                using var response = await by.SendAsync(new HttpRequestMessage(new HttpMethod(method), url));
                Assert.True(response.StatusCode == HttpStatusCode.MethodNotAllowed, $"{method} {url} ({page}): {(int)response.StatusCode}");
                Assert.True(expected.SequenceEqual(response.Content.Headers.Allow),
                    $"{method} {url} ({page}): Allow = {string.Join(", ", response.Content.Headers.Allow)}");
                if (method != "OPTIONS" && method != "TRACE")
                    Assert.Equal("Phương thức HTTP không được hỗ trợ.", await response.Content.ReadAsStringAsync());
            }
            if (hasPost) continue;
            // Cùng URL, POST có antiforgery hợp lệ: 405 với đúng header Allow như PUT/DELETE/PATCH (trước đây khác nhau).
            using var post = await by.PostAsync(url, new FormUrlEncodedContent([new("__RequestVerificationToken", isAdmin ? adminToken : token)]));
            Assert.True(post.StatusCode == HttpStatusCode.MethodNotAllowed, $"POST {url} ({page}): {(int)post.StatusCode}");
            Assert.Equal(GetHead, post.Content.Headers.Allow);
        }
        await using (var db = App.CreateDbContext()) Assert.Equal(studies, await db.AnalysisStudies.CountAsync());
    }

    [Theory]
    [InlineData("/css/site.css")]
    [InlineData("/js/site.js")]
    [InlineData("/healthz")]
    [InlineData("/khong-ton-tai")]
    [InlineData("/Studies/khong-phai-guid")]
    public async Task AllowHeader_ForStaticFiles_Health_AndUnknownUrls_IsGetHead(string url)
    {
        using var client = App.CreateClient();
        foreach (var method in new[] { "PUT", "DELETE", "PATCH" })
        {
            using var response = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), url));
            Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
            Assert.Equal(GetHead, response.Content.Headers.Allow);
            Assert.Equal("Phương thức HTTP không được hỗ trợ.", await response.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public void AllowHeader_UsesSameRuleAsPostRejection()
    {
        Assert.Equal("GET, HEAD", RejectUnmatchedHandlerAttribute.AllowHeader([]));
        Assert.Equal("GET, HEAD, POST", RejectUnmatchedHandlerAttribute.AllowHeader(["Get", "Post"]));
        Assert.Equal(new[] { "GET", "HEAD", "POST" }, SecurityHeaders.AllowedMethods);
    }
}
