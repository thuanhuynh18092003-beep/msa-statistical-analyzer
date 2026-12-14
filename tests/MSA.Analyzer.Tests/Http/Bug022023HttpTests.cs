using System.Net;
using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Core.ARR;
using MSA.Analyzer.Infrastructure.Services;

namespace MSA.Analyzer.Tests.Http;

/// <summary>
/// DEV-FIX-029A: BUG-022 (tải tệp AR&amp;R với Study ID sai/sai loại) và BUG-023 (trang báo cáo xem trước/PDF/Excel không tìm thấy
/// kết quả) trả 404 kèm trang "Không tìm thấy" tiếng Việt có bố cục, thống nhất với BUG-017. Giữ 400 cho <c>format</c> sai và giữ
/// 503 thiếu phông TrueType (đã nghiệm thu TASK-025).
/// </summary>
[Collection(WebAppCollection.Name)]
public sealed class Bug022023HttpTests(WebAppFixture fixture)
{
    private WebAppProcess App => fixture.App;
    private const string Xlsx = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    /// <summary>Trả mô tả lỗi nếu phản hồi không phải trang 404 HTML tiếng Việt có bố cục; null nếu đúng.</summary>
    internal static async Task<string?> Not404LayoutPageAsync(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url);
        var html = await Task029Http.Text(response);
        var type = response.Content.Headers.ContentType?.MediaType;
        if (response.StatusCode == HttpStatusCode.NotFound && type == "text/html" &&
            html.Contains("<title>Không tìm thấy - MSA Phân tích thống kê</title>", StringComparison.Ordinal) &&
            html.Contains("id=\"status-code-message\" data-status-code=\"404\"", StringComparison.Ordinal) &&
            html.Contains("Quay lại trang trước", StringComparison.Ordinal) &&
            html.Contains("Về trang tổng quan", StringComparison.Ordinal) &&
            html.Contains("lang=\"vi\"", StringComparison.Ordinal) &&
            !html.Contains("Không tìm thấy kết quả đã lưu cho nghiên cứu này.", StringComparison.Ordinal) &&
            !html.Contains("Không tìm thấy nghiên cứu AR&R.", StringComparison.Ordinal))
            return null;
        return $"{url}: HTTP {(int)response.StatusCode} {type} {html[..Math.Min(80, html.Length)]}";
    }

    private static async Task AssertAll404Async(HttpClient client, IReadOnlyCollection<string> urls)
    {
        var failures = new List<string>();
        foreach (var url in urls)
            if (await Not404LayoutPageAsync(client, url) is { } failure) failures.Add(failure);
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    private async Task<Guid> AnalyzeGrrAsync(Guid id)
    {
        await using var db = App.CreateDbContext();
        var service = new GrrWorksheetService(db);
        var (study, rows) = await service.LoadAsync(id);
        decimal[] values = [6.25m, 8.25m, 7.75m, 9.75m, 9.75m, 11.75m, 12.25m, 14.25m];
        await service.SaveAsync(id, study.ConcurrencyToken, rows.Select((r, i) => r with { Measurement = values[i] }).ToList());
        var ready = await service.GetReadinessAsync(id);
        return await service.AnalyzeAsync(id, ready.ConcurrencyToken, ready.DatasetVersion, default);
    }

    private async Task<Guid> AnalyzeArrAsync(Guid id)
    {
        await using var db = App.CreateDbContext();
        var worksheet = new ArrWorksheetService(db);
        var initial = (await worksheet.LoadAsync(id, 1, default)).Study;
        await worksheet.SaveAsync(id, 1, initial.ConcurrencyToken, new Dictionary<string, string[]>
        {
            ["reference.1"] = ["OK"], ["reference.2"] = ["NG"], ["assessment.1.1.1"] = ["OK"],
            ["assessment.1.2.1"] = ["OK"], ["assessment.2.1.1"] = ["NG"], ["assessment.2.2.1"] = ["NG"]
        }, default);
        var current = (await worksheet.LoadAsync(id, 1, default)).Study;
        return await new ArrAnalysisService(db, worksheet, new AttributeAgreementCalculator())
            .AnalyzeAsync(id, current.ConcurrencyToken, current.DatasetVersion, default);
    }

    /// <summary>
    /// BUG-022: <c>/ARR/{id}/Worksheet?handler=Download</c> với ID không tồn tại và ID của Study GR&amp;R, template true/false,
    /// format csv/xlsx (8 ca) → 404 trang HTML có bố cục. Đối chứng: ID AR&amp;R đúng → 200 đúng loại nội dung (4 ca); format sai → 400.
    /// </summary>
    [Fact]
    public async Task ArrDownload_WithMissingOrWrongTypeStudy_Returns404VietnameseLayoutPage()
    {
        var grr = await DevFix027bHttpTests.CreateGrrStudyAsync(App);
        var arr = await DevFix027bHttpTests.CreateArrStudyAsync(App);
        var urls = new List<string>();
        foreach (var id in new[] { Task029Http.Missing, grr })
            foreach (var template in new[] { "true", "false" })
                foreach (var format in new[] { "csv", "xlsx" })
                    urls.Add($"/ARR/{id}/Worksheet?handler=Download&format={format}&template={template}");
        Assert.Equal(8, urls.Count);

        using var client = App.CreateClient();
        await AssertAll404Async(client, urls);

        foreach (var template in new[] { "true", "false" })
        {
            using (var csv = await client.GetAsync($"/ARR/{arr}/Worksheet?handler=Download&format=csv&template={template}"))
            {
                Assert.Equal(HttpStatusCode.OK, csv.StatusCode);
                Assert.Equal("text/csv", csv.Content.Headers.ContentType?.MediaType);
            }
            using (var xlsx = await client.GetAsync($"/ARR/{arr}/Worksheet?handler=Download&format=xlsx&template={template}"))
            {
                Assert.Equal(HttpStatusCode.OK, xlsx.StatusCode);
                Assert.Equal(Xlsx, xlsx.Content.Headers.ContentType?.MediaType);
            }
        }
        foreach (var id in new[] { Task029Http.Missing, arr })
            Assert.Equal(HttpStatusCode.BadRequest,
                (await client.GetAsync($"/ARR/{id}/Worksheet?handler=Download&format=doc&template=false")).StatusCode);
    }

    /// <summary>
    /// BUG-023: <c>/Reports/{kind}/{studyId}/{resultId}</c> (xem trước, <c>format=pdf</c>, <c>format=xlsx</c>) với Study chưa có kết quả,
    /// ID sai, kind sai và kind không khớp run → 404 trang HTML có bố cục. Đối chứng: run đúng → 200 (trang, Excel, PDF); format sai → 400.
    /// </summary>
    [Fact]
    public async Task ReportPreviewAndExports_WithoutMatchingResult_Return404VietnameseLayoutPage()
    {
        var grrNoRun = await DevFix027bHttpTests.CreateGrrStudyAsync(App);
        var arrNoRun = await DevFix027bHttpTests.CreateArrStudyAsync(App);
        var grr = await DevFix027bHttpTests.CreateGrrStudyAsync(App);
        var grrRun = await AnalyzeGrrAsync(grr);
        var arr = await DevFix027bHttpTests.CreateArrStudyAsync(App);
        var arrRun = await AnalyzeArrAsync(arr);
        var missing = Task029Http.Missing;

        var paths = new[]
        {
            $"/Reports/grr/{grrNoRun}/{missing}",   // Study GR&R chưa có kết quả
            $"/Reports/arr/{arrNoRun}/{missing}",   // Study AR&R chưa có kết quả
            $"/Reports/grr/{missing}/{missing}",    // ID sai
            $"/Reports/arr/{missing}/{missing}",
            $"/Reports/grr/{grr}/{missing}",        // run sai của Study có kết quả
            $"/Reports/grr/{grr}/{arrRun}",         // run của Study khác
            $"/Reports/xyz/{grr}/{grrRun}",         // kind sai
            $"/Reports/arr/{grr}/{grrRun}",         // kind không khớp run
            $"/Reports/grr/{arr}/{arrRun}"
        };
        var urls = paths.SelectMany(p => new[] { p, p + "?format=pdf", p + "?format=xlsx" }).ToList();
        Assert.Equal(27, urls.Count);

        using var client = App.CreateClient();
        await AssertAll404Async(client, urls);
        Assert.DoesNotContain("Không tìm thấy kết quả đã lưu cho nghiên cứu này.", App.Log);

        // Đối chứng: run đúng vẫn 200 (trang xem trước, Excel, PDF); format sai vẫn 400.
        foreach (var (kind, id, run) in new[] { ("grr", grr, grrRun), ("arr", arr, arrRun) })
        {
            using (var page = await client.GetAsync($"/Reports/{kind}/{id}/{run}"))
            {
                Assert.Equal(HttpStatusCode.OK, page.StatusCode);
                Assert.Equal("text/html", page.Content.Headers.ContentType?.MediaType);
                Assert.DoesNotContain("data-status-code=\"404\"", await page.Content.ReadAsStringAsync());
            }
            // TASK-026 R1: xuất là POST (handler Export); GET ?format= cũ chuyển 303 về trang xem trước, không trả tệp.
            using (var xlsx = await Task026.Task026Http.ExportAsync(client, kind, id, run, "xlsx"))
            {
                Assert.Equal(HttpStatusCode.OK, xlsx.StatusCode);
                Assert.Equal(Xlsx, xlsx.Content.Headers.ContentType?.MediaType);
            }
            using (var pdf = await Task026.Task026Http.ExportAsync(client, kind, id, run, "pdf"))
            {
                Assert.Equal(HttpStatusCode.OK, pdf.StatusCode);
                Assert.Equal("application/pdf", pdf.Content.Headers.ContentType?.MediaType);
            }
            foreach (var format in new[] { "pdf", "xlsx" })
            {
                using var old = await client.GetAsync($"/Reports/{kind}/{id}/{run}?format={format}");
                Assert.Equal(HttpStatusCode.SeeOther, old.StatusCode);
                Assert.Equal($"/Reports/{kind}/{id}/{run}", old.Headers.Location?.OriginalString);
            }
            Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"/Reports/{kind}/{id}/{run}?format=doc")).StatusCode);
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"/Reports/grr/{missing}/{missing}?format=doc")).StatusCode);
    }

    /// <summary>
    /// Hồi quy TASK-025 (E2E-FNT-01): thiếu phông TrueType thì PDF của run đúng vẫn trả 503 kèm thông điệp chữ thô như đã nghiệm thu;
    /// run không tồn tại vẫn 404 trang HTML (kiểm tìm kết quả trước khi kiểm phông).
    /// </summary>
    [Fact]
    public async Task ReportPdf_WithoutTrueTypeFont_Keeps503_AndMissingRunIs404Page()
    {
        var font = Path.Combine(Path.GetTempPath(), "msa-devfix029a-khong-co-phong-" + Guid.NewGuid().ToString("N") + ".ttf");
        Assert.False(File.Exists(font));
        await using var app = await WebAppProcess.StartAsync(["--Reports:FontPath", font]);
        Guid id, runId;
        await using (var db = app.CreateDbContext())
        {
            id = await DevFix027bHttpTests.CreateGrrStudyAsync(app);
            var service = new GrrWorksheetService(db);
            var (study, rows) = await service.LoadAsync(id);
            decimal[] values = [6.25m, 8.25m, 7.75m, 9.75m, 9.75m, 11.75m, 12.25m, 14.25m];
            await service.SaveAsync(id, study.ConcurrencyToken, rows.Select((r, i) => r with { Measurement = values[i] }).ToList());
            var ready = await service.GetReadinessAsync(id);
            runId = await service.AnalyzeAsync(id, ready.ConcurrencyToken, ready.DatasetVersion, default);
            Assert.Equal(1, await db.GrrAnalysisRuns.CountAsync(x => x.StudyId == id));
        }
        using var client = app.CreateClient();
        // TASK-026 R1: xuất PDF là POST; thiếu phông vẫn 503 chữ thô, không tạo phiên bản.
        using (var pdf = await Task026.Task026Http.ExportAsync(client, "grr", id, runId, "pdf"))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, pdf.StatusCode);
            Assert.Equal("text/plain", pdf.Content.Headers.ContentType?.MediaType);
            Assert.Equal("Chưa có phông TrueType để xuất PDF. Liên hệ quản trị hoặc dùng In trên trang xem trước.",
                await pdf.Content.ReadAsStringAsync());
        }
        Assert.Equal((0, 0), await Task026.Task026Http.CountAsync(app));
        // Excel không cần phông: vẫn phát hành được khi thiếu phông.
        using (var xlsx = await Task026.Task026Http.ExportAsync(client, "grr", id, runId, "xlsx"))
            Assert.Equal(HttpStatusCode.OK, xlsx.StatusCode);
        Assert.Equal((1, 1), await Task026.Task026Http.CountAsync(app));
        Assert.Null(await Not404LayoutPageAsync(client, $"/Reports/grr/{id}/{Task029Http.Missing}?format=pdf"));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/Reports/grr/{id}/{runId}")).StatusCode);
    }
}
