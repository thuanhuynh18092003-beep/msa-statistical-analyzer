using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Tests.Task030;

namespace MSA.Analyzer.Tests.Http;

/// <summary>
/// TASK-030 (SPEC-GRR-LIMITS v1.0): kiểm trên ứng dụng chạy thật (Kestrel, Production, SQLite cô lập).
/// POST thẳng (bỏ qua kiểm tra phía trình duyệt, có antiforgery hợp lệ), Study cũ ngoài giới hạn, thời gian GET Worksheet.
/// </summary>
[Collection(Task030WebAppCollection.Name)]
public sealed partial class Task030HttpTests(WebAppFixture fixture, ITestOutputHelper output)
{
    private WebAppProcess App => fixture.App;

    private static async Task<string> Text(HttpResponseMessage response) =>
        WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

    private static Dictionary<string, string> StudyForm(string antiforgery, string type, string parts, string appraisers, string trials,
        string processCode = "T030")
    {
        var grr = type == "Grr";
        return new()
        {
            ["__RequestVerificationToken"] = antiforgery,
            ["Input.ModelCode"] = "TASK-030", ["Input.ProcessCode"] = processCode, ["Input.ProcessName"] = "Giới hạn cấu hình",
            ["Input.Type"] = type, ["Input.Description"] = "",
            ["Input.NumberOfParts"] = parts, ["Input.NumberOfAppraisers"] = appraisers, ["Input.NumberOfTrials"] = trials,
            ["Input.MeasurementUnit"] = grr ? "mm" : "",
            ["Input.AnalysisMethod"] = grr ? AnalysisMethodCatalog.BalancedCrossedAnova : AnalysisMethodCatalog.AttributeAgreement,
            ["Input.LowerSpecificationLimit"] = "", ["Input.UpperSpecificationLimit"] = ""
        };
    }

    private async Task<(int Studies, int Configurations)> CountAsync()
    {
        await using var db = App.CreateDbContext();
        return (await db.AnalysisStudies.CountAsync(), await db.StudyConfigurations.CountAsync());
    }

    private async Task<string> SnapshotAsync()
    {
        await using var db = App.CreateDbContext();
        return await LegacyStudies.SnapshotAsync(db);
    }

    private async Task<HttpResponseMessage> PostCreateAsync(HttpClient client, string type, string parts, string appraisers, string trials)
    {
        var antiforgery = WebAppProcess.Antiforgery(await client.GetStringAsync("/Studies/Create"));
        return await client.PostAsync("/Studies/Create", new FormUrlEncodedContent(StudyForm(antiforgery, type, parts, appraisers, trials)));
    }

    // ---------- Tạo Study: POST bỏ qua trình duyệt (AC-02, AC-03, B31) ----------

