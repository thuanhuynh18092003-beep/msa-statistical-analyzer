using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using Microsoft.AspNetCore.Razor.Hosting;
using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Tests.Hosting;
using MSA.Analyzer.Tests.Task026;

namespace MSA.Analyzer.Tests.Http;

/// <summary>
/// DEV-FIX-027C, BUG-033: POST có antiforgery hợp lệ nhưng không khớp handler tới <b>mọi</b> trang Razor không gây 500 nữa
/// (bộ lọc <c>RejectUnmatchedHandlerAttribute</c> đăng ký toàn cục). Danh sách trang lấy từ assembly đã biên dịch, nên trang mới
/// mà chưa có trong bảng kỳ vọng làm test FAIL.
/// </summary>
[Collection(Task026Collection.Name)]
public sealed class DevFix027cUnmatchedHandlerHttpTests(WebAppFixture fixture)
{
    private WebAppProcess App => fixture.App;

    private enum Expect
    {
        /// <summary>Trang không có handler POST: 405, <c>Allow: GET, HEAD</c>.</summary>
        MethodNotAllowed,
        /// <summary>Trang có handler POST có tên nhưng không khớp: 404.</summary>
        NotFound,
        /// <summary>Trang có handler POST không tên (khớp mọi POST): đây là POST hợp lệ, không thuộc BUG-033, không gửi.</summary>
        UnnamedPostHandler
    }

    /// <param name="Admin">TASK-034: trang quản trị người dùng, gửi bằng client Quản trị (Kỹ sư MSA không có quyền user.manage).</param>
    private sealed record PageCase(string Url, Expect Expect, HttpStatusCode Get, bool Admin = false);

    /// <summary>Định danh trang Razor (<c>/Pages/…cshtml</c>) trong assembly MSA.Analyzer.Web.</summary>
    internal static string[] CompiledPages() =>
        typeof(MSA.Analyzer.Web.Hosting.RejectUnmatchedHandlerAttribute).Assembly.GetCustomAttributes<RazorCompiledItemAttribute>()
            .Where(a => a.Kind == "mvc.1.0.razor-page").Select(a => a.Identifier).Order(StringComparer.Ordinal).ToArray();

