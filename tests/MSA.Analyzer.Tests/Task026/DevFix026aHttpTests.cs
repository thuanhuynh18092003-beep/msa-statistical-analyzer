using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Tests.Http;

namespace MSA.Analyzer.Tests.Task026;

/// <summary>
/// DEV-FIX-026A trên ứng dụng chạy thật (Kestrel, Production, SQLite cô lập):
/// BUG-027 (POST tới Tải lại không hiện cảnh báo toàn vẹn giả), BUG-028 (POST không khớp handler không gây 500),
/// BUG-029 (GET xem trước không sinh Warning Antiforgery, vẫn no-store) và test cho mutant còn sống của QC-TASK-026:
/// M132 (CSDL bận → 503), M133 (mã báo cáo trùng → 409, không ghi), M139 (khối báo cáo trên Results lọc theo run).
/// </summary>
[Collection(Task026Collection.Name)]
public sealed class DevFix026aHttpTests(WebAppFixture fixture)
{
    private WebAppProcess App => fixture.App;

    private static async Task<string> Html(HttpResponseMessage response) => WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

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

    private static async Task<(int Records, int Contents)> CountAsync(WebAppProcess app, Guid studyId)
    {
        await using var db = app.CreateDbContext();
        return (await db.ReportRecords.CountAsync(x => x.StudyId == studyId),
            await db.ReportRecordContents.CountAsync(c => db.ReportRecords.Any(r => r.Id == c.ReportRecordId && r.StudyId == studyId)));
    }

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, string url, string token, params (string Key, string Value)[] fields) =>
        client.PostAsync(url, new FormUrlEncodedContent(
            fields.Select(f => new KeyValuePair<string, string>(f.Key, f.Value)).Append(new("__RequestVerificationToken", token))));

    /// <summary>
    /// Phần log của ứng dụng từ <paramref name="mark"/> tới dòng log của một lần phát hành làm mốc. Log console được ghi qua một
    /// hàng đợi duy nhất theo thứ tự, nên khi dòng mốc đã có thì mọi dòng log của các yêu cầu trước đó cũng đã có.
    /// </summary>
    internal static async Task<string> LogUntilSentinelAsync(WebAppProcess app, HttpClient client, int mark, string sentinelCode)
    {
        var (study, run) = await GrrAsync(app, sentinelCode);
        using (var response = await Task026Http.ExportAsync(client, "grr", study, run, "xlsx"))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var expected = $"{sentinelCode}-BC001";
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            var log = app.Log;
            var index = log.IndexOf(expected, mark, StringComparison.Ordinal);
            if (index >= 0) return log[mark..index];
            Assert.True(DateTime.UtcNow < deadline, $"Không thấy dòng log mốc {expected}.");
            await Task.Delay(50);
        }
    }

    internal static void AssertStatusPage(string html, int code, string title)
    {
        Assert.Contains($"id=\"status-code-message\" data-status-code=\"{code}\"", html);
        Assert.Contains($"<title>{title} - MSA Phân tích thống kê</title>", html);
        Assert.Contains("lang=\"vi\"", html);
        Assert.Contains("class=\"sidebar ", html);
        Assert.Contains("Về trang tổng quan", html);
    }

    // ---------- BUG-027 ----------

    [Fact]
    public async Task Bug027_PostToDownload_Returns405VietnamesePage_WithoutIntegrityWarning_ForValidLegacyAndMissingIds()
    {
        var (study, run) = await GrrAsync(App, "F26A-DL");
        using var client = App.CreateClient();
        var token = await Task026Http.AntiforgeryAsync(client);
        byte[] issued;
        using (var response = await Task026Http.ExportAsync(client, "grr", study, run, "pdf", token))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            issued = await response.Content.ReadAsByteArrayAsync();
        }
        Guid valid;
        await using (var db = App.CreateDbContext()) valid = await db.ReportRecords.Where(x => x.StudyId == study).Select(x => x.Id).SingleAsync();
        var legacy = Guid.NewGuid();
        await using (var db = App.CreateDbContext())
            await db.ExecuteSqlRawInWriteTransactionAsync("INSERT INTO \"ReportRecords\" (\"Id\", \"StudyId\", \"AnalysisResultVersion\", \"ReportVersion\", \"GeneratedAtUtc\") VALUES ({0}, {1}, 1, 99, {2})",
                legacy, study, new DateTime(2026, 11, 20, 1, 2, 3, DateTimeKind.Utc));
        var before = await CountAsync(App, study);
        var mark = App.Log.Length;

        foreach (var id in new[] { valid, legacy, Task029Http.Missing })
        foreach (var query in new[] { "", "?handler=Download", "?handler=Xyz" })
        {
            using var response = await PostAsync(client, $"/Reports/Versions/{id}/Download{query}", token);
            Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
            Assert.Equal(new[] { "GET", "HEAD" }, response.Content.Headers.Allow);
            Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
            Assert.Null(response.Content.Headers.ContentDisposition);
            var html = await Html(response);
            AssertStatusPage(html, 405, "Phương thức không được hỗ trợ");
            Assert.DoesNotContain("không khớp mã kiểm tra", html);
            Assert.DoesNotContain("report-integrity-error", html);
        }
        // Thiếu antiforgery: vẫn 400 như mọi POST khác (antiforgery kiểm trước).
        using (var noToken = await client.PostAsync($"/Reports/Versions/{valid}/Download", new FormUrlEncodedContent([])))
        {
            Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);
            Assert.DoesNotContain("không khớp mã kiểm tra", await Html(noToken));
        }
        // GET (AC-03, AC-18) không đổi: bản hợp lệ trả đúng byte, dòng cũ và Id không tồn tại 404.
        using (var get = await client.GetAsync($"/Reports/Versions/{valid}/Download"))
        {
            Assert.Equal(HttpStatusCode.OK, get.StatusCode);
            Assert.Equal(issued, await get.Content.ReadAsByteArrayAsync());
        }
        foreach (var id in new[] { legacy, Task029Http.Missing })
            Assert.Null(await Bug022023HttpTests.Not404LayoutPageAsync(client, $"/Reports/Versions/{id}/Download"));
        Assert.Equal(before, await CountAsync(App, study));

        var log = await LogUntilSentinelAsync(App, client, mark, "F26A-DL-MOC");
        Assert.DoesNotContain("fail:", log);
        Assert.DoesNotContain("không khớp mã kiểm tra", log);
    }

    // ---------- BUG-028 ----------

    [Fact]
    public async Task Bug028_PostWithoutOrUnknownHandler_PreviewReturns404_ReportsReturns405_Never500()
    {
        var (grr, grrRun) = await GrrAsync(App, "F26A-NH-G");
        var (arr, arrRun) = await ArrAsync(App, "F26A-NH-A");
        using var client = App.CreateClient();
        var token = await Task026Http.AntiforgeryAsync(client);
        var mark = App.Log.Length;
        var missing = Task029Http.Missing;

        foreach (var (kind, study, run) in new[] { ("grr", grr, grrRun), ("arr", arr, arrRun) })
        foreach (var url in new[]
                 {
                     $"/Reports/{kind}/{study}/{run}", $"/Reports/{kind}/{study}/{run}?handler=Exportx", $"/Reports/{kind}/{study}/{run}?handler=",
                     $"/Reports/{kind}/{study}/{run}?handler=Export2&pageNumber=2", $"/Reports/xyz/{study}/{missing}?handler=Exportx",
                     $"/Reports/{kind}/{study}/{missing}"
                 })
        {
            using var response = await PostAsync(client, url, token, ("format", "pdf"), ("pageNumber", "1"));
            Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{url}: {(int)response.StatusCode}");
            Assert.Null(response.Content.Headers.ContentDisposition);
            AssertStatusPage(await Html(response), 404, "Không tìm thấy");
        }
        foreach (var url in new[] { "/Reports", "/Reports?handler=Xyz", "/Reports?handler=Export", "/Reports?search=F26A&pageNumber=2" })
        {
            using var response = await PostAsync(client, url, token, ("format", "pdf"));
            Assert.True(response.StatusCode == HttpStatusCode.MethodNotAllowed, $"{url}: {(int)response.StatusCode}");
            Assert.Equal(new[] { "GET", "HEAD" }, response.Content.Headers.Allow);
            AssertStatusPage(await Html(response), 405, "Phương thức không được hỗ trợ");
        }
        Assert.Equal((0, 0), await CountAsync(App, grr));
        Assert.Equal((0, 0), await CountAsync(App, arr));

        // Handler hợp lệ (không phân biệt hoa thường) vẫn phát hành như trước; GET xem trước vẫn 200.
        using (var lower = await PostAsync(client, $"/Reports/grr/{grr}/{grrRun}?handler=export", token, ("format", "xlsx"), ("pageNumber", "1")))
        {
            Assert.Equal(HttpStatusCode.OK, lower.StatusCode);
            Assert.Equal(Task026Http.Xlsx, lower.Content.Headers.ContentType?.MediaType);
        }
        Assert.Equal((1, 1), await CountAsync(App, grr));
        foreach (var url in new[] { $"/Reports/grr/{grr}/{grrRun}", $"/Reports/arr/{arr}/{arrRun}?handler=Xyz", "/Reports?handler=Xyz" })
            using (var get = await client.GetAsync(url)) Assert.True(get.StatusCode == HttpStatusCode.OK, $"{url}: {(int)get.StatusCode}");

        var log = await LogUntilSentinelAsync(App, client, mark, "F26A-NH-MOC");
        Assert.DoesNotContain("fail:", log);
        Assert.DoesNotContain("NullReferenceException", log);
    }

    // ---------- BUG-029 ----------

    [Fact]
    public async Task Bug029_PreviewGet_LogsNoWarning_AndResponseIsStillNotCacheable()
    {
        var (grr, grrRun) = await GrrAsync(App, "F26A-WARN-G");
        var (arr, arrRun) = await ArrAsync(App, "F26A-WARN-A");
        using var client = App.CreateClient();
        // DEV-FIX-076 (BUG-079): HttpsRedirectionMiddleware ghi một lần mỗi tiến trình "warn: … Failed to determine the https port" ở request đầu
        // tiên (tiến trình test chỉ nghe HTTP). Khi test này chạy đầu tiên (chạy riêng), cảnh báo đó rơi sau mốc và test FAIL dù BUG-029 đã sửa.
        // Làm nóng: một request qua cùng pipeline và chờ dòng log mốc của nó (log console theo thứ tự), rồi mới lấy mốc — vẫn khẳng định không có
        // "warn:" nào do các GET xem trước sinh ra.
        await LogUntilSentinelAsync(App, client, App.Log.Length, "F26A-WARN-PRE");
        var mark = App.Log.Length;
        for (var i = 0; i < 3; i++)
        foreach (var url in new[] { $"/Reports/grr/{grr}/{grrRun}", $"/Reports/arr/{arr}/{arrRun}", $"/Reports/grr/{grr}/{grrRun}?pageNumber=2" })
        {
            using var response = await client.GetAsync(url);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore, url);
            Assert.True(response.Headers.CacheControl?.NoCache, url);
            Assert.Contains("no-cache", response.Headers.Pragma.Select(p => p.Name));
            // Trang vẫn có form Xuất có antiforgery (nguyên nhân của Warning trước khi sửa).
            Assert.Contains("name=\"__RequestVerificationToken\"", await Html(response));
        }
        // Trang xem trước dựng lại sau khi xuất không thành công (vượt kích thước…) dùng cùng header: kiểm qua mã trùng (409) ở test khác.
        var log = await LogUntilSentinelAsync(App, client, mark, "F26A-WARN-MOC");
        Assert.DoesNotContain("DefaultAntiforgery", log);
        Assert.DoesNotContain("have been overridden", log);
        Assert.DoesNotContain("warn:", log);
    }

    // ---------- BUG-030 ----------

    /// <summary>
    /// BUG-030: bố cục thật được đo trên Edge (1280–1920 px, ảnh chụp trong hồ sơ DEV-FIX-026A); test này giữ các quy tắc CSS
    /// làm nên bố cục đó (tiêu đề xuống dòng, khoảng đệm 6 px, cột Người tạo hẹp, cột Thao tác dính mép phải) để không bị mất khi sửa CSS.
    /// DEV-FIX-027C (BUG-034): đọc đúng tệp <c>site.css</c> mà trang <c>/Reports</c> tham chiếu và ứng dụng phục vụ (trước đây đọc từ mã
    /// nguồn vì ứng dụng trong test trả tệp tĩnh rỗng).
    /// </summary>
    [Fact]
    public async Task Bug030_ReportsTableCss_WrapsHeaders_AndKeepsActionColumnStickyToTheRight()
    {
        using var client = App.CreateClient();
        var page = await Html(await client.GetAsync("/Reports"));
        var link = Regex.Match(page, "<link rel=\"stylesheet\" href=\"(/css/site[^\"]*)\"");
        Assert.True(link.Success, "Trang /Reports không tham chiếu /css/site*.css.");
        using var served = await client.GetAsync(link.Groups[1].Value);
        Assert.Equal(HttpStatusCode.OK, served.StatusCode);
        Assert.Equal("text/css", served.Content.Headers.ContentType?.MediaType);
        var css = Regex.Replace(await served.Content.ReadAsStringAsync(), @"\s+", " ");
        string Rule(string selector)
        {
            var match = Regex.Match(css, Regex.Escape(selector) + @" \{([^}]*)\}");
            Assert.True(match.Success, "Không thấy quy tắc CSS " + selector);
            return match.Groups[1].Value;
        }
        Assert.Contains("padding: 9px 6px;", Rule("#report-versions thead th, #report-versions tbody td"));
        Assert.Contains("white-space: normal;", Rule("#report-versions thead th"));
        Assert.Contains("min-width: 6.5rem;", Rule("#report-versions td:nth-child(8)"));
        var sticky = Rule("#report-versions thead th:last-child, #report-versions tbody td:last-child");
        Assert.Contains("position: sticky;", sticky);
        Assert.Contains("right: 0;", sticky);
        Assert.Contains("inset 0 0 0 9999px var(--bs-table-bg)", sticky);
        Assert.Contains("opacity: .7;", Rule("#report-versions tr.archived-row > td:not(:last-child)"));
    }

    // ---------- M133: mã báo cáo trùng → 409, không ghi ----------

    [Fact]
    public async Task ReportCodeAlreadyUsedByAnotherStudy_Returns409PreviewWithMessage_AndWritesNothing()
    {
        var (first, firstRun) = await GrrAsync(App, "F26A-DUP");
        using var client = App.CreateClient();
        var token = await Task026Http.AntiforgeryAsync(client);
        using (var response = await Task026Http.ExportAsync(client, "grr", first, firstRun, "pdf", token))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        // Study đầu đổi mã, Study mới dùng lại mã cũ: lần xuất đầu của Study mới trùng mã F26A-DUP-BC001.
        await using (var db = App.CreateDbContext())
            Assert.Equal(1, await db.ExecuteSqlRawInWriteTransactionAsync("UPDATE \"AnalysisStudies\" SET \"Code\" = 'F26A-DUP-CU' WHERE \"Id\" = {0}", first));
        var (second, secondRun) = await GrrAsync(App, "F26A-DUP");
        var statusBefore = await StudyStatusAsync(second);

        foreach (var format in new[] { "pdf", "xlsx" })
        {
            using var response = await Task026Http.ExportAsync(client, "grr", second, secondRun, format, token);
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
            Assert.Null(response.Content.Headers.ContentDisposition);
            Assert.True(response.Headers.CacheControl?.NoStore);
            var html = await Html(response);
            Assert.Contains("id=\"export-error\"", html);
            Assert.Contains("Mã báo cáo F26A-DUP-BC001 đã được dùng cho một nghiên cứu khác", html);
        }
        Assert.Equal((0, 0), await CountAsync(App, second));
        Assert.Equal((1, 1), await CountAsync(App, first));
        Assert.Equal(statusBefore, await StudyStatusAsync(second));
    }

    private async Task<MSA.Analyzer.Core.Studies.StudyStatus> StudyStatusAsync(Guid id)
    {
        await using var db = App.CreateDbContext();
        return await db.AnalysisStudies.Where(x => x.Id == id).Select(x => x.Status).SingleAsync();
    }

    // ---------- M139: khối "Báo cáo đã phát hành" trên trang Results lọc theo run ----------

    [Fact]
    public async Task ResultsPageIssuedReportsBlock_ShowsOnlyReportsOfTheViewedRun()
    {
        Guid study, oldRun, newRun;
        await using (var db = App.CreateDbContext())
        {
            (study, oldRun) = await Task026Data.GrrWithRunAsync(db, "F26A-RUN");
            newRun = await Task026Data.AnalyzeGrrAsync(db, study, 6.5m);
        }
        using var client = App.CreateClient();
        var token = await Task026Http.AntiforgeryAsync(client);
        // Hai bản từ run cũ (lịch sử), một bản từ run mới.
        foreach (var (run, format) in new[] { (oldRun, "pdf"), (oldRun, "xlsx"), (newRun, "pdf") })
            using (var response = await Task026Http.ExportAsync(client, "grr", study, run, format, token))
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var oldPage = await Html(await client.GetAsync($"/GRR/{study}/Results/{oldRun}"));
        Assert.Equal(2, Regex.Matches(oldPage, "<tr data-report-id=").Count);
        Assert.Contains("F26A-RUN-BC001", oldPage);
        Assert.Contains("F26A-RUN-BC002", oldPage);
        Assert.DoesNotContain("F26A-RUN-BC003", oldPage);

        var newPage = await Html(await client.GetAsync($"/GRR/{study}/Results/{newRun}"));
        Assert.Single(Regex.Matches(newPage, "<tr data-report-id="));
        Assert.Contains("F26A-RUN-BC003", newPage);
        Assert.DoesNotContain("F26A-RUN-BC001", newPage);

        // Run chưa có bản nào: khối rỗng dù Study đã có 3 bản.
        Guid thirdRun;
        await using (var db = App.CreateDbContext()) thirdRun = await Task026Data.AnalyzeGrrAsync(db, study, 6.75m);
        var thirdPage = await Html(await client.GetAsync($"/GRR/{study}/Results/{thirdRun}"));
        Assert.Contains("id=\"issued-reports-empty\"", thirdPage);
        Assert.Empty(Regex.Matches(thirdPage, "<tr data-report-id="));
        // Trang Study (Details) vẫn hiện mọi bản của Study.
        Assert.Equal(3, Regex.Matches(await Html(await client.GetAsync($"/Studies/{study}")), "<tr data-report-id=").Count);
    }

    // ---------- M132: CSDL bận → 503, không ghi ----------

    [Fact]
    public async Task DatabaseBusyWhileIssuing_Returns503PreviewWithBusyMessage_WritesNothing_ThenSucceedsAfterLockReleased()
    {
        await using var database = await Task026Database.CreateAsync();
        // Thời gian chờ khóa 2 giây (mặc định 30 giây) để test ngắn; hành vi giống hệt, chỉ khác thời gian chờ.
        await using var app = await WebAppProcess.StartAsync(connectionString: $"Data Source={database.FilePath};Default Timeout=2");
        Guid study, run;
        await using (var db = database.Context()) (study, run) = await Task026Data.GrrWithRunAsync(db, "F26A-BUSY");
        using var client = app.CreateClient();
        var token = await Task026Http.AntiforgeryAsync(client);

        await using (var holder = new SqliteConnection($"Data Source={database.FilePath};Pooling=False"))
        {
            await holder.OpenAsync();
            // Tiến trình khác giữ khóa ghi suốt lần xuất.
            await Task026Data.ExecuteAsync(holder, "BEGIN IMMEDIATE");
            using (var response = await Task026Http.ExportAsync(client, "grr", study, run, "xlsx", token))
            {
                Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
                Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
                Assert.Null(response.Content.Headers.ContentDisposition);
                var html = await Html(response);
                Assert.Contains("id=\"export-error\"", html);
                Assert.Contains(ReportVersionService.BusyMessage, html);
            }
            await Task026Data.ExecuteAsync(holder, "ROLLBACK");
        }
        await using (var db = database.Context())
        {
            Assert.Equal(0, await db.ReportRecords.CountAsync());
            Assert.Equal(0, await db.ReportRecordContents.CountAsync());
        }
        Assert.Contains("CSDL bận khi phát hành báo cáo", await app.WaitForLogAsync("CSDL bận khi phát hành báo cáo"));
        Assert.DoesNotContain("fail:", app.Log);

        using (var response = await Task026Http.ExportAsync(client, "grr", study, run, "xlsx", token))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await using (var db = database.Context()) Assert.Equal(1, await db.ReportRecords.CountAsync());
    }
}