    [Theory]
    [InlineData("1", "3", "3", "Số lượng chi tiết của nghiên cứu GR&R phải từ 2 đến 500.")]             // B02
    [InlineData("10", "1", "3", "Số người đánh giá của nghiên cứu GR&R phải từ 2 đến 100.")]            // B03
    [InlineData("10", "3", "1", "Số lần thử của nghiên cứu GR&R phải từ 2 đến 20.")]                    // B04
    [InlineData("109", "23", "4", "Tổng số dòng đo = 109 × 23 × 4 = 10.028 vượt giới hạn 10.000 dòng")] // B11/B31
    [InlineData("115", "29", "3", "= 10.005 vượt giới hạn 10.000 dòng")]                                 // B12
    [InlineData("500", "10", "3", "= 15.000 vượt giới hạn 10.000 dòng")]                                 // B13
    [InlineData("500", "100", "20", "= 1.000.000 vượt giới hạn 10.000 dòng")]                            // B14
    [InlineData("501", "2", "2", "Số lượng chi tiết của nghiên cứu GR&R phải từ 2 đến 500.")]           // B15
    [InlineData("2", "101", "2", "Số người đánh giá của nghiên cứu GR&R phải từ 2 đến 100.")]           // B16
    [InlineData("2", "2", "21", "Số lần thử của nghiên cứu GR&R phải từ 2 đến 20.")]                    // B17
    [InlineData("100", "100", "1", "Số lần thử của nghiên cứu GR&R phải từ 2 đến 20.")]                 // B19
    [InlineData("2147483647", "3", "3", "Số lượng chi tiết của nghiên cứu GR&R phải từ 2 đến 500.")]   // B18
    [InlineData("0", "3", "3", "Số lượng chi tiết của nghiên cứu GR&R phải từ 2 đến 500.")]            // B18
    [InlineData("-7", "3", "3", "Số lượng chi tiết của nghiên cứu GR&R phải từ 2 đến 500.")]           // B18
    public async Task CreateGrr_DirectPostOutsideLimits_Returns200WithMessage_AndStoresNothing(string parts, string appraisers, string trials, string message)
    {
        var before = await CountAsync();
        using var client = App.CreateClient();
        using var response = await PostCreateAsync(client, "Grr", parts, appraisers, trials);
        var html = await Text(response);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        // Thông điệp phải nằm trong nội dung phần tử (lỗi hiển thị), không chỉ trong thuộc tính data-* của gợi ý phía trình duyệt.
        Assert.Matches(">[^<>]*" + Regex.Escape(message), html);
        // Không hiện lỗi [Range] chung (1–500/1–100/1–20) cho GR&R; chuỗi này chỉ còn trong thuộc tính data-val-range của jQuery.
        foreach (var range in new[] { StudySaveRequest.PartsRangeMessage, StudySaveRequest.AppraisersRangeMessage, StudySaveRequest.TrialsRangeMessage })
            Assert.DoesNotContain(">" + range + "<", html);
        Assert.Contains("lang=\"vi\"", html);
        Assert.Equal(before, await CountAsync());
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("2.5")]
    [InlineData("1e3")]
    [InlineData("99999999999")]
    public async Task CreateGrr_NonIntegerDimension_IsRejectedWithoutServerError(string parts)
    {
        // B18: rỗng, chữ, số thập phân, số mũ, vượt int → 200 kèm lỗi, không 500, không tràn số, không ghi.
        var before = await CountAsync();
        using var client = App.CreateClient();
        using var response = await PostCreateAsync(client, "Grr", parts, "3", "3");
        var html = await Text(response);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("field-validation-error", html);
        Assert.Equal(before, await CountAsync());
    }

    [Theory]
    [InlineData("Grr", "500", "10", "2")]   // B06
    [InlineData("Grr", "50", "100", "2")]   // B07
    [InlineData("Grr", "25", "20", "20")]   // B08
    [InlineData("Grr", "2", "2", "2")]      // B01
    [InlineData("Arr", "500", "100", "20")] // B20 (AR&R không đổi)
    [InlineData("Arr", "30", "1", "1")]     // B21
    public async Task CreateStudy_InsideLimits_RedirectsToDetails(string type, string parts, string appraisers, string trials)
    {
        var before = await CountAsync();
        using var client = App.CreateClient();
        using var response = await PostCreateAsync(client, type, parts, appraisers, trials);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Matches("^/Studies/[0-9a-f-]{36}$", response.Headers.Location!.OriginalString);
        Assert.Equal((before.Studies + 1, before.Configurations + 1), await CountAsync());
        if (type == "Grr" && parts == "2")
        {
            // Q4: cảnh báo không chặn cho thiết kế nhỏ hơn mức khuyến nghị.
            var details = await Text(await client.GetAsync(response.Headers.Location));
            Assert.Contains(GrrConfigurationLimits.BelowRecommendedMessage, details);
        }
    }

    [Fact]
    public async Task CreateForm_RendersClientHintWithServerLimits()
    {
        // LIM-014: giá trị giới hạn phía trình duyệt lấy từ cùng hằng số máy chủ.
        using var client = App.CreateClient();
        var html = await client.GetStringAsync("/Studies/Create?type=Grr");
        Assert.Contains("id=\"grr-limits-hint\"", html);
        Assert.Contains("data-max-total=\"10000\"", html);
        Assert.Contains("data-min-parts=\"2\" data-max-parts=\"500\"", html);
        Assert.Contains("data-min-trials=\"2\" data-max-trials=\"20\"", html);
        // TASK-036 (ADR-005): script của form ở /js/pages/study-form.js mà trang nạp.
        Assert.Contains("form.addEventListener('submit'", await MSA.Analyzer.Tests.Task036.InlineCodeScanner.PageScriptAsync(client, html, "study-form"));
    }

