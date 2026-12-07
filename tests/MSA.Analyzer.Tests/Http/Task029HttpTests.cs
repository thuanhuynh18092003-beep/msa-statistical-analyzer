using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Web.Hosting;

namespace MSA.Analyzer.Tests.Http;

/// <summary>Tiện ích dùng chung cho các test HTTP của TASK-029.</summary>
internal static partial class Task029Http
{
    public static readonly Guid Missing = Guid.Parse("00000000-0000-0000-0000-0000000000b2");

    public static async Task<string> Text(HttpResponseMessage response) =>
        WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

    public static async Task<(string Antiforgery, string Token)> TokensAsync(HttpClient client, string url)
    {
        var html = await client.GetStringAsync(url);
        return (WebAppProcess.Antiforgery(html), WebAppProcess.StudyToken(html));
    }

    /// <summary>Kết quả đọc thô một phản hồi HTTP qua socket.</summary>
    public sealed record RawResult(string Text, Exception? WriteError, Exception? ReadError, TimeSpan SendTime);

    /// <summary>
    /// Gửi một yêu cầu thô qua TCP: phần đầu, rồi thân theo từng khối (có thể chậm), rồi đọc phản hồi cho tới khi máy chủ đóng kết nối.
    /// Không ném lỗi khi kết nối bị cắt: lỗi được trả về để test quyết định.
    /// </summary>
    public static async Task<RawResult> SendRawAsync(Uri baseAddress, string head, IEnumerable<ReadOnlyMemory<byte>> body,
        TimeSpan delayBetweenChunks, TimeSpan readTimeout)
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(baseAddress.Host, baseAddress.Port);
        await using var stream = tcp.GetStream();
        Exception? writeError = null, readError = null;
        var watch = Stopwatch.StartNew();
        try
        {
            await stream.WriteAsync(Encoding.ASCII.GetBytes(head));
            foreach (var chunk in body)
            {
                await stream.WriteAsync(chunk);
                if (delayBetweenChunks > TimeSpan.Zero) await Task.Delay(delayBetweenChunks);
            }
        }
        catch (IOException e) { writeError = e; }
        var sendTime = watch.Elapsed;
        var buffer = new MemoryStream();
        try
        {
            using var timeout = new CancellationTokenSource(readTimeout);
            var read = new byte[8192];
            int n;
            while ((n = await stream.ReadAsync(read, timeout.Token)) > 0) buffer.Write(read, 0, n);
        }
        catch (Exception e) when (e is IOException or OperationCanceledException) { readError = e; }
        return new(WebUtility.HtmlDecode(Encoding.UTF8.GetString(buffer.ToArray())), writeError, readError, sendTime);
    }

    public static IEnumerable<ReadOnlyMemory<byte>> Filler(long length, int chunkSize = 64 * 1024, byte value = (byte)'a')
    {
        var chunk = new byte[chunkSize];
        Array.Fill(chunk, value);
        for (long sent = 0; sent < length; sent += chunkSize)
            yield return chunk.AsMemory(0, (int)Math.Min(chunkSize, length - sent));
    }

    [GeneratedRegex(@"name=""importKey"" value=""([0-9a-f]{32})""")]
    public static partial Regex ImportKey();
}

/// <summary>TASK-029: BUG-017, M50, M64, M36 (HTTP), thân gần 30 MB. Dùng chung tiến trình ứng dụng với các test HTTP khác.</summary>
[Collection(WebAppCollection.Name)]
public sealed class Task029HttpTests(WebAppFixture fixture)
{
    private WebAppProcess App => fixture.App;

    // ---------- BUG-017: GET với Study ID sai/sai loại → 404 trang HTML tiếng Việt có bố cục ----------

