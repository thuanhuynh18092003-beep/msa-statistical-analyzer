using System.Net;
using System.Net.Http.Headers;
using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Tests.Http;
using MSA.Analyzer.Tests.Task026;
using MSA.Analyzer.Tests.Task030;
using MSA.Analyzer.Web.Hosting;

namespace MSA.Analyzer.Tests.Task036;

/// <summary>
/// TASK-036 (ADR-005 §9.1, §9.2): CSP đích không còn <c>'unsafe-inline'</c>, có <c>Permissions-Policy</c>, và HTML của mọi trang
/// (gồm trang lỗi và trang có dữ liệu biểu đồ) không còn mã nội tuyến. Chạy trên ứng dụng thật (Kestrel, Production).
/// </summary>
[Collection(WebAppCollection.Name)]
public sealed class Task036CspHttpTests(WebAppFixture fixture)
{
    private WebAppProcess App => fixture.App;

    /// <summary>Chuỗi CSP đích ADR-005 §4.1, viết thẳng (không lấy từ hằng số của mã) để thêm lại <c>'unsafe-inline'</c> là FAIL.</summary>
    internal const string TargetCsp =
        "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; font-src 'self'; connect-src 'self'; " +
        "object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'";

    internal const string TargetPermissionsPolicy = "camera=(), microphone=(), geolocation=(), payment=(), usb=()";

    internal static void AssertSecurityHeaders(HttpResponseMessage response, string what)
    {
        Assert.True(response.Headers.TryGetValues("Content-Security-Policy", out var csp), $"{what}: thiếu Content-Security-Policy.");
        Assert.Equal(TargetCsp, Assert.Single(csp));
        Assert.DoesNotContain("unsafe-inline", csp.Single());
        Assert.False(response.Headers.Contains("Content-Security-Policy-Report-Only"), $"{what}: còn Content-Security-Policy-Report-Only.");
        Assert.True(response.Headers.TryGetValues("Permissions-Policy", out var permissions), $"{what}: thiếu Permissions-Policy.");
        Assert.Equal(TargetPermissionsPolicy, Assert.Single(permissions));
        // Header đã nghiệm thu trước đó giữ nguyên.
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.Equal("same-origin", response.Headers.GetValues("Referrer-Policy").Single());
    }

    [Fact]
    public void Constants_EqualAdr005Target()
    {
        Assert.Equal(TargetCsp, SecurityHeaders.ContentSecurityPolicy);
        Assert.Equal(TargetPermissionsPolicy, SecurityHeaders.PermissionsPolicy);
    }

    /// <summary>ADR-005 §9.1: header của trang, tệp tĩnh (JS theo trang, CSS, thư viện), trang lỗi và phản hồi văn bản thuần.</summary>
    [Fact]
    public async Task EveryKindOfResponse_HasTargetCsp_AndPermissionsPolicy()
    {
        var grr = await DevFix027bHttpTests.CreateGrrStudyAsync(App);
        using var client = App.CreateClient();
        var token = await Task026Http.AntiforgeryAsync(client);
        var checkedResponses = 0;
        async Task Check(HttpRequestMessage request, HttpStatusCode expected)
        {
            var what = $"{request.Method} {request.RequestUri}";
            using var response = await client.SendAsync(request);
            Assert.True(response.StatusCode == expected, $"{what}: {(int)response.StatusCode}");
            AssertSecurityHeaders(response, what);
            checkedResponses++;
        }
        HttpRequestMessage Get(string url) => new(HttpMethod.Get, url);
        await Check(Get("/Dashboard"), HttpStatusCode.OK);
        await Check(Get($"/GRR/{grr}/Worksheet"), HttpStatusCode.OK);
        await Check(Get("/js/site.js"), HttpStatusCode.OK);
        await Check(Get("/js/pages/grr-worksheet.js"), HttpStatusCode.OK);
        await Check(Get("/css/site.css"), HttpStatusCode.OK);
        await Check(Get("/css/report-preview.css"), HttpStatusCode.OK);
        await Check(Get("/lib/chartjs/chart.umd.min.js"), HttpStatusCode.OK);
        await Check(Get("/js/pages/khong-co.js"), HttpStatusCode.NotFound);
        await Check(Get("/khong-ton-tai"), HttpStatusCode.NotFound);
        await Check(Get($"/GRR/{Guid.Empty}/Worksheet"), HttpStatusCode.NotFound);
        await Check(Get("/healthz"), HttpStatusCode.OK);
        await Check(new HttpRequestMessage(HttpMethod.Post, "/Dashboard") { Content = new FormUrlEncodedContent([]) }, HttpStatusCode.BadRequest);
        await Check(new HttpRequestMessage(HttpMethod.Post, "/Dashboard") { Content = new FormUrlEncodedContent([new("__RequestVerificationToken", token)]) },
            HttpStatusCode.MethodNotAllowed);
        await Check(new HttpRequestMessage(HttpMethod.Put, "/Dashboard"), HttpStatusCode.MethodNotAllowed);
        await Check(new HttpRequestMessage(HttpMethod.Delete, "/js/site.js"), HttpStatusCode.MethodNotAllowed);
        Assert.Equal(15, checkedResponses);
    }

