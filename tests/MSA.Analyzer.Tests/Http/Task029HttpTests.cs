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
using Xunit.Abstractions;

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

    /// <summary>
    /// Kết quả gửi/đọc thô một yêu cầu HTTP qua socket.
    /// <paramref name="BytesStartedAtFirstResponseByte"/>: số byte thân đã bắt đầu ghi vào socket tại lúc nhận byte phản hồi đầu tiên
    /// (null nếu không nhận được byte nào). <paramref name="BytesStarted"/>: tổng số byte thân đã bắt đầu ghi khi dừng gửi.
    /// <paramref name="MaxLag"/>: độ trễ lớn nhất của một khối so với lịch (do luồng gửi bị hệ điều hành cho chờ hoặc lần Send trước bị chặn).
    /// <paramref name="SendBlocked"/>: tổng thời gian nằm trong lệnh Send (máy chủ đọc chậm làm đầy bộ đệm TCP).
    /// </summary>
    public sealed record RawResult(string Text, Exception? WriteError, Exception? ReadError, TimeSpan SendTime,
        long BytesStarted, long? BytesStartedAtFirstResponseByte, TimeSpan? FirstResponseByteTime, TimeSpan MaxLag, TimeSpan SendBlocked);

    /// <summary>
    /// BUG-026: gửi một yêu cầu thô qua TCP, thân <paramref name="length"/> byte chia khối <paramref name="chunkSize"/> byte, phát đều
    /// theo <b>lịch thời gian cố định</b>: khối thứ i (0..n-1) không được gửi trước mốc <c>i × sendDuration / (n − 1)</c> tính từ lúc bắt đầu thân.
    /// Khối bị trễ thì khối sau gửi bù ngay (không chờ thêm), nên trễ không cộng dồn qua từng khối như cách cũ "ghi rồi chờ cố định 48 ms"
    /// (256 lần chờ: độ phân giải bộ định thời Windows ~15,6 ms làm 12,3 s danh định thành 15–16 s khi rảnh và tới 30 s khi máy bận).
    /// <para>Gửi và đọc chạy trên <b>hai luồng riêng</b> với socket đồng bộ, không dùng thread pool của tiến trình test: khi hàng trăm test
    /// chạy song song làm nghẽn thread pool, nhịp gửi không bị kéo dài theo. Thời gian gửi ≈ <paramref name="sendDuration"/>, chỉ vượt thêm
    /// khi hệ điều hành không cấp CPU cho luồng gửi hoặc máy chủ đọc chậm (đo được qua <see cref="RawResult.MaxLag"/>, <see cref="RawResult.SendBlocked"/>).</para>
    /// <para>Phản hồi được đọc song song ngay từ đầu để ghi nhận số byte đã gửi tại lúc máy chủ bắt đầu trả lời
    /// (máy chủ có bộ chặn chỉ trả lời sau khi đọc bỏ hết thân). Đọc tới khi máy chủ đóng kết nối, tối đa <paramref name="readTimeout"/>
    /// sau khi dừng gửi. Không ném lỗi khi kết nối bị cắt: lỗi được trả về để test quyết định.</para>
    /// </summary>
    public static async Task<RawResult> SendRawPacedAsync(Uri baseAddress, string head, long length, int chunkSize,
        TimeSpan sendDuration, TimeSpan readTimeout)
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(baseAddress.Host, baseAddress.Port);
        var socket = tcp.Client;
        socket.SendTimeout = 60_000; // Không treo mãi nếu máy chủ ngừng đọc mà không đóng kết nối.
        var watch = Stopwatch.StartNew();
        long bytesStarted = 0, firstResponseAtBytes = -1, firstResponseTicks = -1, sendEndTicks = -1;
        Exception? writeError = null, readError = null;
        var maxLag = TimeSpan.Zero;
        var sendBlocked = TimeSpan.Zero;
        var buffer = new MemoryStream();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var reader = new Thread(() =>
        {
            var read = new byte[8192];
            try
            {
                while (true)
                {
                    var end = Interlocked.Read(ref sendEndTicks);
                    if (end >= 0 && watch.Elapsed.Ticks > end + readTimeout.Ticks)
                    {
                        readError = new TimeoutException($"Không nhận hết phản hồi trong {readTimeout.TotalSeconds:F0} s sau khi dừng gửi.");
                        break;
                    }
                    if (!socket.Poll(100_000, SelectMode.SelectRead)) continue;
                    var n = socket.Receive(read);
                    if (n == 0) break;
                    if (firstResponseAtBytes < 0)
                    {
                        Interlocked.Exchange(ref firstResponseAtBytes, Interlocked.Read(ref bytesStarted));
                        Interlocked.Exchange(ref firstResponseTicks, watch.Elapsed.Ticks);
                    }
                    buffer.Write(read, 0, n);
                }
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException) { readError = e; }
        }) { IsBackground = true, Name = "BUG-026 reader" };

        var sender = new Thread(() =>
        {
            var chunk = new byte[chunkSize];
            Array.Fill(chunk, (byte)'a');
            var chunks = (int)((length + chunkSize - 1) / chunkSize);
            try
            {
                socket.Send(Encoding.ASCII.GetBytes(head));
                var bodyStart = watch.Elapsed;
                for (var i = 0; i < chunks; i++)
                {
                    var due = bodyStart + sendDuration * i / Math.Max(1, chunks - 1);
                    var wait = due - watch.Elapsed;
                    if (wait > TimeSpan.Zero) Thread.Sleep(wait);
                    var lag = watch.Elapsed - due;
                    if (lag > maxLag) maxLag = lag;
                    var size = (int)Math.Min(chunkSize, length - (long)i * chunkSize);
                    Interlocked.Add(ref bytesStarted, size);
                    var before = watch.Elapsed;
                    socket.Send(chunk, 0, size, SocketFlags.None);
                    sendBlocked += watch.Elapsed - before;
                }
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException) { writeError = e; }
            Interlocked.Exchange(ref sendEndTicks, watch.Elapsed.Ticks);
        }) { IsBackground = true, Name = "BUG-026 sender" };

        var joiner = new Thread(() =>
        {
            sender.Join();
            reader.Join();
            done.SetResult();
        }) { IsBackground = true, Name = "BUG-026 join" };
        reader.Start();
        sender.Start();
        joiner.Start();
        await done.Task;
        var atBytes = Interlocked.Read(ref firstResponseAtBytes);
        var atTicks = Interlocked.Read(ref firstResponseTicks);
        return new(WebUtility.HtmlDecode(Encoding.UTF8.GetString(buffer.ToArray())), writeError, readError,
            TimeSpan.FromTicks(Interlocked.Read(ref sendEndTicks)), Interlocked.Read(ref bytesStarted),
            atBytes < 0 ? null : atBytes, atTicks < 0 ? null : TimeSpan.FromTicks(atTicks), maxLag, sendBlocked);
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
        // TASK-036 (ADR-005): script không còn nội tuyến; đọc đúng tệp mà trang nạp (/js/pages/arr-import.js).
        var script = Regex.Replace(await MSA.Analyzer.Tests.Task036.InlineCodeScanner.PageScriptAsync(client, html, "arr-import"), @"\s+", " ");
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
/// M31: trang nhập AR&amp;R với máy khách chậm. Tiến trình riêng để chạy song song với các test khác (gửi thân 10 giây).
/// </summary>
public sealed class Task029ArrSlowClientTests(WebAppFixture fixture, ITestOutputHelper output) : IClassFixture<WebAppFixture>
{
    /// <summary>
    /// Thời gian gửi thân theo lịch cố định (BUG-026). Chọn để có biên rõ ở cả hai phía:
    /// cách <see cref="UploadLimits.DrainTimeout"/> (30 giây, máy chủ có bộ chặn cắt kết nối nếu đọc bỏ quá hạn) 20 giây,
    /// và dài gấp đôi thời gian Kestrel đọc bỏ phần thân còn lại sau khi đã trả lời (5 giây) — điều kiện để mutant M31 làm máy khách bị cắt.
    /// </summary>
    internal static readonly TimeSpan SlowSendDuration = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Thân 16 MiB gửi chậm, phát đều trong <see cref="SlowSendDuration"/> (~1,7 MB/s). Có bộ chặn: thân được đọc bỏ hết (≤ 30 giây)
    /// rồi mới trả 413 tiếng Việt; máy khách gửi xong không bị cắt.
    /// Nếu bỏ bộ chặn ở trang AR&amp;R (mutant M31), hai dấu hiệu độc lập cùng làm test FAIL:
    /// (1) máy chủ trả lời ngay khi đọc form thất bại, trước khi máy khách gửi xong thân — kiểm bằng số byte đã gửi tại lúc nhận byte
    /// phản hồi đầu tiên, không phụ thuộc tốc độ máy; (2) sau khi trả lời, Kestrel chỉ đọc bỏ phần còn lại tối đa 5 giây rồi cắt kết nối,
    /// nên máy khách bị lỗi khi đang gửi.
    /// (Thân 9 MiB như test GR&amp;R không phân biệt được bằng dấu hiệu (2), vì phần còn lại chỉ 1 MiB, đọc bỏ kịp trong 5 giây.)
    /// <para>BUG-026: cách cũ ghi 256 khối, mỗi khối chờ cố định 48 ms, nên trễ của bộ định thời và của luồng khi máy bận cộng dồn
    /// (15,6–30,4 s trong 30 lượt của QC, 1 lượt vượt 30 s và bị máy chủ cắt đúng theo <see cref="UploadLimits.DrainTimeout"/>).
    /// Nay gửi theo lịch thời gian cố định trên luồng riêng (không qua thread pool): trễ không cộng dồn, thời gian gửi ≈ <see cref="SlowSendDuration"/>.
    /// Nếu máy quá tải tới mức vẫn gửi chậm gần <see cref="UploadLimits.DrainTimeout"/>, test vẫn FAIL (không bỏ qua), kèm thông điệp phân biệt
    /// "máy chủ cắt vì quá hạn đọc bỏ" với "máy chủ trả lời sớm/cắt sớm (bộ chặn không chạy)".</para>
    /// </summary>
    [Fact]
    public async Task ArrImport_SixteenMebibytes_SlowClient_StillReceives413VietnamesePage()
    {
        var app = fixture.App;
        var id = await DevFix027bHttpTests.CreateArrStudyAsync(app);
        const long length = 16 * 1024 * 1024;
        var head = $"POST /ARR/{id}/Import?handler=Preview HTTP/1.1\r\nHost: {app.BaseAddress.Authority}\r\n" + await app.CookieHeaderAsync() + // TASK-034
            $"Content-Type: multipart/form-data; boundary=msa\r\nContent-Length: {length}\r\nConnection: close\r\n\r\n";
        var result = await Task029Http.SendRawPacedAsync(app.BaseAddress, head, length, 64 * 1024,
            SlowSendDuration, TimeSpan.FromSeconds(30));
        var diagnostics = Describe(result, length);
        output.WriteLine(diagnostics);

        // Dấu hiệu (1): máy chủ có bộ chặn chỉ trả lời sau khi nhận hết thân, nên mọi byte thân đã được đưa vào socket trước đó.
        Assert.True(result.BytesStartedAtFirstResponseByte is null || result.BytesStartedAtFirstResponseByte == length,
            $"Máy chủ trả lời trước khi máy khách gửi hết thân (bộ chặn AR&R không đọc bỏ thân?). {diagnostics}");
        // Dấu hiệu (2): máy khách chậm không bị cắt khi đang gửi.
        Assert.True(result.WriteError is null,
            (result.SendTime >= UploadLimits.DrainTimeout - TimeSpan.FromSeconds(1)
                ? $"Kết nối bị cắt vì gửi thân chậm tới gần/vượt DrainTimeout {UploadLimits.DrainTimeout.TotalSeconds:F0} s (máy quá tải). "
                : "Kết nối bị cắt sớm khi đang gửi thân (bộ chặn AR&R không đọc bỏ thân?). ") + diagnostics);
        Assert.True(result.SendTime >= SlowSendDuration, $"Thân phải được gửi chậm trong ít nhất {SlowSendDuration.TotalSeconds:F0} s. {diagnostics}");
        Assert.Equal(length, result.BytesStarted);
        Assert.StartsWith("HTTP/1.1 413", result.Text);
        Assert.Contains("Dữ liệu gửi lên vượt giới hạn dung lượng", result.Text);
        Assert.Contains("lang=\"vi\"", result.Text);
    }

