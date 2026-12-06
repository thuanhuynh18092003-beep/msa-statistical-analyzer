using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Core.ARR;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Web.Hosting;
using MSA.Analyzer.Web.Pages.GRR;
using MSA.Analyzer.Web.ViewModels;

namespace MSA.Analyzer.Tests.Http;

/// <summary>Kiểm thử HTTP trên ứng dụng chạy thật cho các mục của DEV-FIX-027A.</summary>
[Collection(WebAppCollection.Name)]
public sealed partial class HttpHardeningTests(WebAppFixture fixture)
{
    private WebAppProcess App => fixture.App;

    private async Task<Guid> CreateGrrStudyAsync(int parts, int operators, int trials)
    {
        await using var db = App.CreateDbContext();
        return await new StudyService(db).CreateAsync(new StudySaveRequest
        {
            ModelCode = "HTTP", ProcessCode = $"G{parts}x{operators}x{trials}", ProcessName = "Kiểm thử HTTP",
            Type = StudyType.Grr, NumberOfParts = parts, NumberOfAppraisers = operators, NumberOfTrials = trials,
            MeasurementUnit = "mm", AnalysisMethod = AnalysisMethodCatalog.BalancedCrossedAnova,
            LowerSpecificationLimit = 0, UpperSpecificationLimit = 16
        });
    }

    private async Task<Guid> CreateArrStudyAsync()
    {
        await using var db = App.CreateDbContext();
        return await new StudyService(db).CreateAsync(new StudySaveRequest
        {
            ModelCode = "HTTP", ProcessCode = "ARR", ProcessName = "Kiểm thử HTTP AR&R", Type = StudyType.Arr,
            AnalysisMethod = AnalysisMethodCatalog.AttributeAgreement, NumberOfParts = 2, NumberOfAppraisers = 2, NumberOfTrials = 1
        });
    }

    // ---------- SP-03 / SP-10: header bảo mật, không có Server, AllowedHosts ----------

    [Theory]
    [InlineData("/Studies")]
    [InlineData("/Dashboard")]
    [InlineData("/css/site.css")]
    [InlineData("/GRR/00000000-0000-0000-0000-000000000001/Worksheet")]
    public async Task SecurityHeaders_ArePresent_AndServerHeaderIsRemoved(string path)
    {
        using var client = App.CreateClient();
        using var response = await client.GetAsync(path);
        var csp = Assert.Single(response.Headers.GetValues("Content-Security-Policy"));
        Assert.Equal(SecurityHeaders.ContentSecurityPolicy, csp);
        Assert.Contains("frame-ancestors 'none'", csp);
        Assert.Contains("object-src 'none'", csp);
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("DENY", Assert.Single(response.Headers.GetValues("X-Frame-Options")));
        Assert.Equal("same-origin", Assert.Single(response.Headers.GetValues("Referrer-Policy")));
        Assert.False(response.Headers.Contains("Server"), "Không được phát header Server.");
    }

