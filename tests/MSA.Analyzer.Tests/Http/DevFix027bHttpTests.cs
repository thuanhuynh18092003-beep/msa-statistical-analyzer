using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Web.Hosting;
using MSA.Analyzer.Web.Pages.GRR;

namespace MSA.Analyzer.Tests.Http;

/// <summary>Kiểm thử HTTP trên ứng dụng chạy thật (Kestrel, Production) cho DEV-FIX-027B.</summary>
[Collection(WebAppCollection.Name)]
public sealed partial class DevFix027bHttpTests(WebAppFixture fixture)
{
    private WebAppProcess App => fixture.App;
    private static readonly Guid Missing = Guid.Parse("00000000-0000-0000-0000-0000000000b2");

    internal static async Task<Guid> CreateGrrStudyAsync(WebAppProcess app, int parts = 2, int operators = 2, int trials = 2)
    {
        await using var db = app.CreateDbContext();
        return await new StudyService(db).CreateAsync(new StudySaveRequest
        {
            ModelCode = "HTTP-B", ProcessCode = $"G{parts}x{operators}x{trials}", ProcessName = "DEV-FIX-027B", Type = StudyType.Grr,
            NumberOfParts = parts, NumberOfAppraisers = operators, NumberOfTrials = trials, MeasurementUnit = "mm",
            AnalysisMethod = AnalysisMethodCatalog.BalancedCrossedAnova, LowerSpecificationLimit = 0, UpperSpecificationLimit = 16
        });
    }

    internal static async Task<Guid> CreateArrStudyAsync(WebAppProcess app)
    {
        await using var db = app.CreateDbContext();
        return await new StudyService(db).CreateAsync(new StudySaveRequest
        {
            ModelCode = "HTTP-B", ProcessCode = "ARR", ProcessName = "DEV-FIX-027B AR&R", Type = StudyType.Arr,
            AnalysisMethod = AnalysisMethodCatalog.AttributeAgreement, NumberOfParts = 2, NumberOfAppraisers = 2, NumberOfTrials = 1
        });
    }

    private static async Task<(string Antiforgery, string Token)> TokensAsync(HttpClient client, string url)
    {
        var html = await client.GetStringAsync(url);
        return (WebAppProcess.Antiforgery(html), WebAppProcess.StudyToken(html));
    }

    private static async Task<string> Text(HttpResponseMessage response) =>
        WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

    private static FormUrlEncodedContent Form(params (string Key, string Value)[] fields) =>
        new(fields.Select(x => new KeyValuePair<string, string>(x.Key, x.Value)));

    private static MultipartFormDataContent Multipart(string antiforgery, string token, string field, byte[] file)
    {
        var content = new MultipartFormDataContent
        {
            { new StringContent(antiforgery), "__RequestVerificationToken" },
            { new StringContent(token), "Token" }
        };
        content.Add(new ByteArrayContent(file), field, "tep.csv");
        return content;
    }

    // ---------- BUG-015: POST với Study ID không tồn tại hoặc sai loại ----------

    [Fact]
    public async Task GrrWorksheetPostHandlers_WithMissingOrWrongTypeStudy_Return404()
    {
        var grr = await CreateGrrStudyAsync(App);
        var arr = await CreateArrStudyAsync(App);
        using var client = App.CreateClient();
        var (af, token) = await TokensAsync(client, $"/GRR/{grr}/Worksheet");
        var csv = Encoding.UTF8.GetBytes("Part,Operator,Trial,Measurement\nP01,OP01,1,1.5\n");
        var results = new List<string>();
        foreach (var id in new[] { Missing, arr })
        {
            var requests = new (string Handler, Func<HttpContent> Body)[]
            {
                ("Save", () => Form(("__RequestVerificationToken", af), ("Token", token), ("WorksheetMarker", "complete"))),
                ("Validate", () => Form(("__RequestVerificationToken", af), ("Token", token))),
                ("Analyze", () => Form(("__RequestVerificationToken", af), ("Token", token), ("DatasetVersion", "0"))),
                ("Preview", () => Multipart(af, token, "ImportFile", csv)),
                ("Confirm", () => Form(("__RequestVerificationToken", af), ("Token", token), ("importKey", "x")))
            };
            foreach (var (handler, body) in requests)
            {
                using var response = await client.PostAsync($"/GRR/{id}/Worksheet?handler={handler}", body());
                results.Add($"{id} {handler}: {(int)response.StatusCode}");
                if (response.StatusCode == HttpStatusCode.NotFound)
                    Assert.Contains("Không tìm thấy", await Text(response));
            }
        }
        Assert.All(results, r => Assert.EndsWith(": 404", r));
        Assert.DoesNotContain("StudyOperationException", App.Log);
    }