    // ---------- Sửa Study (AC-04, B22, LIM-025) ----------

    private async Task<(string Antiforgery, string Token)> EditTokensAsync(HttpClient client, Guid id)
    {
        var html = await client.GetStringAsync($"/Studies/{id}/Edit");
        var token = Regex.Match(html, "name=\"ConcurrencyToken\"[^>]*value=\"([0-9a-f-]{36})\"|value=\"([0-9a-f-]{36})\"[^>]*name=\"ConcurrencyToken\"");
        return (WebAppProcess.Antiforgery(html), token.Groups[1].Success ? token.Groups[1].Value : token.Groups[2].Value);
    }

    [Fact]
    public async Task EditArrToGrr_OutsideLimits_IsRejected_AndNothingChanges()
    {
        Guid id;
        await using (var db = App.CreateDbContext())
            id = await new StudyService(db).CreateAsync(LegacyStudies.ArrRequest("HTTP-B22", 500, 100, 20));
        using var client = App.CreateClient();
        var (antiforgery, token) = await EditTokensAsync(client, id);
        var before = await SnapshotAsync();
        var form = StudyForm(antiforgery, "Grr", "500", "100", "20");
        form["Id"] = id.ToString();
        form["ConcurrencyToken"] = token;
        using var response = await client.PostAsync($"/Studies/{id}/Edit", new FormUrlEncodedContent(form));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Tổng số dòng đo = 500 × 100 × 20 = 1.000.000 vượt giới hạn 10.000 dòng", await Text(response));
        Assert.Equal(before, await SnapshotAsync());
    }

    [Fact]
    public async Task EditLegacyStudy_ShowsWarning_AllowsOtherFields_ButNotNewOutOfLimitConfiguration()
    {
        Guid id;
        await using (var db = App.CreateDbContext())
            id = await LegacyStudies.CreateAsync(db, 109, 23, 4, withMeasurements: true, code: "HTTP-B26");
        using var client = App.CreateClient();
        var page = await Text(await client.GetAsync($"/Studies/{id}/Edit"));
        Assert.Contains("id=\"limits-warning\"", page);
        Assert.Contains(GrrConfigurationLimits.LegacyMessage(109, 23, 4), page);
        Assert.Contains("data-stored-type=\"Grr\" data-stored-parts=\"109\" data-stored-appraisers=\"23\" data-stored-trials=\"4\"", page);

        // Đổi chiều sang cấu hình khác vẫn ngoài giới hạn → từ chối, không ghi.
        var (antiforgery, token) = await EditTokensAsync(client, id);
        var before = await SnapshotAsync();
        var form = StudyForm(antiforgery, "Grr", "109", "23", "5");
        form["Id"] = id.ToString();
        form["ConcurrencyToken"] = token;
        using (var rejected = await client.PostAsync($"/Studies/{id}/Edit", new FormUrlEncodedContent(form)))
        {
            Assert.Equal(HttpStatusCode.OK, rejected.StatusCode);
            Assert.Contains("= 12.535 vượt giới hạn 10.000 dòng", await Text(rejected));
        }
        Assert.Equal(before, await SnapshotAsync());

        // B26: giữ nguyên loại/a/b/r, sửa mô tả → chấp nhận; số đo và DatasetVersion giữ nguyên.
        form = StudyForm(antiforgery, "Grr", "109", "23", "4");
        form["Id"] = id.ToString();
        form["ConcurrencyToken"] = token;
        form["Input.Description"] = "Sửa mô tả của Study cũ";
        using (var accepted = await client.PostAsync($"/Studies/{id}/Edit", new FormUrlEncodedContent(form)))
            Assert.Equal(HttpStatusCode.Redirect, accepted.StatusCode);
        await using (var db = App.CreateDbContext())
        {
            var study = await db.AnalysisStudies.AsNoTracking().Include(x => x.Configuration).SingleAsync(x => x.Id == id);
            Assert.Equal("Sửa mô tả của Study cũ", study.Description);
            Assert.Equal((109, 23, 4), (study.Configuration.NumberOfParts, study.Configuration.NumberOfAppraisers, study.Configuration.NumberOfTrials));
            Assert.Equal(2, study.DatasetVersion);
            Assert.Equal(8, await db.GrrObservations.CountAsync(x => x.StudyId == id));
        }
    }