    /// <summary>ADR-005 §9.1: trang 413 (thân 9 MiB được đọc bỏ rồi từ chối) cũng mang CSP đích.</summary>
    [Fact]
    public async Task RequestEntityTooLargePage_HasTargetCsp_AndNoInlineCode()
    {
        var arr = await DevFix027bHttpTests.CreateArrStudyAsync(App);
        using var client = App.CreateClient();
        var html = await client.GetStringAsync($"/ARR/{arr}/Import");
        using var content = Upload(WebAppProcess.Antiforgery(html), WebAppProcess.StudyToken(html), "Upload", "lon.csv", new byte[9 * 1024 * 1024]);
        using var response = await client.PostAsync($"/ARR/{arr}/Import?handler=Preview", content);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        AssertSecurityHeaders(response, "413");
        var page = await response.Content.ReadAsStringAsync();
        DevFix026aHttpTests.AssertStatusPage(WebUtility.HtmlDecode(page), 413, "Dữ liệu gửi lên vượt giới hạn dung lượng");
        Assert.Empty(InlineCodeScanner.Find(page));
        Assert.Equal(["status-code"], InlineCodeScanner.PageScripts(page));
    }

    private static MultipartFormDataContent Upload(string antiforgery, string token, string field, string fileName, byte[] data)
    {
        var content = new MultipartFormDataContent
        {
            { new StringContent(antiforgery), "__RequestVerificationToken" },
            { new StringContent(token), "Token" }
        };
        var file = new ByteArrayContent(data);
        file.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        content.Add(file, field, fileName);
        return content;
    }