    [Fact]
    public async Task ArrPostHandlers_WithMissingOrWrongTypeStudy_Return404()
    {
        var grr = await CreateGrrStudyAsync(App);
        var arr = await CreateArrStudyAsync(App);
        using var client = App.CreateClient();
        var (af, token) = await TokensAsync(client, $"/ARR/{arr}/Worksheet");
        var csv = Encoding.UTF8.GetBytes("RecordType,PartId,AppraiserId,Trial,Decision\nReference,1,,,OK\n");
        var results = new List<string>();
        foreach (var id in new[] { Missing, grr })
        {
            var requests = new (string Url, Func<HttpContent> Body)[]
            {
                ($"/ARR/{id}/Worksheet", () => Form(("__RequestVerificationToken", af), ("Token", token), ("reference.1", "OK"))),
                ($"/ARR/{id}/Worksheet?handler=Analyze", () => Form(("__RequestVerificationToken", af), ("Token", token), ("datasetVersion", "0"))),
                ($"/ARR/{id}/Import?handler=Preview", () => Multipart(af, token, "Upload", csv)),
                ($"/ARR/{id}/Import?handler=Confirm", () => Form(("__RequestVerificationToken", af), ("previewId", Guid.NewGuid().ToString())))
            };
            foreach (var (url, body) in requests)
            {
                using var response = await client.PostAsync(url, body());
                results.Add($"{url}: {(int)response.StatusCode}");
            }
        }
        Assert.All(results, r => Assert.EndsWith(": 404", r));
    }

    private static Dictionary<string, string[]> ArrFields(string reference1) => new()
    {
        ["reference.1"] = [reference1], ["reference.2"] = ["NG"], ["assessment.1.1.1"] = ["OK"],
        ["assessment.1.2.1"] = ["OK"], ["assessment.2.1.1"] = ["NG"], ["assessment.2.2.1"] = ["NG"]
    };

    /// <summary>Hồi quy: xung đột phiên bản (token cũ) của Worksheet AR&amp;R vẫn trả 409 kèm trang khôi phục bản nháp.</summary>
    [Fact]
    public async Task ArrSave_WithStaleToken_StillReturns409DraftRecovery()
    {
        var arr = await CreateArrStudyAsync(App);
        using var client = App.CreateClient();
        var (af, token) = await TokensAsync(client, $"/ARR/{arr}/Worksheet");
        await using (var db = App.CreateDbContext())
        {
            var worksheet = new ArrWorksheetService(db);
            var study = (await worksheet.LoadAsync(arr, 1, default)).Study;
            await worksheet.SaveAsync(arr, 1, study.ConcurrencyToken, ArrFields("OK"), default);
        }
        using var response = await client.PostAsync($"/ARR/{arr}/Worksheet",
            new FormUrlEncodedContent(ArrFields("NG").Select(x => new KeyValuePair<string, string>(x.Key, x.Value[0]))
                .Prepend(new("Token", token)).Prepend(new("__RequestVerificationToken", af))));
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("Khôi phục bản nháp AR&R", await Text(response));
    }