    /// <summary>
    /// BUG-017: các trang GET (kể cả tải tệp Export/Template của GR&amp;R) với ID sai hoặc Study sai loại trả 404 kèm trang
    /// "Không tìm thấy" tiếng Việt có bố cục (menu, nút quay lại), thay cho chữ thô text/plain.
    /// Lựa chọn cho Export/Template: thống nhất trả trang 404 HTML (người dùng mở bằng liên kết trên trình duyệt).
    /// </summary>
    [Fact]
    public async Task GetPages_WithMissingOrWrongTypeStudy_Return404VietnameseLayoutPage()
    {
        var grr = await DevFix027bHttpTests.CreateGrrStudyAsync(App);
        var arr = await DevFix027bHttpTests.CreateArrStudyAsync(App);
        var missing = Task029Http.Missing;
        var urls = new List<string>();
        foreach (var id in new[] { missing, arr })
        {
            urls.Add($"/GRR/{id}/Worksheet");
            urls.Add($"/GRR/{id}/Worksheet?handler=Export&format=csv");
            urls.Add($"/GRR/{id}/Worksheet?handler=Export&format=xlsx");
            urls.Add($"/GRR/{id}/Worksheet?handler=Template");
            urls.Add($"/GRR/{id}/History");
        }
        urls.Add($"/GRR/{grr}/History?pageNumber=5");
        foreach (var id in new[] { missing, grr })
        {
            urls.Add($"/ARR/{id}/Worksheet");
            urls.Add($"/ARR/{id}/Import");
        }
        urls.Add($"/ARR/{arr}/Results/{missing}");
        urls.Add($"/ARR/{grr}/Results/{missing}");

        using var client = App.CreateClient();
        var failures = new List<string>();
        foreach (var url in urls)
        {
            using var response = await client.GetAsync(url);
            var html = await Task029Http.Text(response);
            var type = response.Content.Headers.ContentType?.MediaType;
            if (response.StatusCode != HttpStatusCode.NotFound || type != "text/html" ||
                !html.Contains("<title>Không tìm thấy - MSA Phân tích thống kê</title>", StringComparison.Ordinal) ||
                !html.Contains("id=\"status-code-message\" data-status-code=\"404\"", StringComparison.Ordinal) ||
                !html.Contains("Quay lại trang trước", StringComparison.Ordinal) ||
                !html.Contains("Về trang tổng quan", StringComparison.Ordinal) ||
                !html.Contains("lang=\"vi\"", StringComparison.Ordinal))
                failures.Add($"{url}: HTTP {(int)response.StatusCode} {type} {html[..Math.Min(80, html.Length)]}");
        }
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
        Assert.Equal(17, urls.Count);
        Assert.DoesNotContain("StudyOperationException", App.Log);

        // Hồi quy: trang/tệp với ID đúng vẫn 200 và đúng loại nội dung; định dạng sai vẫn 400.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/GRR/{grr}/Worksheet")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/GRR/{grr}/History")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/ARR/{arr}/Worksheet")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/ARR/{arr}/Import")).StatusCode);
        using (var csv = await client.GetAsync($"/GRR/{grr}/Worksheet?handler=Export&format=csv"))
        {
            Assert.Equal(HttpStatusCode.OK, csv.StatusCode);
            Assert.Equal("text/csv", csv.Content.Headers.ContentType?.MediaType);
        }
        using (var template = await client.GetAsync($"/GRR/{grr}/Worksheet?handler=Template"))
        {
            Assert.Equal(HttpStatusCode.OK, template.StatusCode);
            Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", template.Content.Headers.ContentType?.MediaType);
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"/GRR/{missing}/Worksheet?handler=Export&format=doc")).StatusCode);
    }

    // ---------- M50: bản xem trước GR&R không còn hợp lệ khi xác nhận phải bị loại khỏi bộ đệm ----------

    /// <summary>
    /// SP-12 (mutant M50): Xem trước hợp lệ (có khóa), sau đó cấu hình Study bị thu nhỏ nên khi Xác nhận tệp không còn hợp lệ.
    /// Lần xác nhận đầu báo lỗi của tệp và loại bản xem trước khỏi bộ đệm; lần xác nhận lại với cùng khóa phải báo "đã hết hạn"
    /// (nếu không loại, lần sau vẫn đọc lại tệp cũ từ bộ đệm và báo cùng lỗi). Không có số đo nào được lưu.
    /// </summary>
    [Fact]
    public async Task GrrConfirm_WhenPreviewNoLongerValid_ShowsErrors_AndRemovesPreviewFromBuffer()
    {
        var id = await DevFix027bHttpTests.CreateGrrStudyAsync(App, parts: 3);
        using var client = App.CreateClient();
        var (af, token) = await Task029Http.TokensAsync(client, $"/GRR/{id}/Worksheet");
        var csv = new StringBuilder("Part,Operator,Trial,Measurement\n");
        foreach (var p in new[] { "P01", "P02", "P03" }) foreach (var o in new[] { "OP01", "OP02" }) foreach (var t in new[] { 1, 2 })
            csv.Append(CultureInfo.InvariantCulture, $"{p},{o},{t},{5 + t}.25\n");
        var upload = new MultipartFormDataContent { { new StringContent(af), "__RequestVerificationToken" }, { new StringContent(token), "Token" } };
        upload.Add(new ByteArrayContent(Encoding.UTF8.GetBytes(csv.ToString())), "ImportFile", "tep.csv");
        using var preview = await client.PostAsync($"/GRR/{id}/Worksheet?handler=Preview", upload);
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        var previewHtml = await preview.Content.ReadAsStringAsync();
        var key = Task029Http.ImportKey().Match(previewHtml).Groups[1].Value;
        Assert.NotEmpty(key);

        // Thu nhỏ cấu hình còn 2 chi tiết (chưa có số đo nào): các dòng P03 trong tệp không còn thuộc cấu hình.
        await using (var db = App.CreateDbContext())
        {
            var study = await db.AnalysisStudies.Include(x => x.Configuration).SingleAsync(x => x.Id == id);
            await new StudyService(db).UpdateAsync(id, new StudySaveRequest
            {
                ModelCode = "HTTP-B", ProcessCode = "G2x2x2", ProcessName = "TASK-029 M50", Type = StudyType.Grr,
                NumberOfParts = 2, NumberOfAppraisers = 2, NumberOfTrials = 2, MeasurementUnit = "mm",
                AnalysisMethod = AnalysisMethodCatalog.BalancedCrossedAnova, LowerSpecificationLimit = 0, UpperSpecificationLimit = 16
            }, study.ConcurrencyToken);
        }

        var (af2, token2) = await Task029Http.TokensAsync(client, $"/GRR/{id}/Worksheet");
        FormUrlEncodedContent ConfirmForm() => new([new("__RequestVerificationToken", af2), new("Token", token2), new("importKey", key)]);
        using var first = await client.PostAsync($"/GRR/{id}/Worksheet?handler=Confirm", ConfirmForm());
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var firstHtml = await Task029Http.Text(first);
        Assert.Contains("tổ hợp không thuộc cấu hình Study", firstHtml);
        Assert.DoesNotContain("Bản xem trước đã hết hạn", firstHtml);

        using var second = await client.PostAsync($"/GRR/{id}/Worksheet?handler=Confirm", ConfirmForm());
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var secondHtml = await Task029Http.Text(second);
        Assert.Contains("Bản xem trước đã hết hạn. Hãy tải tệp lên lại.", secondHtml);
        Assert.DoesNotContain("tổ hợp không thuộc cấu hình Study", secondHtml);

        await using var check = App.CreateDbContext();
        Assert.Equal(0, await check.GrrObservations.CountAsync(x => x.StudyId == id));
    }

    // ---------- M64: lớp chặn phía trình duyệt của trang nhập AR&R (kiểm tĩnh, chặt như GR&R) ----------

    /// <summary>
    /// Mutant M64 (đổi ngưỡng thành <c>Number(form.dataset.maxBytes) * 100</c>) lọt qua regex cũ vì <c>[^}]*</c> nuốt phần thừa.
    /// Test này so khớp đúng câu lệnh so sánh và chặn gửi, đúng biểu mẫu <c>arr-preview-form</c> mang <c>data-max-bytes</c> bằng giới hạn máy chủ.
    /// Hành vi thật trên trình duyệt vẫn do ca E2E của QC kiểm (RT-SP13-01).
    /// </summary>
    [Fact]
    public async Task ArrImport_ClientSideGuard_ComparesFileSizeExactlyWithServerLimit()
    {
        var arr = await DevFix027bHttpTests.CreateArrStudyAsync(App);
        using var client = App.CreateClient();
        var html = await client.GetStringAsync($"/ARR/{arr}/Import");
        Assert.Matches(new Regex($@"<form[^>]*id=""arr-preview-form""[^>]*data-max-bytes=""{ArrFileService.MaximumBytes}"""), html);
        var script = Regex.Replace(html[html.LastIndexOf("<script>", StringComparison.Ordinal)..], @"\s+", " ");
        Assert.Contains("const form = document.getElementById('arr-preview-form');", script);
        Assert.Contains("form.addEventListener('submit', event => {", script);
        Assert.Contains("const file = form.querySelector('input[type=file]').files[0];", script);
        Assert.Matches(new Regex(@"if \(file && file\.size > Number\(form\.dataset\.maxBytes\)\) \{ event\.preventDefault\(\); alert\("), script);
    }

    // ---------- M36 (HTTP): yêu cầu chunked (không có Content-Length) bị giới hạn 8 MiB ----------

    /// <summary>
    /// Mutant M36 (không đặt 8 MiB cho yêu cầu chunked → giới hạn mặc định 30 MB của Kestrel): biểu mẫu Lưu hợp lệ gửi chunked
    /// kèm 3 trường đệm 3 MiB (mỗi trường dưới giới hạn 4 MiB/giá trị, tổng &gt; 8 MiB) sẽ được xử lý và lưu 8 số đo.
    /// Với bộ chặn: thân bị dừng ở 8 MiB, không lưu gì; nếu máy khách đọc được phản hồi thì đó là 413.
    /// (Máy khách có thể bị reset khi còn gửi phần thừa: đã mô tả trong DEV-FIX-027B, chỉ gặp với client tự viết.)
    /// </summary>
    [Fact]
    public async Task GrrSave_ChunkedBodyOverEightMebibytes_IsRejected_AndStoresNothing()
    {
        var id = await DevFix027bHttpTests.CreateGrrStudyAsync(App);
        using var client = App.CreateClient();
        var html = await client.GetStringAsync($"/GRR/{id}/Worksheet");
        var af = WebAppProcess.Antiforgery(html);
        var token = WebAppProcess.StudyToken(html);
        var prefix = new StringBuilder($"__RequestVerificationToken={Uri.EscapeDataString(af)}&WorksheetMarker=complete&Token={token}");
        for (var i = 0; i < 8; i++) prefix.Append(CultureInfo.InvariantCulture, $"&Measurements%5B{i}%5D={6 + i}.5");
        var parts = new List<byte[]> { Encoding.ASCII.GetBytes(prefix.ToString()) };
        for (var i = 0; i < 3; i++)
        {
            parts.Add(Encoding.ASCII.GetBytes($"&Pad{i}="));
            var pad = new byte[3 * 1024 * 1024];
            Array.Fill(pad, (byte)'p');
            parts.Add(pad);
        }
        var content = new UnknownLengthContent(parts);
        content.Headers.ContentType = new("application/x-www-form-urlencoded");
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/GRR/{id}/Worksheet?handler=Save") { Content = content };
        int? status = null;
        var text = "";
        try
        {
            using var response = await client.SendAsync(request);
            status = (int)response.StatusCode;
            text = await Task029Http.Text(response);
        }
        catch (HttpRequestException) { /* Máy khách bị reset khi còn gửi phần thừa (đã mô tả ở DEV-FIX-027B). */ }

        Assert.True(request.Headers.TransferEncodingChunked == true || content.Headers.ContentLength is null);
        if (status is not null)
        {
            Assert.Equal(413, status);
            Assert.Contains("Dữ liệu gửi lên vượt giới hạn dung lượng", text);
        }
        await using var db = App.CreateDbContext();
        Assert.Equal(0, await db.GrrObservations.CountAsync(x => x.StudyId == id));
        // Kiểm chứng ngược: cùng biểu mẫu nhưng không có trường đệm thì được lưu (cookie/antiforgery/token hợp lệ).
        using var small = await client.PostAsync($"/GRR/{id}/Worksheet?handler=Save",
            new StringContent(prefix.ToString(), Encoding.ASCII, "application/x-www-form-urlencoded"));
        Assert.Equal(HttpStatusCode.Redirect, small.StatusCode);
        Assert.Equal(8, await db.GrrObservations.CountAsync(x => x.StudyId == id));
    }

    /// <summary>Nội dung không khai báo độ dài: HttpClient gửi bằng Transfer-Encoding: chunked (HTTP/1.1).</summary>
    private sealed class UnknownLengthContent(IReadOnlyList<byte[]> parts) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            foreach (var part in parts)
                for (var offset = 0; offset < part.Length; offset += 256 * 1024)
                    await stream.WriteAsync(part.AsMemory(offset, Math.Min(256 * 1024, part.Length - offset)));
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    // ---------- Thân gần 30 MB (bằng trần đọc bỏ) ----------

    /// <summary>
    /// Thân khai báo đúng <see cref="UploadLimits.MaxDrainBytes"/> (30.000.000 B, biên trên của khoảng đọc bỏ) được đọc bỏ hết rồi nhận
    /// trang 413 tiếng Việt; kết nối vẫn dùng tiếp được. (30.000.001 B thuộc nhánh trần cứng, đã có test riêng.)
    /// </summary>
    [Theory]
    [InlineData("GRR")]
    [InlineData("ARR")]
    public async Task Upload_ExactlyMaxDrainBytes_Receives413VietnamesePage_AndConnectionStaysUsable(string kind)
    {
        var id = kind == "GRR" ? await DevFix027bHttpTests.CreateGrrStudyAsync(App) : await DevFix027bHttpTests.CreateArrStudyAsync(App);
        var page = kind == "GRR" ? $"/GRR/{id}/Worksheet" : $"/ARR/{id}/Import";
        using var client = App.CreateClient();
        var body = new byte[UploadLimits.MaxDrainBytes];
        Array.Fill(body, (byte)'a');
        var content = new ByteArrayContent(body);
        content.Headers.TryAddWithoutValidation("Content-Type", "multipart/form-data; boundary=msa");
        using var response = await client.PostAsync($"{page}?handler=Preview", content);
        Assert.Equal(30_000_000L, content.Headers.ContentLength);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        var html = await Task029Http.Text(response);
        Assert.Contains("Dữ liệu gửi lên vượt giới hạn dung lượng", html);
        Assert.Contains("tối đa 8 MiB", html);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(page)).StatusCode);
    }
}