    /// <summary>
    /// ADR-005 §9.2: render mọi trang Razor đã biên dịch (danh sách lấy từ assembly, trang mới chưa có trong bảng làm FAIL), các nhánh
    /// hiển thị khác của cùng trang (bản xem trước nhập tệp, cấu hình ngoài giới hạn, lỗi kiểm tra, biểu đồ có dữ liệu) và trang lỗi
    /// 400/403/404/405/413/429/500/503. Khẳng định 0 script có nội dung (trừ JSON), 0 <c>on*=</c>, 0 <c>&lt;style&gt;</c>, 0 <c>style=</c>,
    /// và mỗi tệp <c>/js/pages/*.js</c> được nạp đều tồn tại (200, <c>text/javascript</c>, CSP đích).
    /// </summary>
    [Fact]
    public async Task EveryPage_AndRenderVariant_HasNoInlineScriptStyleOrEventHandler()
    {
        Guid grr, grrRun, arr, arrRun, legacy, version;
        await using (var db = App.CreateDbContext())
        {
            (grr, grrRun) = await Task026Data.GrrWithRunAsync(db, "T036-G");
            (arr, arrRun) = await Task026Data.ArrWithRunAsync(db, "T036-A");
            legacy = await LegacyStudies.CreateAsync(db, 500, 20, 10, code: "T036-LIM");
        }
        using var client = App.CreateClient();
        var token = await Task026Http.AntiforgeryAsync(client);
        using (var export = await Task026Http.ExportAsync(client, "grr", grr, grrRun, "xlsx", token))
            Assert.Equal(HttpStatusCode.OK, export.StatusCode);
        await using (var db = App.CreateDbContext()) version = await db.ReportRecords.Where(x => x.StudyId == grr).Select(x => x.Id).FirstAsync();
        var adminId = await Task034.TestAuth.EnsureUserAsync(App.DatabasePath, Task034.TestUser.Admin);
        using var admin = App.CreateClient(Task034.TestUser.Admin);
        using var viewer = App.CreateClient(Task034.TestUser.Viewer);
        using var anonymous = App.CreateAnonymousClient();

        var pages = new Dictionary<string, string>
        {
            ["/Pages/Index.cshtml"] = "/",
            ["/Pages/Error.cshtml"] = "/Error",
            ["/Pages/StatusCode.cshtml"] = "/StatusCode/404",
            ["/Pages/Dashboard/Index.cshtml"] = "/Dashboard",
            ["/Pages/Studies/Index.cshtml"] = "/Studies",
            ["/Pages/Studies/Create.cshtml"] = "/Studies/Create",
            ["/Pages/Studies/Details.cshtml"] = $"/Studies/{grr}",
            ["/Pages/Studies/Edit.cshtml"] = $"/Studies/{grr}/Edit",
            ["/Pages/GRR/Index.cshtml"] = "/GRR",
            ["/Pages/GRR/Worksheet.cshtml"] = $"/GRR/{grr}/Worksheet",
            ["/Pages/GRR/History.cshtml"] = $"/GRR/{grr}/History",
            ["/Pages/GRR/Results.cshtml"] = $"/GRR/{grr}/Results/{grrRun}",
            ["/Pages/ARR/Index.cshtml"] = "/ARR",
            ["/Pages/ARR/Import.cshtml"] = $"/ARR/{arr}/Import",
            ["/Pages/ARR/Worksheet.cshtml"] = $"/ARR/{arr}/Worksheet",
            ["/Pages/ARR/Results.cshtml"] = $"/ARR/{arr}/Results/{arrRun}",
            ["/Pages/Reports/Index.cshtml"] = "/Reports",
            ["/Pages/Reports/Preview.cshtml"] = $"/Reports/grr/{grr}/{grrRun}",
            ["/Pages/Reports/Download.cshtml"] = $"/Reports/Versions/{version}/Download",
            // TASK-045: Qr:Enabled=false → 404 (quét ở "Trang lỗi"); trang tem thật quét ở Task045.LabelHttpTests.
            ["/Pages/Labels/Label.cshtml"] = $"/Labels/{Guid.Empty}",
            // TASK-046: mã không có → 404; trang có tem quét ở Task046.QrManageHttpTests.
            ["/Pages/Labels/Lookup.cshtml"] = "/q/ABCDEFGHIJKLMNOPQRSTUV2345",
            // TASK-034: trang đăng nhập và quản trị (quét riêng bên dưới bằng client ẩn danh / Quản trị).
            ["/Pages/Account/Login.cshtml"] = "/Account/Login",
            ["/Pages/Account/Logout.cshtml"] = "/Account/Logout",
            ["/Pages/Account/ChangePassword.cshtml"] = "/Account/ChangePassword",
            ["/Pages/Admin/Users/Index.cshtml"] = "/Admin/Users",
            ["/Pages/Admin/Users/Create.cshtml"] = "/Admin/Users/Create",
            ["/Pages/Admin/Users/Edit.cshtml"] = $"/Admin/Users/{adminId}/Edit",
            // TASK-035: nhật ký kiểm toán (audit.read; quét bằng client Quản trị).
            ["/Pages/Audit/Index.cshtml"] = "/Audit",
        };
        Assert.Equal(DevFix027cUnmatchedHandlerHttpTests.CompiledPages(), pages.Keys.Order(StringComparer.Ordinal).ToArray());

        var scanned = new List<string>();
        var scripts = new HashSet<string>();
        async Task<string> Scan(string what, HttpResponseMessage response, HttpStatusCode expected, HttpClient? by = null)
        {
            Assert.True(response.StatusCode == expected, $"{what}: {(int)response.StatusCode}");
            Assert.StartsWith("text/html", response.Content.Headers.ContentType?.MediaType);
            AssertSecurityHeaders(response, what);
            var html = await response.Content.ReadAsStringAsync();
            var violations = InlineCodeScanner.Find(html);
            Assert.True(violations.Count == 0, $"{what}:\n" + string.Join("\n", violations));
            foreach (var name in InlineCodeScanner.PageScripts(html))
                if (scripts.Add(name)) await InlineCodeScanner.PageScriptAsync(by ?? client, html, name);
            scanned.Add(what);
            return html;
        }
        async Task<string> ScanGet(string url, HttpStatusCode expected = HttpStatusCode.OK, HttpClient? by = null)
        {
            using var response = await (by ?? client).GetAsync(url);
            return await Scan("GET " + url, response, expected, by);
        }
        async Task<string> ScanPost(string url, HttpContent content, HttpStatusCode expected, HttpClient? by = null)
        {
            using var response = await (by ?? client).PostAsync(url, content);
            return await Scan("POST " + url, response, expected, by);
        }

        foreach (var (_, url) in pages.Where(p => p.Key is not ("/Pages/Index.cshtml" or "/Pages/Reports/Download.cshtml" or "/Pages/Labels/Label.cshtml" or "/Pages/Labels/Lookup.cshtml") && !p.Key.StartsWith("/Pages/Admin/", StringComparison.Ordinal) &&
                     p.Key is not ("/Pages/Account/Login.cshtml" or "/Pages/Audit/Index.cshtml"))) await ScanGet(url);
        // TASK-034: trang đăng nhập (ẩn danh), quản trị người dùng (Quản trị), trang 403 thật (Người xem).
        var login = await ScanGet(pages["/Pages/Account/Login.cshtml"], by: anonymous);
        await ScanPost("/Account/Login", new FormUrlEncodedContent([new("__RequestVerificationToken", WebAppProcess.Antiforgery(login)),
            new("UserName", "khong.co"), new("Password", "sai-mat-khau-1")]), HttpStatusCode.OK, anonymous);
        foreach (var key in new[] { "/Pages/Admin/Users/Index.cshtml", "/Pages/Admin/Users/Edit.cshtml", "/Pages/Audit/Index.cshtml" }) await ScanGet(pages[key], by: admin);
        // TASK-035: biến thể có thẻ Lịch sử thao tác (audit.read) của trang Study và trang nhật ký có bộ lọc sai.
        await ScanGet(pages["/Pages/Studies/Details.cshtml"], by: admin);
        await ScanGet("/Audit?fromDate=sai&actionCode=Study.Create", by: admin);
        var adminCreate = await ScanGet(pages["/Pages/Admin/Users/Create.cshtml"], by: admin);
        await ScanPost("/Admin/Users/Create", new FormUrlEncodedContent([new("__RequestVerificationToken", WebAppProcess.Antiforgery(adminCreate)),
            new("UserName", "x y"), new("TemporaryPassword", "ngan")]), HttpStatusCode.OK, admin);
        await ScanGet("/Studies/Create", HttpStatusCode.Forbidden, viewer);
        using (var root = await client.GetAsync("/")) Assert.Equal(HttpStatusCode.Redirect, root.StatusCode);
        // Download trả tệp khi tệp lưu còn nguyên (HTML của trang chỉ render khi lỗi toàn vẹn: DownloadIntegrityErrorPage_* bên dưới).
        using (var download = await client.GetAsync(pages["/Pages/Reports/Download.cshtml"]))
        {
            Assert.Equal(HttpStatusCode.OK, download.StatusCode);
            Assert.Equal(Task026Http.Xlsx, download.Content.Headers.ContentType?.MediaType);
            AssertSecurityHeaders(download, "GET Download");
        }

        // Nhánh hiển thị khác.
        var arrBlank = await DevFix027bHttpTests.CreateArrStudyAsync(App);
        var grrBlank = await DevFix027bHttpTests.CreateGrrStudyAsync(App);
        await ScanGet($"/GRR/{legacy}/Worksheet");                         // cấu hình ngoài giới hạn (TASK-030)
        await ScanGet($"/Studies/{legacy}/Edit");
        await ScanGet($"/GRR/{grrBlank}/Results");                         // chưa có kết quả
        await ScanGet($"/Studies/{arr}/Edit");
        await ScanGet($"/ARR/{arr}/Results/{arrRun}?pageNumber=1");
        await ScanGet($"/Reports/arr/{arr}/{arrRun}");
        await ScanGet("/Dashboard?Type=Grr");
        await ScanGet("/Studies?Search=T036");
        await ScanGet("/Reports?runId=" + grrRun);

        var worksheet = await ScanGet($"/GRR/{grrBlank}/Worksheet");
        var af = WebAppProcess.Antiforgery(worksheet);
        var studyToken = WebAppProcess.StudyToken(worksheet);
        await ScanPost($"/GRR/{grrBlank}/Worksheet?handler=Save", new FormUrlEncodedContent(
            [new("__RequestVerificationToken", af), new("WorksheetMarker", "complete"), new("Token", studyToken), new("Measurements[0]", "abc")]),
            HttpStatusCode.OK);                                              // lỗi kiểm tra số đo
        var template = await client.GetByteArrayAsync($"/GRR/{grrBlank}/Worksheet?handler=Template");
        await ScanPost($"/GRR/{grrBlank}/Worksheet?handler=Preview", Upload(af, studyToken, "ImportFile", "mau.csv", template), HttpStatusCode.OK);

        var import = await ScanGet($"/ARR/{arrBlank}/Import");
        Assert.Contains(MSA.Analyzer.Web.TagHelpers.ValidationSummaryCspTagHelper.Replacement, import); // asp-validation-summary="All" khi chưa có lỗi
        var arrTemplate = await client.GetByteArrayAsync($"/ARR/{arrBlank}/Worksheet?handler=Download&format=csv&template=true");
        await ScanPost($"/ARR/{arrBlank}/Import?handler=Preview",
            Upload(WebAppProcess.Antiforgery(import), WebAppProcess.StudyToken(import), "Upload", "mau.csv", arrTemplate), HttpStatusCode.OK);
        await ScanPost("/Studies/Create", new FormUrlEncodedContent([new("__RequestVerificationToken", token), new("Input.Type", "Grr"),
            new("Input.NumberOfParts", "0")]), HttpStatusCode.OK);           // biểu mẫu Study có lỗi kiểm tra

        // Trang lỗi.
        await ScanPost("/Dashboard", new FormUrlEncodedContent([]), HttpStatusCode.BadRequest);
        await ScanPost("/Dashboard", new FormUrlEncodedContent([new("__RequestVerificationToken", token)]), HttpStatusCode.MethodNotAllowed);
        await ScanGet("/khong-ton-tai", HttpStatusCode.NotFound);
        await ScanGet($"/Studies/{Guid.Empty}", HttpStatusCode.NotFound);
        await ScanGet(pages["/Pages/Labels/Label.cshtml"], HttpStatusCode.NotFound);
        await ScanGet(pages["/Pages/Labels/Lookup.cshtml"], HttpStatusCode.NotFound);
        foreach (var code in new[] { 400, 403, 413, 429, 500, 503 }) await ScanGet($"/StatusCode/{code}");

        // TASK-035: +3 (trang /Audit, trang Study có thẻ Lịch sử thao tác, /Audit có bộ lọc sai).
        // TASK-045: +1 (đường dẫn trang tem khi QR tắt).
        // TASK-046: +1 (tra cứu tem không thấy).
        Assert.Equal(17 + 9 + 6 + 10 + 9 + 3 + 1 + 1, scanned.Count);
        // Mọi tệp JS theo trang đều được ít nhất một trang nạp và tải được.
        Assert.Equal(["arr-import", "arr-results", "arr-worksheet", "dashboard", "grr-results", "grr-worksheet", "report-preview", "status-code", "study-form"],
            scripts.Order(StringComparer.Ordinal).ToArray());
    }