    [Fact]
    public async Task Bug033_PostWithoutOrUnknownHandler_ToEveryRazorPage_Returns405Or404VietnamesePage_Never500()
    {
        Guid grr, grrRun, arr, arrRun;
        await using (var db = App.CreateDbContext())
        {
            (grr, grrRun) = await Task026Data.GrrWithRunAsync(db, "F27C-NH-G");
            (arr, arrRun) = await Task026Data.ArrWithRunAsync(db, "F27C-NH-A");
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

        var cases = new Dictionary<string, PageCase>
        {
            ["/Pages/Index.cshtml"] = new("/", Expect.MethodNotAllowed, HttpStatusCode.Redirect),
            ["/Pages/Error.cshtml"] = new("/Error", Expect.MethodNotAllowed, HttpStatusCode.OK),
            ["/Pages/StatusCode.cshtml"] = new("/StatusCode/404", Expect.MethodNotAllowed, HttpStatusCode.OK),
            ["/Pages/Dashboard/Index.cshtml"] = new("/Dashboard", Expect.MethodNotAllowed, HttpStatusCode.OK),
            ["/Pages/Studies/Index.cshtml"] = new("/Studies", Expect.NotFound, HttpStatusCode.OK),
            ["/Pages/Studies/Create.cshtml"] = new("/Studies/Create", Expect.UnnamedPostHandler, HttpStatusCode.OK),
            ["/Pages/Studies/Details.cshtml"] = new($"/Studies/{grr}", Expect.MethodNotAllowed, HttpStatusCode.OK),
            ["/Pages/Studies/Edit.cshtml"] = new($"/Studies/{grr}/Edit", Expect.UnnamedPostHandler, HttpStatusCode.OK),
            ["/Pages/GRR/Index.cshtml"] = new("/GRR", Expect.MethodNotAllowed, HttpStatusCode.OK),
            ["/Pages/GRR/Worksheet.cshtml"] = new($"/GRR/{grr}/Worksheet", Expect.NotFound, HttpStatusCode.OK),
            ["/Pages/GRR/History.cshtml"] = new($"/GRR/{grr}/History", Expect.MethodNotAllowed, HttpStatusCode.OK),
            ["/Pages/GRR/Results.cshtml"] = new($"/GRR/{grr}/Results/{grrRun}", Expect.NotFound, HttpStatusCode.OK), // TASK-044: handler POST tem QR
            ["/Pages/ARR/Index.cshtml"] = new("/ARR", Expect.MethodNotAllowed, HttpStatusCode.OK),
            ["/Pages/ARR/Import.cshtml"] = new($"/ARR/{arr}/Import", Expect.NotFound, HttpStatusCode.OK),
            ["/Pages/ARR/Worksheet.cshtml"] = new($"/ARR/{arr}/Worksheet", Expect.UnnamedPostHandler, HttpStatusCode.OK),
            ["/Pages/ARR/Results.cshtml"] = new($"/ARR/{arr}/Results/{arrRun}", Expect.MethodNotAllowed, HttpStatusCode.OK),
            ["/Pages/Reports/Index.cshtml"] = new("/Reports", Expect.MethodNotAllowed, HttpStatusCode.OK),
            ["/Pages/Reports/Preview.cshtml"] = new($"/Reports/grr/{grr}/{grrRun}", Expect.NotFound, HttpStatusCode.OK),
            ["/Pages/Reports/Download.cshtml"] = new($"/Reports/Versions/{version}/Download", Expect.MethodNotAllowed, HttpStatusCode.OK),
            // TASK-045: Qr:Enabled=false (mặc định) → trang tem trả 404; ca bật QR ở Task045.LabelHttpTests.
            ["/Pages/Labels/Label.cshtml"] = new($"/Labels/{Guid.NewGuid()}", Expect.NotFound, HttpStatusCode.NotFound),
            ["/Pages/Labels/Lookup.cshtml"] = new("/q/ABCDEFGHIJKLMNOPQRSTUV2345", Expect.MethodNotAllowed, HttpStatusCode.NotFound), // TASK-046: mã không có
            // TASK-034
            ["/Pages/Account/Login.cshtml"] = new("/Account/Login", Expect.UnnamedPostHandler, HttpStatusCode.Redirect),
            ["/Pages/Account/Logout.cshtml"] = new("/Account/Logout", Expect.UnnamedPostHandler, HttpStatusCode.OK),
            ["/Pages/Account/ChangePassword.cshtml"] = new("/Account/ChangePassword", Expect.UnnamedPostHandler, HttpStatusCode.OK),
            ["/Pages/Admin/Users/Index.cshtml"] = new("/Admin/Users", Expect.MethodNotAllowed, HttpStatusCode.OK, Admin: true),
            ["/Pages/Admin/Users/Create.cshtml"] = new("/Admin/Users/Create", Expect.UnnamedPostHandler, HttpStatusCode.OK, Admin: true),
            ["/Pages/Admin/Users/Edit.cshtml"] = new($"/Admin/Users/{adminId}/Edit", Expect.NotFound, HttpStatusCode.OK, Admin: true),
            // TASK-035
            ["/Pages/Audit/Index.cshtml"] = new("/Audit", Expect.MethodNotAllowed, HttpStatusCode.OK, Admin: true),
        };
        Assert.Equal(CompiledPages(), cases.Keys.Order(StringComparer.Ordinal).ToArray());

        // Trang được miễn phải thật sự có handler POST không tên (nếu bỏ handler đó, trang phải chuyển sang nhóm 405/404).
        foreach (var (page, _) in cases.Where(c => c.Value.Expect == Expect.UnnamedPostHandler))
            Assert.True(HasUnnamedPostHandler(page), $"{page} không còn handler POST không tên.");

        // Đường dẫn hợp lệ (GET đúng mã mong đợi), để 404 dưới đây chắc chắn do handler không khớp chứ không do Id sai.
        foreach (var (page, c) in cases)
            using (var get = await (c.Admin ? admin : client).GetAsync(c.Url))
                Assert.True(get.StatusCode == c.Get, $"GET {c.Url} ({page}): {(int)get.StatusCode}");

        long studies, records;
        await using (var db = App.CreateDbContext()) (studies, records) = (await db.AnalysisStudies.CountAsync(), await db.ReportRecords.CountAsync());
        var mark = App.Log.Length;
        var checkedUrls = 0;
        foreach (var (page, c) in cases.Where(c => c.Value.Expect != Expect.UnnamedPostHandler))
        foreach (var query in new[] { "", "?handler=Xyz", "?handler=", "?handler=Get" })
        {
            var url = c.Url + query;
            using var response = await (c.Admin ? admin : client).PostAsync(url, new FormUrlEncodedContent(
                [new("__RequestVerificationToken", c.Admin ? adminToken : token), new("format", "pdf"), new("pageNumber", "1"), new("id", grr.ToString())]));
            var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
            if (c.Expect == Expect.MethodNotAllowed)
            {
                Assert.True(response.StatusCode == HttpStatusCode.MethodNotAllowed, $"POST {url} ({page}): {(int)response.StatusCode}");
                Assert.Equal(new[] { "GET", "HEAD" }, response.Content.Headers.Allow);
                DevFix026aHttpTests.AssertStatusPage(html, 405, "Phương thức không được hỗ trợ");
            }
            else
            {
                Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"POST {url} ({page}): {(int)response.StatusCode}");
                DevFix026aHttpTests.AssertStatusPage(html, 404, "Không tìm thấy");
            }
            Assert.Null(response.Content.Headers.ContentDisposition);
            checkedUrls++;
        }
        Assert.Equal(21 * 4, checkedUrls); // TASK-035: +1 trang /Audit (chỉ GET); TASK-045: +1 trang tem; TASK-046: +1 trang tra cứu
        await using (var db = App.CreateDbContext())
            Assert.Equal((studies, records), (await db.AnalysisStudies.CountAsync(), (long)await db.ReportRecords.CountAsync()));

        // Không đổi hành vi POST hợp lệ: handler có tên (không phân biệt hoa thường) và thiếu antiforgery (400) như trước.
        using (var dup = await client.PostAsync("/Studies?handler=duplicate",
                   new FormUrlEncodedContent([new("__RequestVerificationToken", token), new("id", Guid.Empty.ToString())])))
            Assert.NotEqual(HttpStatusCode.MethodNotAllowed, dup.StatusCode);
        using (var noToken = await client.PostAsync("/Dashboard", new FormUrlEncodedContent([])))
            Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);