    /// <summary>Hồi quy: Study AR&amp;R đã lưu trữ vẫn báo lỗi trên trang nhập (200), không bị đổi thành 404.</summary>
    [Fact]
    public async Task ArrImportPreview_ForArchivedStudy_StillShowsMessageOnPage()
    {
        var arr = await CreateArrStudyAsync(App);
        using var client = App.CreateClient();
        var (af, token) = await TokensAsync(client, $"/ARR/{arr}/Import");
        await using (var db = App.CreateDbContext())
            await db.ExecuteSqlInterpolatedInWriteTransactionAsync($"UPDATE AnalysisStudies SET IsArchived = 1 WHERE Id = {arr}");
        using var response = await client.PostAsync($"/ARR/{arr}/Import?handler=Preview",
            Multipart(af, token, "Upload", Encoding.UTF8.GetBytes("RecordType,PartId,AppraiserId,Trial,Decision\n")));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Không thể nhập tệp cho nghiên cứu đã lưu trữ.", await Text(response));
    }

    // ---------- BUG-016: thân yêu cầu 9 MiB, gửi đủ thân ----------

    [Theory]
    [InlineData("GRR")]
    [InlineData("ARR")]
    public async Task Upload_NineMebibytes_FullBody_AlwaysReceives413VietnamesePage(string kind)
    {
        var id = kind == "GRR" ? await CreateGrrStudyAsync(App) : await CreateArrStudyAsync(App);
        var page = kind == "GRR" ? $"/GRR/{id}/Worksheet" : $"/ARR/{id}/Import";
        var field = kind == "GRR" ? "ImportFile" : "Upload";
        using var client = App.CreateClient();
        var (af, token) = await TokensAsync(client, page);
        var file = new byte[9 * 1024 * 1024];
        Array.Fill(file, (byte)'a');
        for (var i = 0; i < 10; i++)
        {
            using var response = await client.PostAsync($"{page}?handler=Preview", Multipart(af, token, field, file));
            Assert.True(response.StatusCode == HttpStatusCode.RequestEntityTooLarge, $"Lần {i + 1}: HTTP {(int)response.StatusCode}");
            var html = await Text(response);
            Assert.Contains("Dữ liệu gửi lên vượt giới hạn dung lượng", html);
            Assert.Contains("tối đa 8 MiB", html);
            Assert.Contains("lang=\"vi\"", html);
        }
        // Kết nối vẫn dùng tiếp được (thân đã được đọc bỏ hết).
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(page)).StatusCode);
    }

    /// <summary>
    /// Máy khách gửi chậm (thân 9 MiB trong khoảng 7 giây, như mạng ~1,3 MB/s): Kestrel tự đọc bỏ phần thân còn lại tối đa 5 giây
    /// sau khi đã trả lời, nên nếu ứng dụng trả 413 ngay mà không đọc bỏ, kết nối bị cắt giữa chừng. Bộ chặn đọc bỏ tới 30 giây
    /// trước khi trả lời, nên máy khách vẫn nhận được trang 413.
    /// </summary>
    /// <remarks>
    /// DEV-FIX-076 (BUG-080): trước đây nhịp gửi là <c>await Task.Delay(48)</c> trên thread pool của tiến trình test. Khi pool bị chiếm, mỗi nhịp trễ hàng trăm ms,
    /// việc gửi kéo dài quá 30 giây đọc bỏ của máy chủ, máy chủ trả 413 rồi đóng giữa chừng và lần ghi kế tiếp của test nhận RST (FAIL giả: sản phẩm làm đúng
    /// quy tắc 30 s). Nay việc gửi chạy trên <b>luồng riêng</b> (không thuộc pool), ghi đồng bộ, nhịp bằng <see cref="Thread.Sleep(int)"/> — tổng thời gian gửi
    /// được xác định (~7 s) bất kể pool; đọc phản hồi cũng đồng bộ trên luồng đó, hạn mức 2 phút (chỉ là hạn chờ của test). Khẳng định giữ nguyên.
    /// </remarks>
    [Fact]
    public async Task Upload_NineMebibytes_SlowClient_StillReceives413VietnamesePage()
    {
        var id = await CreateGrrStudyAsync(App);
        var path = $"/GRR/{id}/Worksheet?handler=Preview";
        const int bodyLength = 9 * 1024 * 1024;
        var head = $"POST {path} HTTP/1.1\r\nHost: {App.BaseAddress.Authority}\r\n" + await App.CookieHeaderAsync() + // TASK-034: đăng nhập
            "Content-Type: multipart/form-data; boundary=msa\r\n" +
            $"Content-Length: {bodyLength}\r\nConnection: close\r\n\r\n";
        var (host, port) = (App.BaseAddress.Host, App.BaseAddress.Port);
        TimeSpan elapsed = default;
        byte[] received = [];
        Exception? failure = null;
        var sender = new Thread(() =>
        {
            try
            {
                using var tcp = new TcpClient();
                tcp.Connect(host, port);
                tcp.ReceiveTimeout = (int)TimeSpan.FromMinutes(2).TotalMilliseconds;
                tcp.SendTimeout = (int)TimeSpan.FromMinutes(2).TotalMilliseconds;
                using var stream = tcp.GetStream();
                stream.Write(Encoding.ASCII.GetBytes(head));
                var chunk = new byte[64 * 1024];
                Array.Fill(chunk, (byte)'a');
                var watch = System.Diagnostics.Stopwatch.StartNew();
                for (var sent = 0; sent < bodyLength; sent += chunk.Length)
                {
                    stream.Write(chunk, 0, Math.Min(chunk.Length, bodyLength - sent));
                    Thread.Sleep(48);
                }
                elapsed = watch.Elapsed;
                var buffer = new MemoryStream();
                var read = new byte[8192];
                int n;
                while ((n = stream.Read(read, 0, read.Length)) > 0) buffer.Write(read, 0, n);
                received = buffer.ToArray();
            }
            catch (Exception e)
            {
                failure = e;
            }
        }) { IsBackground = true, Name = "slow-client-9MiB" };
        sender.Start();
        Assert.True(sender.Join(TimeSpan.FromMinutes(5)), "Máy khách chậm không kết thúc trong 5 phút.");
        if (failure is not null) throw new InvalidOperationException($"Máy khách chậm lỗi sau {elapsed.TotalSeconds:F1} s gửi.", failure);
        var text = WebUtility.HtmlDecode(Encoding.UTF8.GetString(received));
        Assert.True(elapsed > TimeSpan.FromSeconds(5.5), $"Thân phải được gửi chậm hơn 5 giây (thực tế {elapsed.TotalSeconds:F1} s).");
        Assert.StartsWith("HTTP/1.1 413", text);
        Assert.Contains("Dữ liệu gửi lên vượt giới hạn dung lượng", text);
    }

    [Fact]
    public async Task GrrSaveForm_NineMebibytes_Receives413VietnamesePage_AndStoresNothing()
    {
        var id = await CreateGrrStudyAsync(App);
        using var client = App.CreateClient();
        var (af, token) = await TokensAsync(client, $"/GRR/{id}/Worksheet");
        var body = $"__RequestVerificationToken={Uri.EscapeDataString(af)}&WorksheetMarker=complete&Token={token}" +
            "&Measurements%5B0%5D=1.5&Pad=" + new string('a', 9 * 1024 * 1024);
        using var response = await client.PostAsync($"/GRR/{id}/Worksheet?handler=Save",
            new StringContent(body, Encoding.ASCII, "application/x-www-form-urlencoded"));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Contains("Dữ liệu gửi lên vượt giới hạn dung lượng", await Text(response));
        await using var db = App.CreateDbContext();
        Assert.Equal(0, await db.GrrObservations.CountAsync(x => x.StudyId == id));
    }

    // ---------- SP-12: luồng Xem trước → Xác nhận với bộ đệm có giới hạn ----------

    [GeneratedRegex(@"name=""importKey"" value=""([0-9a-f]{32})""")]
    private static partial Regex ImportKey();

    [Fact]
    public async Task GrrPreviewThenConfirm_StoresRows_AndKeyIsRemovedAfterConfirm()
    {
        var id = await CreateGrrStudyAsync(App);
        using var client = App.CreateClient();
        var (af, token) = await TokensAsync(client, $"/GRR/{id}/Worksheet");
        var csv = new StringBuilder("Part,Operator,Trial,Measurement\n");
        decimal[] values = [6.25m, 8.25m, 7.75m, 9.75m, 9.75m, 11.75m, 12.25m, 14.25m];
        var n = 0;
        foreach (var p in new[] { "P01", "P02" }) foreach (var o in new[] { "OP01", "OP02" }) foreach (var t in new[] { 1, 2 })
            csv.Append($"{p},{o},{t},{values[n++].ToString(System.Globalization.CultureInfo.InvariantCulture)}\n");
        using var preview = await client.PostAsync($"/GRR/{id}/Worksheet?handler=Preview",
            Multipart(af, token, "ImportFile", Encoding.UTF8.GetBytes(csv.ToString())));
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        var html = await preview.Content.ReadAsStringAsync();
        var key = ImportKey().Match(html).Groups[1].Value;
        Assert.NotEmpty(key);
        var confirmForm = Form(("__RequestVerificationToken", WebAppProcess.Antiforgery(html)), ("Token", token), ("importKey", key));
        using var confirm = await client.PostAsync($"/GRR/{id}/Worksheet?handler=Confirm", confirmForm);
        Assert.Equal(HttpStatusCode.Redirect, confirm.StatusCode);
        await using (var db = App.CreateDbContext())
            Assert.Equal(8, await db.GrrObservations.CountAsync(x => x.StudyId == id));

        var (af2, token2) = await TokensAsync(client, $"/GRR/{id}/Worksheet");
        using var again = await client.PostAsync($"/GRR/{id}/Worksheet?handler=Confirm",
            Form(("__RequestVerificationToken", af2), ("Token", token2), ("importKey", key)));
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Contains("Bản xem trước đã hết hạn. Hãy tải tệp lên lại.", await Text(again));
    }

    // ---------- M29: lớp chặn phía trình duyệt (kiểm tĩnh mã script được render) ----------

    /// <summary>
    /// DEV-FIX-027B (mutant M29): xUnit không chạy JavaScript (không có trình duyệt/engine JS trong bộ test), nên test này
    /// kiểm tĩnh: script của trang (từ TASK-036 là tệp /js/pages/*.js mà trang nạp) so sánh đúng số trường với <c>data-max-fields</c> (= <see cref="WorksheetModel.MaxFormFields"/>)
    /// và kích thước tệp với <c>data-max-bytes</c>, và chặn gửi (<c>preventDefault</c>). Hành vi thật trên trình duyệt
    /// vẫn cần ca E2E của QC (RT-013-OVER-*, RT-SP13-01).
    /// </summary>
    [Fact]
    public async Task ClientSideGuards_CompareAgainstServerLimits_AndBlockSubmit()
    {
        var grr = await CreateGrrStudyAsync(App);
        var arr = await CreateArrStudyAsync(App);
        using var client = App.CreateClient();
        var worksheet = await client.GetStringAsync($"/GRR/{grr}/Worksheet");
        Assert.Contains($"data-max-fields=\"{WorksheetModel.MaxFormFields}\"", worksheet);
        Assert.Contains($"data-max-bytes=\"{GrrFileService.MaxBytes}\"", worksheet);
        // TASK-036 (ADR-005): script không còn nội tuyến; đọc đúng tệp mà trang nạp (/js/pages/grr-worksheet.js).
        var script = Regex.Replace(await MSA.Analyzer.Tests.Task036.InlineCodeScanner.PageScriptAsync(client, worksheet, "grr-worksheet"), @"\s+", " ");
        Assert.Contains("const maxFields = Number(form.dataset.maxFields);", script);
        Assert.Matches(new Regex(@"if \(!validating && form\.querySelectorAll\('\[name\]'\)\.length > maxFields\) \{ // SP-01[^}]*event\.preventDefault\(\);"), script);
        Assert.Matches(new Regex(@"if \(file && file\.size > Number\(importForm\.dataset\.maxBytes\)\) \{ event\.preventDefault\(\);"), script);

        var import = await client.GetStringAsync($"/ARR/{arr}/Import");
        Assert.Contains($"data-max-bytes=\"{ArrFileService.MaximumBytes}\"", import);
        var importScript = Regex.Replace(await MSA.Analyzer.Tests.Task036.InlineCodeScanner.PageScriptAsync(client, import, "arr-import"), @"\s+", " ");
        Assert.Matches(new Regex(@"file\.size > Number\([^)]*dataset\.maxBytes\)[^}]*preventDefault\(\)"), importScript);
    }
}