    // ---------- Nhân bản và danh sách (AC-05, LIM-026, LIM-027) ----------

    [Fact]
    public async Task DuplicateLegacyStudy_IsRejectedWithMessage_AndListShowsLabel()
    {
        Guid id;
        await using (var db = App.CreateDbContext())
            id = await LegacyStudies.CreateAsync(db, 500, 20, 10, code: "HTTP-B29");
        using var client = App.CreateClient();
        var list = await client.GetStringAsync("/Studies?Search=HTTP-B29");
        Assert.Contains("Ngoài giới hạn cấu hình", WebUtility.HtmlDecode(list));
        var before = await SnapshotAsync();
        using var response = await client.PostAsync("/Studies?handler=Duplicate", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = WebAppProcess.Antiforgery(list), ["id"] = id.ToString()
        }));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var after = await Text(await client.GetAsync(response.Headers.Location));
        Assert.Contains(GrrConfigurationLimits.DuplicateMessage(500, 20, 10), after);
        Assert.Equal(before, await SnapshotAsync());
    }

    // ---------- Worksheet của Study cũ (AC-08, AC-09, LIM-022..LIM-024) ----------

    [Fact]
    public Task LegacyWorksheet_100000Rows_OpensWithoutGrid_AndDoesNotWrite() => LegacyWorksheet100000RowsAsync(measure: false, "HTTP-B25");

    /// <summary>DEV-FIX-076 r2 (BUG-080): ngưỡng AC-09 (≤ 1 s) của cùng kịch bản, không nới — nhóm <see cref="Hosting.TestCategories.Performance"/>, không chạy ở lượt dưới tải.</summary>
    [Trait(Hosting.TestCategories.Name, Hosting.TestCategories.Performance)]
    [Fact]
    public Task LegacyWorksheet_100000Rows_OpensWithinOneSecond() => LegacyWorksheet100000RowsAsync(measure: true, "HTTP-B25-P");

    private async Task LegacyWorksheet100000RowsAsync(bool measure, string code)
    {
        // B25/AC-09: Study cũ 500×20×10 (100.000 dòng): 200, E-LIM-LEGACY, không có lưới, ≤ 1 s.
        Guid id;
        await using (var db = App.CreateDbContext())
            id = await LegacyStudies.CreateAsync(db, 500, 20, 10, withMeasurements: true, code: code);
        using var client = App.CreateClient();
        (await client.GetAsync("/Studies")).Dispose(); // làm nóng ứng dụng
        var before = await SnapshotAsync();
        var watch = Stopwatch.StartNew();
        using var response = await client.GetAsync($"/GRR/{id}/Worksheet");
        var raw = await response.Content.ReadAsStringAsync();
        watch.Stop();
        output.WriteLine($"GET Worksheet Study cũ 500×20×10: {watch.ElapsedMilliseconds} ms, {raw.Length:N0} ký tự HTML");
        var html = WebUtility.HtmlDecode(raw);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(GrrConfigurationLimits.LegacyMessage(500, 20, 10), html);
        Assert.Contains("Dự kiến: <strong>100.000</strong>", html);
        Assert.Contains("id=\"saved-count\">8<", html);
        Assert.Contains($"href=\"/Studies/{id}/Edit\"", html);
        Assert.DoesNotContain("Measurements[", html);
        Assert.DoesNotContain("tổ hợp hợp lệ", html);
        foreach (var form in new[] { "worksheet-form", "analyze-form", "import-form" }) Assert.DoesNotContain($"id=\"{form}\"", html);
        Assert.DoesNotContain("handler=Export", html);
        Assert.DoesNotContain("handler=Template", html);
        if (measure) Assert.True(watch.ElapsedMilliseconds <= 1000, $"GET Worksheet Study cũ mất {watch.ElapsedMilliseconds} ms (> 1 s)");
        Assert.True(raw.Length < 100_000, $"HTML {raw.Length} ký tự");
        Assert.Equal(before, await SnapshotAsync());
    }

    [Fact]
    public async Task LegacyWorksheet_10028Cells_EveryWriteAndDownloadIsRejected_AndNothingIsWritten()
    {
        // Khoảng 10.001–10.029 ô (QC-RETEST-027B §7.5), B28 ở mức HTTP: Lưu/Kiểm tra/Phân tích/Xem trước/Xác nhận → 200 + E-LIM-LEGACY;
        // Xuất CSV/XLSX, Tải mẫu → 409 + E-LIM-LEGACY (LIM-024, Q6). Không ghi gì, không tạo run.
        Guid id;
        await using (var db = App.CreateDbContext())
            id = await LegacyStudies.CreateAsync(db, 109, 23, 4, withMeasurements: true, code: "HTTP-10028");
        var legacy = GrrConfigurationLimits.LegacyMessage(109, 23, 4);
        using var client = App.CreateClient();
        var page = await client.GetStringAsync($"/GRR/{id}/Worksheet");
        // trang Study cũ không có form ghi nào (TASK-034: trừ form Đăng xuất trên thanh trên cùng của bố cục)
        Assert.DoesNotContain("<form", System.Text.RegularExpressions.Regex.Replace(page, "<form[^>]*id=\"logout-form-topbar\"[^>]*>.*?</form>", "",
            System.Text.RegularExpressions.RegexOptions.Singleline));
        var antiforgery = WebAppProcess.Antiforgery(await client.GetStringAsync("/Studies/Create"));
        string token, version;
        await using (var db = App.CreateDbContext())
        {
            var study = await db.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == id);
            (token, version) = (study.ConcurrencyToken.ToString(), study.DatasetVersion.ToString());
        }
        var before = await SnapshotAsync();

        var save = new List<KeyValuePair<string, string>> { new("__RequestVerificationToken", antiforgery), new("WorksheetMarker", "complete"), new("Token", token) };
        for (var i = 0; i < 10_028; i++) save.Add(new($"Measurements[{i}]", "1.5"));
        var posts = new (string Handler, HttpContent Content)[]
        {
            ("Save", new FormUrlEncodedContent(save)),
            ("Validate", new FormUrlEncodedContent(save)),
            ("Analyze", new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = antiforgery, ["Token"] = token, ["DatasetVersion"] = version })),
            ("Confirm", new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = antiforgery, ["Token"] = token, ["importKey"] = Guid.NewGuid().ToString("N"), ["replaceExisting"] = "true" })),
            ("Preview", Csv(antiforgery, token))
        };
        foreach (var (handler, content) in posts)
        {
            using var response = await client.PostAsync($"/GRR/{id}/Worksheet?handler={handler}", content);
            var html = await Text(response);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{handler}: HTTP {(int)response.StatusCode}");
            Assert.Contains("Thao tác bị từ chối — ngoài giới hạn cấu hình", html);
            Assert.Contains(legacy, html);
            Assert.DoesNotContain("Measurements[", html);
        }
        foreach (var url in new[] { "handler=Export&format=csv", "handler=Export&format=xlsx", "handler=Template" })
        {
            using var response = await client.GetAsync($"/GRR/{id}/Worksheet?{url}");
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.StartsWith("text/html", response.Content.Headers.ContentType!.ToString());
            Assert.Null(response.Content.Headers.ContentDisposition);
            Assert.Contains(legacy, await Text(response));
        }
        Assert.Equal(before, await SnapshotAsync());
        await using (var db = App.CreateDbContext()) Assert.Equal(0, await db.GrrAnalysisRuns.CountAsync(x => x.StudyId == id));
    }

    private static string Snippet(string text, int at) => text.Substring(Math.Max(0, at - 120), Math.Min(240, text.Length - Math.Max(0, at - 120)));

    private static MultipartFormDataContent Csv(string antiforgery, string token)
    {
        var content = new MultipartFormDataContent
        {
            { new StringContent(antiforgery), "__RequestVerificationToken" },
            { new StringContent(token), "Token" }
        };
        content.Add(new ByteArrayContent(Encoding.UTF8.GetBytes("Part,Operator,Trial,Measurement\nP01,OP01,1,1.5\n")), "ImportFile", "tep.csv");
        return content;
    }

    [Fact]
    public async Task LegacyStudy_OldRun_ResultsHistoryAndReportsAreUnchanged()
    {
        // B30/AC-08/LIM-021: run cũ hiển thị như trước; PDF/XLSX của run cũ trùng byte (trừ trường thời điểm tạo tệp).
        Guid id, runId;
        await using (var db = App.CreateDbContext())
        {
            id = await LegacyStudies.CreateAsync(db, 2, 2, 2, withMeasurements: true, code: "HTTP-B30");
            var study = await db.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == id);
            runId = await new GrrWorksheetService(db).AnalyzeAsync(id, study.ConcurrencyToken, study.DatasetVersion, default);
        }
        using var client = App.CreateClient();
        var urls = new[] { $"/GRR/{id}/Results/{runId}", $"/GRR/{id}/History", $"/Reports/grr/{id}/{runId}" };
        async Task<List<string>> CaptureAsync()
        {
            var captured = new List<string>();
            foreach (var url in urls)
            {
                using var response = await client.GetAsync(url);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                var html = Regex.Replace(await response.Content.ReadAsStringAsync(), "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"[^\"]+\"", "");
                // TASK-026: khối "Báo cáo đã phát hành" thay đổi theo số lần xuất của chính test này; không thuộc phạm vi so sánh.
                captured.Add(Regex.Replace(html, "<section class=\"panel detail-panel mt-4\" id=\"issued-reports\">.*?</section>", "", RegexOptions.Singleline));
            }
            // TASK-026 R1: xuất là POST và mỗi lần xuất là một phiên bản mới (mã báo cáo, phiên bản, thời điểm xuất in trong tệp).
            // So nội dung: mọi ô Excel (giá trị + định dạng số) và mọi dòng chữ PDF, trừ 3 dòng định danh phát hành.
            using (var xlsx = await Task026.Task026Http.ExportAsync(client, "grr", id, runId, "xlsx"))
            {
                Assert.Equal(HttpStatusCode.OK, xlsx.StatusCode);
                using var workbook = new ClosedXML.Excel.XLWorkbook(new MemoryStream(await xlsx.Content.ReadAsByteArrayAsync()));
                foreach (var sheet in workbook.Worksheets)
                foreach (var row in sheet.RowsUsed())
                {
                    if (row.Cell(1).GetString() is "Mã báo cáo" or "Phiên bản báo cáo" or "Thời điểm xuất (UTC)") continue;
                    captured.Add(sheet.Name + "!" + row.RowNumber() + ": " + string.Join(" | ",
                        row.CellsUsed().Select(c => $"{c.Address.ColumnLetter}={c.DataType}:{c.Value}:{c.Style.NumberFormat.Format}")));
                }
            }
            using (var pdf = await Task026.Task026Http.ExportAsync(client, "grr", id, runId, "pdf"))
            {
                captured.Add(((int)pdf.StatusCode).ToString());
                var code = pdf.Content.Headers.ContentDisposition?.FileName?.Trim('"').Replace(".pdf", "", StringComparison.Ordinal);
                Assert.Matches("^HTTP-B30-BC\\d{3}$", code);
                var pages = Reporting.PdfLayoutInspector.Read(await pdf.Content.ReadAsByteArrayAsync());
                captured.Add(pages.Count.ToString());
                foreach (var page in pages)
                {
                    var lines = page.Lines.Select(l => l.Text.Replace(" ", "", StringComparison.Ordinal)).ToList();
                    var at = page.Number == 1 ? lines.FindIndex(l => l.Contains(code!, StringComparison.Ordinal)) : -1;
                    if (page.Number == 1) Assert.True(at >= 0, "Không thấy dòng Mã báo cáo trong PDF.");
                    for (var i = 0; i < lines.Count; i++)
                        if (at < 0 || i < at || i > at + 2) captured.Add($"PDF {page.Number}.{i}: {lines[i]}");
                }
            }
            return captured;
        }
        var before = await CaptureAsync();
        await using (var db = App.CreateDbContext()) await LegacyStudies.SetConfigurationAsync(db, id, 500, 20, 10);
        var after = await CaptureAsync();
        Assert.Equal(before.Count, after.Count);
        for (var i = 0; i < before.Count; i++)
        {
            if (before[i] == after[i]) continue;
            var at = Enumerable.Range(0, Math.Min(before[i].Length, after[i].Length)).FirstOrDefault(k => before[i][k] != after[i][k]);
            Assert.Fail($"Phần {i} khác nhau tại ký tự {at}:\n{Snippet(before[i], at)}\n---\n{Snippet(after[i], at)}");
        }
        var worksheet = await Text(await client.GetAsync($"/GRR/{id}/Worksheet"));
        Assert.Contains($"href=\"/GRR/{id}/Results\"", worksheet);
        Assert.Contains($"href=\"/GRR/{id}/History\"", worksheet);
    }

    // ---------- Hiệu năng GET Worksheet ở cấu hình tối đa (AC-10, N2 ≤ 3 s) ----------

    /// <summary>DEV-FIX-076 (BUG-080): ngưỡng N2 là yêu cầu hiệu năng (không nới) — nhóm <see cref="Hosting.TestCategories.Performance"/>, không chạy ở lượt dưới tải.</summary>
    [Trait(Hosting.TestCategories.Name, Hosting.TestCategories.Performance)]
    [Theory]
    [InlineData(500, 10, 2)]  // B06
    [InlineData(50, 100, 2)]  // B07
    [InlineData(25, 20, 20)]  // B08
    [InlineData(100, 10, 10)] // B09 (PERF-01)
    public async Task Worksheet_AtMaximumConfiguration_GetWithinThreeSeconds(int parts, int appraisers, int trials)
    {
        Guid id;
        await using (var db = App.CreateDbContext())
            id = await new StudyService(db).CreateAsync(LegacyStudies.GrrRequest($"PERF-{parts}-{appraisers}-{trials}", parts, appraisers, trials));
        using var client = App.CreateClient();
        (await client.GetAsync($"/GRR/{id}/Worksheet")).Dispose(); // làm nóng
        var times = new List<long>();
        string html = "";
        for (var i = 0; i < 3; i++)
        {
            var watch = Stopwatch.StartNew();
            using var response = await client.GetAsync($"/GRR/{id}/Worksheet");
            html = await response.Content.ReadAsStringAsync();
            watch.Stop();
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            times.Add(watch.ElapsedMilliseconds);
        }
        times.Sort();
        output.WriteLine($"GET Worksheet {parts}×{appraisers}×{trials}: {string.Join(" / ", times)} ms (trung vị {times[1]} ms), {html.Length:N0} ký tự");
        Assert.Equal(parts * appraisers * trials, Regex.Count(html, "name=\"Measurements\\["));
        Assert.True(times[1] <= 3000, $"Trung vị {times[1]} ms > 3 s (N2)");
    }
}

/// <summary>
/// Tiến trình ứng dụng riêng cho TASK-030: các ca từ chối ở Create/Edit/Index ghi log cảnh báo kèm StudyOperationException
/// (hành vi sẵn có), không được lẫn vào log của tiến trình dùng chung mà test BUG-017/BUG-015 kiểm "không có StudyOperationException".
/// </summary>
[CollectionDefinition(Name)]
public sealed class Task030WebAppCollection : ICollectionFixture<WebAppFixture>
{
    public const string Name = "Ứng dụng web chạy thật (TASK-030)";
}