        var log = await DevFix026aHttpTests.LogUntilSentinelAsync(App, client, mark, "F27C-NH-MOC");
        Assert.DoesNotContain("fail:", log);
        Assert.DoesNotContain("NullReferenceException", log);
    }

    private static bool HasUnnamedPostHandler(string page)
    {
        var item = typeof(MSA.Analyzer.Web.Hosting.RejectUnmatchedHandlerAttribute).Assembly.GetCustomAttributes<RazorCompiledItemAttribute>()
            .Single(a => a.Identifier == page);
        var model = item.Type.GetProperty("Model")?.PropertyType;
        return model?.GetMethods(BindingFlags.Instance | BindingFlags.Public).Any(m => m.Name is "OnPost" or "OnPostAsync") == true;
    }
}

/// <summary>DEV-FIX-027C, BUG-034: ứng dụng chạy trong test phục vụ tệp tĩnh thật (nội dung, Content-Type, bản nén) như bản triển khai.</summary>
[Collection(WebAppCollection.Name)]
public sealed class DevFix027cStaticFilesHttpTests(WebAppFixture fixture)
{
    private static string SourceFile(params string[] parts)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "MSA.StatisticalAnalyzer.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        return Path.Combine([root.FullName, "src", "MSA.Analyzer.Web", "wwwroot", .. parts]);
    }

    [Theory]
    [InlineData("/css/site.css", "text/css", "css", "site.css")]
    [InlineData("/js/site.js", "text/javascript", "js", "site.js")]
    [InlineData("/lib/bootstrap/dist/css/bootstrap.min.css", "text/css", "lib", "bootstrap", "dist", "css", "bootstrap.min.css")]
    public async Task StaticFile_IsServedWithRealContentAndContentType_PlainAndGzip(string url, string mediaType, params string[] source)
    {
        var expected = await File.ReadAllBytesAsync(SourceFile(source));
        Assert.NotEmpty(expected);
        using var client = fixture.App.CreateClient();

        using (var plain = await client.GetAsync(url))
        {
            Assert.Equal(HttpStatusCode.OK, plain.StatusCode);
            Assert.Equal(mediaType, plain.Content.Headers.ContentType?.MediaType);
            Assert.Empty(plain.Content.Headers.ContentEncoding);
            var body = await plain.Content.ReadAsByteArrayAsync();
            Assert.Equal((long)expected.Length, plain.Content.Headers.ContentLength);
            Assert.Equal(expected, body);
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("gzip"));
        using var gzip = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, gzip.StatusCode);
        Assert.Equal(mediaType, gzip.Content.Headers.ContentType?.MediaType);
        Assert.Equal(new[] { "gzip" }, gzip.Content.Headers.ContentEncoding);
        var compressed = await gzip.Content.ReadAsByteArrayAsync();
        Assert.NotEmpty(compressed);
        await using var unzip = new GZipStream(new MemoryStream(compressed), CompressionMode.Decompress);
        var decompressed = new MemoryStream();
        await unzip.CopyToAsync(decompressed);
        Assert.Equal(expected, decompressed.ToArray());
    }

    [Fact]
    public async Task LayoutReferencedStylesheetsAndScripts_AreAllServedNonEmpty()
    {
        using var client = fixture.App.CreateClient();
        var html = await client.GetStringAsync("/Dashboard");
        var assets = System.Text.RegularExpressions.Regex.Matches(html, "(?:href|src)=\"(/(?:css|js|lib)/[^\"]+)\"")
            .Select(m => WebUtility.HtmlDecode(m.Groups[1].Value)).Distinct().ToArray();
        Assert.Contains(assets, a => a.StartsWith("/css/site", StringComparison.Ordinal));
        Assert.Contains(assets, a => a.StartsWith("/js/site", StringComparison.Ordinal));
        foreach (var asset in assets)
        {
            using var response = await client.GetAsync(asset);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{asset}: {(int)response.StatusCode}");
            Assert.True((await response.Content.ReadAsByteArrayAsync()).Length > 0, $"{asset} rỗng.");
            Assert.NotNull(response.Content.Headers.ContentType);
        }
    }
}