/// <summary>BUG-014 (DEV-FIX-027B): log Warning ở Production. Chạy tiến trình riêng để đếm log không lẫn với test khác.</summary>
public sealed class RequestLimitLogHttpTests : IAsyncLifetime
{
    private WebAppProcess app = null!;
    public async ValueTask InitializeAsync() => app = await WebAppProcess.StartAsync();
    public async ValueTask DisposeAsync() => await app.DisposeAsync();

    private async Task<string> WaitForLogAsync(params string[] fragments)
    {
        return await app.WaitForLogAsync(fragments); // DEV-FIX-035A (BUG-052): hạn mức chung WebAppProcess.LogTimeout
    }

    [Fact]
    public async Task RejectedRequests_AreLoggedAsWarningInProduction_WithoutFormContent()
    {
        var id = await DevFix027bHttpTests.CreateGrrStudyAsync(app, 100, 10, 10);
        var arr = await DevFix027bHttpTests.CreateArrStudyAsync(app);
        using var client = app.CreateClient();
        var html = await client.GetStringAsync($"/GRR/{id}/Worksheet");
        var af = WebAppProcess.Antiforgery(html);
        var token = WebAppProcess.StudyToken(html);

        // 400: vượt số trường (10.040 ô đo, mỗi ô có giá trị dễ nhận diện).
        var fields = new List<KeyValuePair<string, string>> { new("__RequestVerificationToken", af), new("WorksheetMarker", "complete"), new("Token", token) };
        for (var i = 0; i < 10_040; i++) fields.Add(new($"Measurements[{i}]", "777.123"));
        using (var r = await client.PostAsync($"/GRR/{id}/Worksheet?handler=Validate", new FormUrlEncodedContent(fields)))
            Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);

