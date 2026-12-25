using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Tests.Http;
using MSA.Analyzer.Web.Hosting;

namespace MSA.Analyzer.Tests.Task026;

/// <summary>
/// TASK-026 trên ứng dụng chạy thật (Kestrel, Production, SQLite cô lập): xuất POST có antiforgery, GET cũ 303, tải lại đúng byte,
/// trang Lịch sử báo cáo, 404/500 tiếng Việt, vượt kích thước, thẻ Dashboard.
/// </summary>
[Collection(Task026Collection.Name)]
public sealed partial class Task026HttpTests(WebAppFixture fixture)
{
    private WebAppProcess App => fixture.App;

    private static async Task<string> Html(HttpResponseMessage response) => WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

    private static async Task<(int Records, int Contents)> CountAsync(WebAppProcess app, Guid studyId)
    {
        await using var db = app.CreateDbContext();
        return (await db.ReportRecords.CountAsync(x => x.StudyId == studyId),
            await db.ReportRecordContents.CountAsync(c => db.ReportRecords.Any(r => r.Id == c.ReportRecordId && r.StudyId == studyId)));
    }

    private static async Task<(Guid Study, Guid Run)> GrrAsync(WebAppProcess app, string code)
    {
        await using var db = app.CreateDbContext();
        return await Task026Data.GrrWithRunAsync(db, code);
    }

    private static async Task<(Guid Study, Guid Run)> ArrAsync(WebAppProcess app, string code)
    {
        await using var db = app.CreateDbContext();
        return await Task026Data.ArrWithRunAsync(db, code);
    }

    // ---------- AC-01, AC-02, AC-03 ----------