/// <summary>DEV-FIX-027C, BUG-035: vòng đời tiến trình ứng dụng con và fixture khi khởi động thất bại.</summary>
public sealed class DevFix027cHarnessTests
{
    [Fact]
    public async Task Fixture_DisposeAfterFailedOrMissingStart_DoesNotThrow_AndAppAccessExplains()
    {
        var fixture = new WebAppFixture();
        await fixture.DisposeAsync();
        var error = Assert.Throws<InvalidOperationException>(() => fixture.App);
        Assert.Contains("chưa khởi động", error.Message);
    }

    [Fact]
    public async Task StartFailure_ThrowsStartupError_NotNullReference()
    {
        // Data Source trỏ vào thư mục là một tệp: migrate thất bại, ứng dụng thoát khi khởi động.
        var blocker = Path.Combine(Path.GetTempPath(), "msa-devfix027c-blocker-" + Guid.NewGuid().ToString("N"));
        await File.WriteAllTextAsync(blocker, "x");
        try
        {
            var error = await Assert.ThrowsAnyAsync<Exception>(() =>
                WebAppProcess.StartAsync(connectionString: $"Data Source={Path.Combine(blocker, "sub", "x.db")}"));
            Assert.IsNotType<NullReferenceException>(error);
            Assert.Contains("Ứng dụng đã dừng khi khởi động", error.Message);
        }
        finally
        {
            File.Delete(blocker);
        }
    }

    [Fact]
    public async Task ChildProcess_IsBoundToTestProcess_AndDisposeIsIdempotent()
    {
        var app = await WebAppProcess.StartAsync();
        var pid = app.ProcessId;
        var work = app.WorkDirectory;
        if (OperatingSystem.IsWindows()) Assert.True(app.BoundToTestProcess, "Tiến trình ứng dụng phải nằm trong Job Object kill-on-close.");
        Assert.True(File.Exists(Path.Combine(work, "msa-test-owner.txt")));
        await app.DisposeAsync();
        await app.DisposeAsync();
        Assert.False(IsRunning(pid), "Tiến trình ứng dụng còn chạy sau DisposeAsync.");
        Assert.False(Directory.Exists(work), "Thư mục tạm còn sau DisposeAsync.");
    }

    private static bool IsRunning(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException) { return false; }
    }
}