        // 413: tệp 9 MiB (đọc bỏ thân rồi từ chối).
        var file = new byte[9 * 1024 * 1024];
        Array.Fill(file, (byte)'z');
        var multipart = new MultipartFormDataContent { { new StringContent(af), "__RequestVerificationToken" }, { new StringContent(token), "Token" } };
        multipart.Add(new ByteArrayContent(file), "Upload", "lon.csv");
        using (var r = await client.PostAsync($"/ARR/{arr}/Import?handler=Preview", multipart))
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, r.StatusCode);

        var log = await WaitForLogAsync($"/GRR/{id}/Worksheet", $"/ARR/{arr}/Import");
        Assert.Contains("warn: MSA.Analyzer.Web.Hosting.RequestLimitLogger[2701]", log);
        Assert.Contains($"LimitKind=FormValueCount Limit=10032 Method=POST Path=/GRR/{id}/Worksheet Handler=Validate", log);
        Assert.Contains($"LimitKind=BodySize Limit=8388608 Method=POST Path=/ARR/{arr}/Import Handler=Preview ContentLength=", log);
        Assert.Contains($"StudyId={id} StatusCode=400", log);
        Assert.Contains($"StudyId={arr} StatusCode=413", log);
        Assert.DoesNotContain("777.123", log);
        Assert.DoesNotContain("zzzzzzzz", log);
        Assert.DoesNotContain("Measurements[", log);
        Assert.Equal(2, Regex.Matches(log, @"RequestLimitLogger\[2701\]").Count);
    }
}