    private static string Describe(Task029Http.RawResult r, long length) =>
        string.Create(CultureInfo.InvariantCulture,
            $"Gửi {r.BytesStarted}/{length} B trong {r.SendTime.TotalSeconds:F1} s (lịch {SlowSendDuration.TotalSeconds:F0} s, DrainTimeout {UploadLimits.DrainTimeout.TotalSeconds:F0} s); " +
            $"byte phản hồi đầu tiên: {(r.FirstResponseByteTime is { } t ? string.Create(CultureInfo.InvariantCulture, $"{t.TotalSeconds:F1} s, khi đã gửi {r.BytesStartedAtFirstResponseByte} B") : "không có")}; " +
            $"trễ lớn nhất so với lịch {r.MaxLag.TotalSeconds:F2} s; tổng thời gian chặn trong Send {r.SendBlocked.TotalSeconds:F2} s; " +
            $"lỗi ghi: {r.WriteError?.Message ?? "không"}; lỗi đọc: {r.ReadError?.Message ?? "không"}.");
}

/// <summary>
/// M34: kết nối treo khi đọc bỏ. Tiến trình riêng để chạy song song (khoảng 30 giây, bằng thời hạn đọc bỏ của ADR-004).
/// </summary>
public sealed class Task029DrainTimeoutTests(WebAppFixture fixture, ITestOutputHelper output) : IClassFixture<WebAppFixture>
{
    /// <summary>
    /// BUG-036: thời hạn đọc bỏ do ADR-004 quy định ("đọc bỏ tối đa 30 s", "Không đổi"), viết cố định trong test,
    /// <b>không</b> đọc từ <see cref="UploadLimits.DrainTimeout"/> của sản phẩm (trước đây khoảng kỳ vọng dịch theo chính hằng số bị đổi,
    /// nên mutant Q26A 30 s → 12 s vẫn PASS).
    /// </summary>
    internal static readonly TimeSpan Adr004DrainTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Thời hạn chờ máy chủ cắt kết nối, gấp ba thời hạn đọc bỏ. Đủ rộng cho máy bão hòa CPU (QC đo tới 55 s với cách đo cũ),
    /// vẫn phân biệt rõ với M34 (bỏ giới hạn thời gian: kết nối còn mở hàng chục phút, tới khi tốc độ trung bình 1 MiB/t dưới 240 B/s).
    /// </summary>
    internal static readonly TimeSpan CloseDeadline = TimeSpan.FromSeconds(90);