    [Fact]
    public async Task UnknownHost_IsRejectedInProduction()
    {
        using var client = App.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/Studies");
        request.Headers.Host = "evil.example";
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var local = new HttpRequestMessage(HttpMethod.Get, "/Studies");
        local.Headers.Host = "localhost";
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(local)).StatusCode);
    }

    // ---------- SP-11: TRACE và phương thức lạ ----------

    [Theory]
    [InlineData("TRACE")]
    [InlineData("PUT")]
    [InlineData("DELETE")]
    [InlineData("OPTIONS")]
    public async Task UnsupportedMethods_Return405_NotServerError(string method)
    {
        using var client = App.CreateClient();
        using var response = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), "/Studies"));
        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
        Assert.Contains("GET", response.Content.Headers.Allow);
        Assert.Contains("không được hỗ trợ", await response.Content.ReadAsStringAsync());
        Assert.DoesNotContain("NullReferenceException", App.Log);
    }

    // ---------- BUG-010 / SP-11: tải tệp GR&R với ID sai hoặc sai loại ----------

    [Fact]
    public async Task GrrDownloads_WithMissingOrWrongTypeStudy_Return404_AndInvalidFormat400()
    {
        var grr = await CreateGrrStudyAsync(2, 2, 2);
        var arr = await CreateArrStudyAsync();
        using var client = App.CreateClient();
        foreach (var id in new[] { Guid.Parse("00000000-0000-0000-0000-000000000001"), arr })
        foreach (var query in new[] { "handler=Export&format=csv", "handler=Export&format=xlsx", "handler=Template" })
        {
            using var response = await client.GetAsync($"/GRR/{id}/Worksheet?{query}");
            Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{id} {query}: {(int)response.StatusCode}");
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"/GRR/{grr}/Worksheet?handler=Export&format=doc")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"/GRR/{grr}/Worksheet?handler=Export")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/GRR/{grr}/Worksheet?handler=Export&format=csv")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/GRR/{grr}/Worksheet?handler=Template")).StatusCode);
        Assert.DoesNotContain("StudyOperationException", App.Log);
    }

    // ---------- SP-01: lưu Worksheet GR&R lớn ----------

    private static async Task<(string Html, string Antiforgery, string Token)> OpenWorksheetAsync(HttpClient client, Guid id)
    {
        var html = await client.GetStringAsync($"/GRR/{id}/Worksheet");
        return (html, WebAppProcess.Antiforgery(html), WebAppProcess.StudyToken(html));
    }

    private static List<KeyValuePair<string, string>> SaveForm(string antiforgery, string token, int cells, int extraFields = 0)
    {
        var form = new List<KeyValuePair<string, string>>(cells + extraFields + 3)
        {
            new("__RequestVerificationToken", antiforgery), new("WorksheetMarker", "complete"), new("Token", token)
        };
        for (var i = 0; i < cells; i++) form.Add(new($"Measurements[{i}]", (10 + i % 97 / 10m + i / 1000m).ToString(System.Globalization.CultureInfo.InvariantCulture)));
        for (var i = 0; i < extraFields; i++) form.Add(new($"Extra{i}", "x"));
        return form;
    }

    [Theory]
    [InlineData(34, 10, 3)]   // 1.020 ô
    [InlineData(35, 10, 3)]   // 1.050 ô (trước đây HTTP 400 trang trắng)
    [InlineData(100, 10, 10)] // 10.000 ô (giới hạn cấu hình/nhập tệp)
    public async Task GrrWorksheetSave_UpToTenThousandCells_IsStored(int parts, int operators, int trials)
    {
        var cells = parts * operators * trials;
        var id = await CreateGrrStudyAsync(parts, operators, trials);
        using var client = App.CreateClient();
        var (_, antiforgery, token) = await OpenWorksheetAsync(client, id);
        using var response = await client.PostAsync($"/GRR/{id}/Worksheet?handler=Save", new FormUrlEncodedContent(SaveForm(antiforgery, token, cells)));
        Assert.True(response.StatusCode == HttpStatusCode.Redirect, $"HTTP {(int)response.StatusCode}\n{App.Log[Math.Max(0, App.Log.Length - 4000)..]}");
        await using var db = App.CreateDbContext();
        Assert.Equal(cells,await db.GrrObservations.CountAsync(x => x.StudyId == id));
        var study = await db.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == id);
        Assert.Equal(StudyStatus.DataReady, study.Status);
        Assert.False(study.AnalysisOutdated);
    }

    [Fact]
    public async Task GrrWorksheetSave_OverFieldLimit_ShowsVietnameseMessage_AndStoresNothing()
    {
        var id = await CreateGrrStudyAsync(100, 10, 10);
        using var client = App.CreateClient();
        var (_, antiforgery, token) = await OpenWorksheetAsync(client, id);
        var form = SaveForm(antiforgery, token, 10_000, extraFields: WorksheetModel.MaxFormFields);
        using var response = await client.PostAsync($"/GRR/{id}/Worksheet?handler=Save", new FormUrlEncodedContent(form));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var html = await Text(response);
        Assert.Contains("Biểu mẫu vượt giới hạn số ô dữ liệu", html);
        Assert.Contains("nhiều hơn 10.000 ô", html);
        Assert.Contains("Dữ liệu chưa được lưu", html);
        Assert.Contains("lang=\"vi\"", html);
        await using var db = App.CreateDbContext();
        Assert.Equal(0, await db.GrrObservations.CountAsync(x => x.StudyId == id));
    }

    [Fact]
    public async Task ExpiredAntiforgery_ShowsVietnamesePage_InsteadOfBlank400()
    {
        var id = await CreateGrrStudyAsync(2, 2, 2);
        using var client = App.CreateClient();
        var (_, _, token) = await OpenWorksheetAsync(client, id);
        using var response = await client.PostAsync($"/GRR/{id}/Worksheet?handler=Save", new FormUrlEncodedContent(
            [new("__RequestVerificationToken", "sai"), new("WorksheetMarker", "complete"), new("Token", token)]));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Phiên làm việc đã hết hạn hoặc biểu mẫu không hợp lệ", await Text(response));
    }

    [Fact]
    public async Task GrrWorksheet_RendersClientSideLimitGuard()
    {
        var id = await CreateGrrStudyAsync(2, 2, 2);
        using var client = App.CreateClient();
        var (html, _, _) = await OpenWorksheetAsync(client, id);
        Assert.Contains($"data-max-fields=\"{WorksheetModel.MaxFormFields}\"", html);
        Assert.Contains($"data-max-bytes=\"{GrrFileService.MaxBytes}\"", html);
    }

    // ---------- SP-13: tệp vượt giới hạn ----------

    private static async Task<string> Text(HttpResponseMessage response) =>
        WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

    private static MultipartFormDataContent Upload(string antiforgery, string token, string field, string fileName, int bytes)
    {
        var content = new MultipartFormDataContent
        {
            { new StringContent(antiforgery), "__RequestVerificationToken" },
            { new StringContent(token), "Token" }
        };
        var data = new byte[bytes];
        Array.Fill(data, (byte)'1');
        content.Add(new ByteArrayContent(data), field, fileName);
        return content;
    }

    [Theory]
    [InlineData(2_000_001)]      // vừa quá 2 MB
    [InlineData(6 * 1024 * 1024)] // trên 5 MiB (trước đây 400 trang trắng ở AR&R)
    public async Task GrrImport_FileOverTwoMegabytes_IsRejectedOnPageInVietnamese(int bytes)
    {
        var id = await CreateGrrStudyAsync(2, 2, 2);
        using var client = App.CreateClient();
        var (_, antiforgery, token) = await OpenWorksheetAsync(client, id);
        using var response = await client.PostAsync($"/GRR/{id}/Worksheet?handler=Preview",
            Upload(antiforgery, token, "ImportFile", "lon.csv", bytes));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Chọn tệp CSV/XLSX không rỗng và tối đa 2 MB.", await Text(response));
    }

    [Fact]
    public async Task ArrImport_FileOverFiveMebibytes_IsRejectedOnPageInVietnamese()
    {
        var id = await CreateArrStudyAsync();
        using var client = App.CreateClient();
        var html = await client.GetStringAsync($"/ARR/{id}/Import");
        Assert.Contains($"data-max-bytes=\"{ArrFileService.MaximumBytes}\"", html);
        using var response = await client.PostAsync($"/ARR/{id}/Import?handler=Preview",
            Upload(WebAppProcess.Antiforgery(html), WebAppProcess.StudyToken(html), "Upload", "lon.csv", 6 * 1024 * 1024));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Tệp vượt quá giới hạn 5 MiB.", await Text(response));
    }

    [Theory]
    [InlineData("GRR")]
    [InlineData("ARR")]
    public async Task Upload_OverRequestLimit_Returns413VietnamesePage(string kind)
    {
        var id = kind == "GRR" ? await CreateGrrStudyAsync(2, 2, 2) : await CreateArrStudyAsync();
        var path = kind == "GRR" ? $"/GRR/{id}/Worksheet?handler=Preview" : $"/ARR/{id}/Import?handler=Preview";
        // DEV-FIX-027B: thân khai báo lớn hơn trần đọc bỏ (UploadLimits.MaxDrainBytes) nên máy chủ trả 413 ngay, không chờ thân
        // (thân trong khoảng 8 MiB..trần được đọc bỏ hết rồi mới trả 413: xem DevFix027bHttpTests.Upload_NineMebibytes_*).
        // Gửi header rồi chỉ gửi phần đầu, đọc phản hồi trước khi máy chủ đóng kết nối.
        using var tcp = new System.Net.Sockets.TcpClient();
        await tcp.ConnectAsync(App.BaseAddress.Host, App.BaseAddress.Port);
        await using var stream = tcp.GetStream();
        var head = $"POST {path} HTTP/1.1\r\nHost: {App.BaseAddress.Authority}\r\n" +
            "Content-Type: multipart/form-data; boundary=msa\r\n" +
            $"Content-Length: {UploadLimits.MaxDrainBytes + 1}\r\nConnection: close\r\n\r\n" +
            "--msa\r\nContent-Disposition: form-data; name=\"Upload\"; filename=\"lon.csv\"\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head));
        await stream.WriteAsync(new byte[16 * 1024]);
        var buffer = new MemoryStream();
        var chunk = new byte[8192];
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            int read;
            while ((read = await stream.ReadAsync(chunk, timeout.Token)) > 0) buffer.Write(chunk, 0, read);
        }
        catch (IOException) when (buffer.Length > 0) { }
        var text = WebUtility.HtmlDecode(Encoding.UTF8.GetString(buffer.ToArray()));
        Assert.StartsWith("HTTP/1.1 413", text);
        Assert.Contains("vượt giới hạn dung lượng", text);
        Assert.Contains("tối đa 8 MiB", text);
    }

    // ---------- BUG-011 và BUG-012 trên trang ----------

    private static async Task<string> GetText(HttpClient client, string url) => WebUtility.HtmlDecode(await client.GetStringAsync(url));

    private static readonly decimal[] Benchmark = [6.25m, 8.25m, 7.75m, 9.75m, 9.75m, 11.75m, 12.25m, 14.25m];

    [GeneratedRegex(@"\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}Z")]
    private static partial Regex Iso();

    [Fact]
    public async Task AfterGrrAnalysis_DetailsDashboardResultsHistoryAndPreview_ShowCurrentStateAndVietnameseTime()
    {
        var id = await CreateGrrStudyAsync(2, 2, 2);
        Guid runId;
        DateTime executed;
        await using (var db = App.CreateDbContext())
        {
            var service = new GrrWorksheetService(db);
            var (study, rows) = await service.LoadAsync(id);
            await service.SaveAsync(id, study.ConcurrencyToken, rows.Select((r, i) => r with { Measurement = Benchmark[i] }).ToList());
            var ready = await service.GetReadinessAsync(id);
            runId = await service.AnalyzeAsync(id, ready.ConcurrencyToken, ready.DatasetVersion, default);
            executed = (await db.GrrAnalysisRuns.AsNoTracking().SingleAsync(x => x.Id == runId)).ExecutedAtUtc;
        }
        using var client = App.CreateClient();
        var details = await GetText(client, $"/Studies/{id}");
        Assert.DoesNotContain("lỗi thời", details);
        Assert.Contains("analyzed\">Đã phân tích</span>", details);
        var dashboard = await GetText(client, "/Dashboard");
        Assert.Matches(new Regex(@"<span>Đã phân tích</span><strong>[1-9]\d*</strong>"), dashboard);

        var results = await GetText(client, $"/GRR/{id}/Results/{runId}");
        Assert.Contains(DisplayFormat.UtcTimestampWithZone(executed), results);
        Assert.DoesNotMatch(Iso(), results);
        var history = await GetText(client, $"/GRR/{id}/History");
        Assert.Contains(DisplayFormat.UtcTimestamp(executed), history);
        var preview = await GetText(client, $"/Reports/grr/{id}/{runId}");
        Assert.Contains(DisplayFormat.UtcTimestamp(executed), preview);
        Assert.DoesNotMatch(Iso(), preview);
    }

    [Fact]
    public async Task AfterArrAnalysis_ResultsAndPreview_UseVietnameseTime()
    {
        var id = await CreateArrStudyAsync();
        Guid runId;
        DateTime executed;
        await using (var db = App.CreateDbContext())
        {
            var worksheet = new ArrWorksheetService(db);
            var initial = (await worksheet.LoadAsync(id, 1, default)).Study;
            await worksheet.SaveAsync(id, 1, initial.ConcurrencyToken, new Dictionary<string, string[]>
            {
                ["reference.1"] = ["OK"], ["reference.2"] = ["NG"], ["assessment.1.1.1"] = ["OK"],
                ["assessment.1.2.1"] = ["OK"], ["assessment.2.1.1"] = ["NG"], ["assessment.2.2.1"] = ["NG"]
            }, default);
            var current = (await worksheet.LoadAsync(id, 1, default)).Study;
            runId = await new ArrAnalysisService(db, worksheet, new AttributeAgreementCalculator())
                .AnalyzeAsync(id, current.ConcurrencyToken, current.DatasetVersion, default);
            executed = (await db.ArrAnalysisRuns.AsNoTracking().SingleAsync(x => x.Id == runId)).ExecutedAtUtc;
        }
        using var client = App.CreateClient();
        var results = await GetText(client, $"/ARR/{id}/Results/{runId}");
        Assert.Contains(DisplayFormat.UtcTimestampWithZone(executed), results);
        var preview = await GetText(client, $"/Reports/arr/{id}/{runId}");
        Assert.Contains(DisplayFormat.UtcTimestamp(executed), preview);
        Assert.DoesNotMatch(Iso(), preview);
        Assert.DoesNotContain("lỗi thời", await GetText(client, $"/Studies/{id}"));
    }
}