    [Theory]
    [InlineData("grr")]
    [InlineData("arr")]
    public async Task PostExport_ReturnsIssuedFile_StoredByteForByte_AndDownloadReturnsSameBytes(string kind)
    {
        var code = "H26-EXP-" + kind.ToUpperInvariant();
        var (study, run) = kind == "grr" ? await GrrAsync(App, code) : await ArrAsync(App, code);
        using var client = App.CreateClient();
        var version = 0;
        foreach (var format in new[] { "pdf", "xlsx" })
        {
            version++;
            byte[] body;
            using (var response = await Task026Http.ExportAsync(client, kind, study, run, format))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.Equal(format == "pdf" ? "application/pdf" : Task026Http.Xlsx, response.Content.Headers.ContentType?.MediaType);
                Assert.Equal($"{code}-BC{version:000}.{format}", response.Content.Headers.ContentDisposition?.FileNameStar);
                Assert.True(response.Headers.CacheControl?.NoStore);
                body = await response.Content.ReadAsByteArrayAsync();
            }
            Assert.Equal((version, version), await CountAsync(App, study));

            Guid id;
            await using (var db = App.CreateDbContext())
            {
                var record = await db.ReportRecords.AsNoTracking().SingleAsync(x => x.StudyId == study && x.ReportVersion == version);
                var stored = await db.ReportRecordContents.AsNoTracking().Where(x => x.ReportRecordId == record.Id).Select(x => x.Content).SingleAsync();
                Assert.Equal(Convert.ToHexString(SHA256.HashData(body)), record.Sha256);
                Assert.Equal(body.LongLength, record.SizeBytes);
                Assert.Equal(body, stored);
                Assert.Equal((format, $"{code}-BC{version:000}", run), (record.Format, record.ReportCode, record.RunId!.Value));
                // TASK-035 (ADR-002 §4.6): phiên bản báo cáo ghi người phát hành (Kỹ sư MSA của client mặc định).
                Assert.Equal(await Task034.TestAuth.EnsureUserAsync(App.DatabasePath, Task034.TestUser.Engineer), record.GeneratedByUserId);
                id = record.Id;
            }

            using (var again = await client.GetAsync($"/Reports/Versions/{id}/Download"))
            {
                Assert.Equal(HttpStatusCode.OK, again.StatusCode);
                Assert.Equal(body, await again.Content.ReadAsByteArrayAsync());
                Assert.Equal($"{code}-BC{version:000}.{format}", again.Content.Headers.ContentDisposition?.FileNameStar);
                Assert.True(again.Headers.CacheControl?.NoStore);
            }
            Assert.Equal((version, version), await CountAsync(App, study));
        }
    }

    // ---------- AC-04 ----------

    [Fact]
    public async Task GetRequests_CreateNoRows_AndOldFormatQueryRedirects303ToPreview()
    {
        var (study, run) = await GrrAsync(App, "H26-GET");
        var (arr, arrRun) = await ArrAsync(App, "H26-GET-A");
        using var client = App.CreateClient();
        using (var issued = await Task026Http.ExportAsync(client, "grr", study, run, "pdf")) Assert.Equal(HttpStatusCode.OK, issued.StatusCode);
        Guid id;
        await using (var db = App.CreateDbContext()) id = await db.ReportRecords.Where(x => x.StudyId == study).Select(x => x.Id).SingleAsync();
        var before = (await CountAsync(App, study), await CountAsync(App, arr));

        foreach (var (kind, s, r) in new[] { ("grr", study, run), ("arr", arr, arrRun) })
        foreach (var format in new[] { "pdf", "xlsx" })
        foreach (var page in new[] { "", "&pageNumber=3" })
        {
            using var old = await client.GetAsync($"/Reports/{kind}/{s}/{r}?format={format}{page}");
            Assert.Equal(HttpStatusCode.SeeOther, old.StatusCode);
            Assert.Equal($"/Reports/{kind}/{s}/{r}{(page == "" ? "" : "?pageNumber=3")}", old.Headers.Location?.OriginalString);
            Assert.Empty(await old.Content.ReadAsByteArrayAsync());
        }
        foreach (var url in new[]
                 {
                     $"/Reports/grr/{study}/{run}", $"/Reports/arr/{arr}/{arrRun}", "/Reports", $"/Reports?studyId={study}", $"/Reports?runId={run}",
                     $"/Studies/{study}", $"/GRR/{study}/Results/{run}", $"/GRR/{study}/Results", $"/ARR/{arr}/Results/{arrRun}", "/Dashboard",
                     $"/Reports/Versions/{id}/Download"
                 })
        {
            using var response = await client.GetAsync(url);
            Assert.True(response.IsSuccessStatusCode, $"{url}: {(int)response.StatusCode}");
        }
        // GET gắn handler Export (không có handler GET tên Export): không phát hành, không trả tệp.
        using (var handler = await client.GetAsync($"/Reports/grr/{study}/{run}?handler=Export&format=pdf"))
        {
            Assert.Equal(HttpStatusCode.SeeOther, handler.StatusCode);
            Assert.Empty(await handler.Content.ReadAsByteArrayAsync());
        }
        using (var head = await client.SendAsync(new HttpRequestMessage(HttpMethod.Head, $"/Reports/grr/{study}/{run}?format=pdf")))
            Assert.Equal(HttpStatusCode.SeeOther, head.StatusCode);
        Assert.Equal(before, (await CountAsync(App, study), await CountAsync(App, arr)));
    }

    // ---------- AC-05 ----------

    [Fact]
    public async Task PostExport_WithoutValidAntiforgery_Returns400_AndCreatesNoRows()
    {
        var (study, run) = await GrrAsync(App, "H26-CSRF");
        using var client = App.CreateClient();
        using var other = App.CreateClient();
        var foreignToken = await Task026Http.AntiforgeryAsync(other);
        await Task026Http.AntiforgeryAsync(client);
        foreach (var (token, withToken) in new[] { ((string?)null, false), ("khong-hop-le", true), (foreignToken, true) })
        {
            using var response = await Task026Http.ExportAsync(client, "grr", study, run, "pdf", token, withToken);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains("Phiên làm việc đã hết hạn hoặc biểu mẫu không hợp lệ", await Html(response));
        }
        // Không có cookie antiforgery (client mới) dù có token của client khác.
        using var fresh = App.CreateClient();
        using (var response = await Task026Http.ExportAsync(fresh, "grr", study, run, "xlsx", foreignToken))
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal((0, 0), await CountAsync(App, study));
    }

    // ---------- AC-06, AC-18 ----------

    [Fact]
    public async Task PostExport_Errors_ReturnSpecifiedStatus_AndCreateNoRows()
    {
        var (study, run) = await GrrAsync(App, "H26-ERR");
        var (arr, arrRun) = await ArrAsync(App, "H26-ERR-A");
        var missing = Task029Http.Missing;
        using var client = App.CreateClient();
        var token = await Task026Http.AntiforgeryAsync(client);
        foreach (var format in new[] { "doc", "PDF", "", "pdf.exe" })
            using (var response = await Task026Http.ExportAsync(client, "grr", study, run, format, token))
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        foreach (var (kind, s, r) in new[]
                 {
                     ("grr", missing, missing), ("grr", study, missing), ("grr", study, arrRun), ("arr", study, run),
                     ("xyz", study, run), ("grr", arr, arrRun), ("arr", arr, run)
                 })
        {
            using var response = await Task026Http.ExportAsync(client, kind, s, r, "pdf", token);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            var html = await Html(response);
            Assert.Contains("id=\"status-code-message\" data-status-code=\"404\"", html);
            Assert.Contains("<title>Không tìm thấy - MSA Phân tích thống kê</title>", html);
        }
        Assert.Equal((0, 0), await CountAsync(App, study));
        Assert.Equal((0, 0), await CountAsync(App, arr));
    }

    [Fact]
    public async Task Download_MissingIdOrLegacyRowWithoutFile_Returns404VietnameseLayoutPage()
    {
        var (study, _) = await GrrAsync(App, "H26-404");
        var legacy = Guid.NewGuid();
        await using (var db = App.CreateDbContext())
            await db.ExecuteSqlRawInWriteTransactionAsync("INSERT INTO \"ReportRecords\" (\"Id\", \"StudyId\", \"AnalysisResultVersion\", \"ReportVersion\", \"GeneratedAtUtc\") VALUES ({0}, {1}, 1, 1, {2})",
                legacy, study, new DateTime(2026, 11, 20, 1, 2, 3, DateTimeKind.Utc));
        using var client = App.CreateClient();
        foreach (var url in new[] { $"/Reports/Versions/{Task029Http.Missing}/Download", $"/Reports/Versions/{legacy}/Download", "/Reports/Versions/khong-phai-guid/Download" })
            Assert.Null(await Bug022023HttpTests.Not404LayoutPageAsync(client, url));
        // Trang lịch sử: dòng cũ có nhãn "dữ liệu cũ", nút Tải lại bị vô hiệu.
        var html = await Html(await client.GetAsync("/Reports?search=H26-404"));
        Assert.Contains("BC001 (dữ liệu cũ)", html);
        Assert.Contains("Không có tệp lưu (dữ liệu cũ)", html);
        Assert.Contains("disabled>Tải lại</button>", html);
        Assert.DoesNotContain($"/Reports/Versions/{legacy}/Download", html);
        Assert.Contains("<td>Không xác định</td>", html);
        Assert.Contains("Không rõ", html);
    }

    // ---------- AC-13, AC-19 ----------

    [Fact]
    public async Task ReportsPage_ShowsColumns_Paginates20_ClampsPage_FiltersAndUsesVietnameseFormats()
    {
        var (study, run) = await GrrAsync(App, "H26-LIST");
        var (arr, arrRun) = await ArrAsync(App, "H26-LIST-A");
        using var client = App.CreateClient();
        var token = await Task026Http.AntiforgeryAsync(client);
        for (var i = 0; i < 21; i++)
            using (var response = await Task026Http.ExportAsync(client, "grr", study, run, i % 2 == 0 ? "xlsx" : "pdf", token))
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var response = await Task026Http.ExportAsync(client, "arr", arr, arrRun, "pdf", token)) Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var page = await client.GetAsync("/Reports?search=H26-LIST");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.True(page.Headers.CacheControl?.NoStore);
        Assert.Equal(SecurityHeaders.ContentSecurityPolicy, page.Headers.GetValues("Content-Security-Policy").Single());
        var html = await Html(page);
        Assert.Contains("<title>Lịch sử báo cáo - MSA Phân tích thống kê</title>", html);
        foreach (var header in new[] { "Mã báo cáo", "Nghiên cứu", "Loại", "Định dạng", "Lần phân tích", "Phiên bản dữ liệu", "Thời điểm xuất (UTC)", "Người tạo", "Kích thước", "SHA-256", "Thao tác" })
            Assert.Contains($"<th scope=\"col\"{(header is "Kích thước" or "Thao tác" ? " class=\"text-end\"" : "")}>{header}</th>", html);
        Assert.Equal(20, Rows(html));
        Assert.Contains("22 phiên bản", html);
        Assert.Contains("Trang 1 / 2", html);
        // Mới nhất trước: bản AR&R xuất cuối ở đầu trang 1.
        Assert.Matches("data-report-id=\"[^\"]+\">\\s*<td class=\"fw-semibold report-code\">H26-LIST-A-BC001</td>", html);
        // TASK-035: cột Người tạo hiện "Tên hiển thị (tên đăng nhập)" của người phát hành.
        Assert.Contains($"<td>Người thử {Task034.TestUser.Engineer.UserName} ({Task034.TestUser.Engineer.UserName})</td>", html);
        Assert.DoesNotContain("Không xác định (trước khi có đăng nhập)", html);
        Assert.Matches(@"<td class=""text-nowrap"">\d{2}/\d{2}/\d{4} \d{2}:\d{2}:\d{2}</td>", html);
        Assert.Matches(@"<td class=""text-end text-nowrap"">\d+,\d KB</td>", html);
        Assert.Matches("<code title=\"[0-9A-F]{64}\">[0-9A-F]{12}</code>", html);
        Assert.Contains($"href=\"/GRR/{study}/Results/{run}\"", html);
        Assert.Contains($"href=\"/ARR/{arr}/Results/{arrRun}\"", html);
        Assert.Contains("Hiện hành</span>", html);
        Assert.Contains($"href=\"/Studies/{study}\"", html);
        // AC-19: phần nội dung trang mới không có script/style nội tuyến.
        var main = Regex.Match(html, "<main class=\"content\" role=\"main\">(.*)</main>", RegexOptions.Singleline).Groups[1].Value;
        Assert.DoesNotContain("<script", main);
        Assert.DoesNotContain(" style=", main);
        Assert.DoesNotContain(" onclick=", main);

        foreach (var (query, expectedPage, rows) in new[]
                 {
                     ("pageNumber=2", 2, 2), ("pageNumber=99", 2, 2), ("pageNumber=0", 1, 20), ("pageNumber=-4", 1, 20),
                     ("pageNumber=abc", 1, 20), ("pageNumber=", 1, 20), ("pageNumber=99999999999", 2, 2), ("pageNumber=-99999999999", 1, 20)
                 })
        {
            var paged = await Html(await client.GetAsync($"/Reports?search=H26-LIST&{query}"));
            Assert.Contains($"Trang {expectedPage} / 2", paged);
            Assert.Equal(rows, Rows(paged));
        }
        Assert.Equal(11, Rows(await Html(await client.GetAsync("/Reports?search=H26-LIST&format=xlsx"))));
        Assert.Equal(1, Rows(await Html(await client.GetAsync("/Reports?search=H26-LIST&type=Arr"))));
        Assert.Equal(1, Rows(await Html(await client.GetAsync($"/Reports?studyId={arr}"))));
        Assert.Equal(20, Rows(await Html(await client.GetAsync($"/Reports?runId={run}"))));
        var today = DateTime.UtcNow.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        Assert.Contains("22 phiên bản", await Html(await client.GetAsync($"/Reports?search=H26-LIST&fromDate={today}&toDate={today}")));
        Assert.Contains("Không có phiên bản phù hợp bộ lọc", await Html(await client.GetAsync("/Reports?search=H26-LIST&toDate=2000-01-01")));
        var invalid = await Html(await client.GetAsync("/Reports?search=H26-LIST&fromDate=2026-12-31&toDate=2026-12-01"));
        Assert.Contains("Từ ngày phải trước hoặc bằng Đến ngày.", invalid);
        Assert.Contains("Từ ngày không hợp lệ.", await Html(await client.GetAsync("/Reports?fromDate=31/12/2026")));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/Reports?type=xyz&format=doc&studyId=abc")).StatusCode);
    }

    private static int Rows(string html) => Regex.Matches(html, " data-report-id=\"").Count;

    // ---------- Khối "Báo cáo đã phát hành", trang xem trước (R1, R2), AC-20 ----------

    [Fact]
    public async Task PreviewDetailsResultsAndDashboard_ShowIssuedReports_AndPrintNotice()
    {
        var (study, run) = await GrrAsync(App, "H26-BLOCK");
        using var client = App.CreateClient();
        var preview = await Html(await client.GetAsync($"/Reports/grr/{study}/{run}"));
        Assert.Contains("Bản in từ trình duyệt không được lưu thành phiên bản. Để có hồ sơ, dùng Xuất PDF.", preview);
        Assert.Contains($"action=\"/Reports/grr/{study}/{run}?handler=Export\"", preview);
        Assert.Contains("name=\"__RequestVerificationToken\"", preview);
        Assert.Contains("name=\"format\" value=\"pdf\"", preview);
        Assert.Contains("name=\"format\" value=\"xlsx\"", preview);
        Assert.DoesNotContain("format=pdf", preview);
        Assert.DoesNotContain("format=xlsx", preview);
        Assert.Matches("<td>Mã báo cáo</td>\\s*<td>Bản xem trước, chưa phát hành</td>", preview);
        Assert.Contains("Chưa có phiên bản báo cáo nào được phát hành", await Html(await client.GetAsync($"/Studies/{study}")));

        var dashboardBefore = await GeneratedReportsAsync(client);
        for (var i = 0; i < 6; i++)
            using (var response = await Task026Http.ExportAsync(client, "grr", study, run, "pdf")) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(dashboardBefore + 6, await GeneratedReportsAsync(client));

        var details = await Html(await client.GetAsync($"/Studies/{study}"));
        Assert.Contains("Báo cáo đã phát hành", details);
        Assert.Equal(5, Regex.Matches(details, "<tr data-report-id=").Count);
        Assert.Contains("H26-BLOCK-BC006", details);
        Assert.DoesNotContain("H26-BLOCK-BC001", details);
        Assert.Contains($"href=\"/Reports?studyId={study}\"", details);
        Assert.Contains("Đã lập báo cáo", details);
        var results = await Html(await client.GetAsync($"/GRR/{study}/Results/{run}"));
        Assert.Equal(5, Regex.Matches(results, "<tr data-report-id=").Count);
        Assert.Contains($"href=\"/Reports?studyId={study}&amp;runId={run}\"", await client.GetStringAsync($"/GRR/{study}/Results/{run}"));
    }

    private static async Task<int> GeneratedReportsAsync(HttpClient client)
    {
        var html = await Html(await client.GetAsync("/Dashboard"));
        var match = Regex.Match(html, "<span>Báo cáo đã tạo</span><strong>(\\d+)</strong>");
        Assert.True(match.Success, "Không thấy thẻ Báo cáo đã tạo.");
        return int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
    }

    // ---------- §9 vượt kích thước, AC-16 qua HTTP ----------

    [Fact]
    public async Task FileOverMaxStoredBytes_IsNotIssued_AndTamperedFileReturns500()
    {
        await using var app = await WebAppProcess.StartAsync(["--Reports:MaxStoredFileBytes", "2000"]);
        var (study, run) = await GrrAsync(app, "H26-LIMIT");
        using var client = app.CreateClient();
        using (var response = await Task026Http.ExportAsync(client, "grr", study, run, "pdf"))
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
            var html = await Html(response);
            Assert.Contains("id=\"export-error\"", html);
            Assert.Contains("vượt giới hạn lưu trữ", html);
        }
        Assert.Equal((0, 0), await CountAsync(app, study));
        Assert.Contains("vượt giới hạn 2000 byte", await app.WaitForLogAsync("vượt giới hạn 2000 byte"));

        // Excel nhỏ hơn 2000 byte? Không: dùng ứng dụng mặc định cho phần hash bên dưới.
        await using var normal = await WebAppProcess.StartAsync();
        var (other, otherRun) = await GrrAsync(normal, "H26-TAMPER");
        using var normalClient = normal.CreateClient();
        using (var response = await Task026Http.ExportAsync(normalClient, "grr", other, otherRun, "xlsx")) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Guid id;
        await using (var db = normal.CreateDbContext()) id = await db.ReportRecords.Where(x => x.StudyId == other).Select(x => x.Id).SingleAsync();
        await using (var connection = new SqliteConnection($"Data Source={normal.DatabasePath};Pooling=False"))
        {
            await connection.OpenAsync();
            await Task026Data.ExecuteAsync(connection, "DROP TRIGGER \"TR_ReportRecordContents_NoUpdate\"");
            Assert.Equal(1, await Task026Data.ExecuteAsync(connection, $"UPDATE ReportRecordContents SET Content = X'504B0304' WHERE ReportRecordId = '{id.ToString().ToUpperInvariant()}'"));
        }
        using (var response = await normalClient.GetAsync($"/Reports/Versions/{id}/Download"))
        {
            Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
            Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
            Assert.Null(response.Content.Headers.ContentDisposition);
            var html = await Html(response);
            Assert.Contains("Tệp báo cáo đã lưu không khớp mã kiểm tra. Liên hệ quản trị.", html);
            Assert.Contains("lang=\"vi\"", html);
        }
        Assert.Matches("fail: MSA\\.Analyzer\\.Infrastructure\\.Services\\.ReportVersionService", normal.Log);
        Assert.Contains("không khớp mã kiểm tra", normal.Log);
    }
}