    /// <summary>BUG-036: giữ giá trị đã quy định. Mutant đổi giá trị (Q26A 12 s, Q26B 8 s, nâng lên 60 s) đều FAIL ở đây.</summary>
    [Fact]
    public void DrainTimeout_IsThirtySeconds_AsSpecifiedByAdr004() =>
        Assert.Equal(TimeSpan.FromSeconds(30), UploadLimits.DrainTimeout);

    /// <summary>
    /// Khai báo 9 MiB nhưng chỉ gửi 1 MiB rồi ngừng (kết nối treo). Máy chủ phải tự cắt kết nối sau khoảng 30 giây (ADR-004),
    /// không trả trang lỗi và không giữ kết nối mãi. Tốc độ trung bình vẫn trên ngưỡng MinRequestBodyDataRate của Kestrel (240 B/s),
    /// nên chỉ giới hạn thời gian của bộ chặn cắt được kết nối (mutant M34 bỏ giới hạn này). Trong lúc đó trang khác vẫn phục vụ bình thường.
    /// <para>BUG-032 (DEV-FIX-027C): cách đo cũ chập chờn ở cả hai phía khi máy tải nặng. Nay:</para>
    /// <list type="bullet">
    /// <item>Cận dưới: đồng hồ bắt đầu <b>trước</b> khi gửi dòng đầu yêu cầu. Bộ hẹn giờ đọc bỏ của máy chủ chỉ chạy sau khi máy chủ nhận
    /// dòng đầu, nên khoảng đo luôn ≥ thời hạn thật của máy chủ, dù việc gửi 1 MiB bị trễ bao lâu (trước đây đồng hồ bắt đầu sau khi
    /// gửi xong 1 MiB, nên gửi chậm làm khoảng đo ngắn hơn 30 s). Cận dưới 29 s (30 s − 1 s) bắt Q26A (12 s), Q26B (8 s).</item>
    /// <item>Cận trên: chỉ yêu cầu kết nối bị cắt trước <see cref="CloseDeadline"/> (90 s). Gửi và chờ đóng chạy trên luồng riêng với socket
    /// đồng bộ (không qua thread pool của testhost), mốc đóng được ghi ngay trên luồng đó. Giá trị nâng lên (ví dụ 60 s) do
    /// <see cref="DrainTimeout_IsThirtySeconds_AsSpecifiedByAdr004"/> bắt, không dựa vào phép đo thời gian.</item>
    /// <item><c>GET /Dashboard</c> vẫn chạy trong lúc kết nối treo nhưng không còn ảnh hưởng mốc đo.</item>
    /// </list>
    /// </summary>
    [Fact]
    public async Task Upload_HangingConnection_IsClosedByServerAfterDrainTimeout()
    {
        var app = fixture.App;
        var id = await DevFix027bHttpTests.CreateGrrStudyAsync(app);
        var head = $"POST /GRR/{id}/Worksheet?handler=Preview HTTP/1.1\r\nHost: {app.BaseAddress.Authority}\r\n" + await app.CookieHeaderAsync() + // TASK-034
            $"Content-Type: multipart/form-data; boundary=msa\r\nContent-Length: {9 * 1024 * 1024}\r\n\r\n";
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(app.BaseAddress.Host, app.BaseAddress.Port);
        var socket = tcp.Client;
        socket.SendTimeout = 60_000;
        var result = new HangResult();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new Thread(() =>
        {
            var watch = Stopwatch.StartNew();
            try
            {
                socket.Send(Encoding.ASCII.GetBytes(head));
                foreach (var chunk in Task029Http.Filler(1024 * 1024)) socket.Send(chunk.Span);
                result.SentAt = watch.Elapsed;
                var read = new byte[8192];
                while (true)
                {
                    var remaining = CloseDeadline - watch.Elapsed;
                    if (remaining <= TimeSpan.Zero) break;
                    // Poll có thời hạn: không treo quá CloseDeadline nếu máy chủ không cắt (M34).
                    if (!socket.Poll((int)Math.Min(remaining.TotalMicroseconds, 500_000), SelectMode.SelectRead)) continue;
                    var n = socket.Receive(read);
                    if (n == 0) { result.ClosedAt = watch.Elapsed; break; }
                    result.Received += n;
                }
            }
            catch (SocketException e)
            {
                // Máy chủ hủy kết nối (RST) khi đang gửi hoặc đang chờ: cũng là "đã cắt".
                result.ClosedAt = watch.Elapsed;
                result.Error = e.SocketErrorCode.ToString();
            }
            done.SetResult();
        }) { IsBackground = true, Name = "M34 hanging client" };
        worker.Start();

        using (var client = app.CreateClient())
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/Dashboard")).StatusCode);
        await done.Task;

        var diagnostics = string.Create(CultureInfo.InvariantCulture,
            $"Gửi dòng đầu + 1 MiB xong sau {result.SentAt?.TotalSeconds:F2} s; kết nối bị cắt sau {result.ClosedAt?.TotalSeconds:F2} s " +
            $"(tính từ trước khi gửi dòng đầu; lỗi socket: {result.Error ?? "không"}); nhận {result.Received} B.");
        output.WriteLine(diagnostics);
        Assert.True(result.ClosedAt is not null, $"Máy chủ không cắt kết nối treo trong {CloseDeadline.TotalSeconds:F0} giây. {diagnostics}");
        Assert.True(result.ClosedAt >= Adr004DrainTimeout - TimeSpan.FromSeconds(1),
            $"Máy chủ cắt kết nối sớm hơn thời hạn đọc bỏ {Adr004DrainTimeout.TotalSeconds:F0} s của ADR-004. {diagnostics}");
        Assert.Equal(0, result.Received);
    }

    private sealed class HangResult
    {
        public TimeSpan? SentAt;
        public TimeSpan? ClosedAt;
        public long Received;
        public string? Error;
    }
}