    /// <summary>
    /// ADR-005 §9.2: HTML của trang Reports/Download (chỉ render khi tệp đã lưu không khớp mã kiểm tra, HTTP 500). Cần sửa nội dung đã lưu
    /// (bỏ trigger chỉ-thêm) nên chạy trên ứng dụng và CSDL riêng, như Task026HttpTests.
    /// </summary>
    [Fact]
    public async Task DownloadIntegrityErrorPage_HasTargetCsp_AndNoInlineCode()
    {
        await using var app = await WebAppProcess.StartAsync();
        Guid grr, run, id;
        await using (var db = app.CreateDbContext()) (grr, run) = await Task026Data.GrrWithRunAsync(db, "T036-TAMPER");
        using var client = app.CreateClient();
        using (var export = await Task026Http.ExportAsync(client, "grr", grr, run, "xlsx")) Assert.Equal(HttpStatusCode.OK, export.StatusCode);
        await using (var db = app.CreateDbContext()) id = await db.ReportRecords.Where(x => x.StudyId == grr).Select(x => x.Id).SingleAsync();
        await using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={app.DatabasePath};Pooling=False"))
        {
            await connection.OpenAsync();
            await Task026Data.ExecuteAsync(connection, "DROP TRIGGER \"TR_ReportRecordContents_NoUpdate\"");
            Assert.Equal(1, await Task026Data.ExecuteAsync(connection,
                $"UPDATE ReportRecordContents SET Content = X'504B0304' WHERE ReportRecordId = '{id.ToString().ToUpperInvariant()}'"));
        }
        using var response = await client.GetAsync($"/Reports/Versions/{id}/Download");
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        AssertSecurityHeaders(response, "Download 500");
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("id=\"report-integrity-error\"", html);
        Assert.Empty(InlineCodeScanner.Find(html));
    }

    /// <summary>ADR-005 §4.1 quy tắc 2: nút Lưu trữ dùng <c>data-confirm</c> (trình xử lý chung trong <c>site.js</c>), không còn <c>onsubmit</c>.</summary>
    [Fact]
    public async Task ArchiveForm_UsesDataConfirm_HandledBySiteJs()
    {
        await DevFix027bHttpTests.CreateGrrStudyAsync(App);
        using var client = App.CreateClient();
        var html = await client.GetStringAsync("/Studies");
        Assert.Matches(new System.Text.RegularExpressions.Regex(
            @"<form(?=[^>]*\sdata-confirm=""Bạn có chắc muốn lưu trữ nghiên cứu này\?"")(?=[^>]*\saction=""/Studies\?handler=Archive"")[^>]*>"),
            WebUtility.HtmlDecode(html));
        Assert.DoesNotContain("onsubmit", html);
        var site = await client.GetStringAsync("/js/site.js");
        Assert.Contains("document.addEventListener('submit', event => {", site);
        Assert.Contains("form.dataset.confirm && !confirm(form.dataset.confirm)) event.preventDefault();", site);
    }
}