/// <summary>
/// M31: trang nhập AR&amp;R với máy khách chậm. Tiến trình riêng để chạy song song với các test khác (khoảng 15 giây).
/// </summary>
public sealed class Task029ArrSlowClientTests(WebAppFixture fixture) : IClassFixture<WebAppFixture>
{
    /// <summary>
    /// Thân 16 MiB gửi chậm (~1 MB/s, khoảng 13–17 giây). Có bộ chặn: thân được đọc bỏ hết (≤ 30 giây) rồi trả 413 tiếng Việt.
    /// Nếu bỏ bộ chặn ở trang AR&amp;R (mutant M31): máy chủ trả lời sau khi đọc 8 MiB, Kestrel chỉ đọc bỏ phần còn lại tối đa 5 giây
    /// rồi cắt kết nối, nên máy khách bị lỗi khi đang gửi và không nhận được trang 413.
    /// (Thân 9 MiB như test GR&amp;R không phân biệt được, vì phần còn lại chỉ 1 MiB, đọc bỏ kịp trong 5 giây.)
    /// </summary>
    [Fact]
    public async Task ArrImport_SixteenMebibytes_SlowClient_StillReceives413VietnamesePage()
    {
        var app = fixture.App;
        var id = await DevFix027bHttpTests.CreateArrStudyAsync(app);
        const long length = 16 * 1024 * 1024;
        var head = $"POST /ARR/{id}/Import?handler=Preview HTTP/1.1\r\nHost: {app.BaseAddress.Authority}\r\n" +
            $"Content-Type: multipart/form-data; boundary=msa\r\nContent-Length: {length}\r\nConnection: close\r\n\r\n";
        var result = await Task029Http.SendRawAsync(app.BaseAddress, head, Task029Http.Filler(length),
            TimeSpan.FromMilliseconds(48), TimeSpan.FromSeconds(30));
        Assert.True(result.WriteError is null, $"Kết nối bị cắt khi đang gửi thân (sau {result.SendTime.TotalSeconds:F1} s): {result.WriteError?.Message}");
        Assert.True(result.SendTime > TimeSpan.FromSeconds(10), $"Thân phải được gửi chậm hơn 10 giây (thực tế {result.SendTime.TotalSeconds:F1} s).");
        Assert.StartsWith("HTTP/1.1 413", result.Text);
        Assert.Contains("Dữ liệu gửi lên vượt giới hạn dung lượng", result.Text);
        Assert.Contains("lang=\"vi\"", result.Text);
    }
}

/// <summary>
/// M34: kết nối treo khi đọc bỏ. Tiến trình riêng để chạy song song (khoảng 30 giây, bằng <see cref="UploadLimits.DrainTimeout"/>).
/// </summary>
public sealed class Task029DrainTimeoutTests(WebAppFixture fixture) : IClassFixture<WebAppFixture>
{
    /// <summary>
    /// Khai báo 9 MiB nhưng chỉ gửi 1 MiB rồi ngừng (kết nối treo). Máy chủ phải tự cắt kết nối sau khoảng
    /// <see cref="UploadLimits.DrainTimeout"/> (30 giây), không trả trang lỗi và không giữ kết nối mãi.
    /// Tốc độ trung bình vẫn trên ngưỡng MinRequestBodyDataRate của Kestrel (240 B/s), nên chỉ giới hạn thời gian của bộ chặn cắt được
    /// kết nối (mutant M34 bỏ giới hạn này: kết nối còn mở sau 60 giây). Trong lúc đó trang khác vẫn phục vụ bình thường.
    /// </summary>
    [Fact]
    public async Task Upload_HangingConnection_IsClosedByServerAfterDrainTimeout()
    {
        var app = fixture.App;
        var id = await DevFix027bHttpTests.CreateGrrStudyAsync(app);
        var head = $"POST /GRR/{id}/Worksheet?handler=Preview HTTP/1.1\r\nHost: {app.BaseAddress.Authority}\r\n" +
            $"Content-Type: multipart/form-data; boundary=msa\r\nContent-Length: {9 * 1024 * 1024}\r\n\r\n";
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(app.BaseAddress.Host, app.BaseAddress.Port);
        await using var stream = tcp.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head));
        foreach (var chunk in Task029Http.Filler(1024 * 1024)) await stream.WriteAsync(chunk);
        var watch = Stopwatch.StartNew();

        using var client = app.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/Dashboard")).StatusCode);

        var received = new MemoryStream();
        var closed = false;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try
        {
            var read = new byte[8192];
            int n;
            while ((n = await stream.ReadAsync(read, limit.Token)) > 0) received.Write(read, 0, n);
            closed = true;
        }
        catch (IOException) { closed = true; }
        catch (OperationCanceledException) { }
        var elapsed = watch.Elapsed;
        Assert.True(closed, $"Máy chủ không cắt kết nối treo sau {elapsed.TotalSeconds:F1} giây.");
        Assert.InRange(elapsed, UploadLimits.DrainTimeout - TimeSpan.FromSeconds(3), UploadLimits.DrainTimeout + TimeSpan.FromSeconds(15));
        Assert.Equal(0, received.Length);
    }
}
