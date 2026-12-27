using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Tests.Http;
using MSA.Analyzer.Web.Hosting;

namespace MSA.Analyzer.Tests.Task034;

/// <summary>
/// TASK-034 (ADR-002 §4.7, §9 mục 13): giới hạn tần suất và đồng thời trên ứng dụng chạy thật với giá trị mặc định (hoặc giá trị nhỏ truyền
/// qua <c>RateLimiting:*</c>). Mỗi test một tiến trình ứng dụng riêng để bộ đếm không lẫn với hồi quy khác.
/// </summary>
public sealed class RateLimitHttpTests
{
    private const string TooMany = "Thao tác quá nhiều lần trong thời gian ngắn";

    private static HttpClient Anonymous(WebAppProcess app) => new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = true, CookieContainer = new CookieContainer() })
    { BaseAddress = app.BaseAddress, Timeout = TimeSpan.FromMinutes(2) };

    /// <param name="retryAfter">Giới hạn tần suất (cửa sổ cố định) có Retry-After; giới hạn đồng thời không có thời điểm thử lại xác định nên không gửi.</param>
    private static async Task Assert429(HttpResponseMessage response, bool retryAfter = true)
    {
        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        if (retryAfter) Assert.True(int.TryParse(Assert.Single(response.Headers.GetValues("Retry-After")), out var seconds) && seconds >= 1);
        else Assert.False(response.Headers.Contains("Retry-After"));
        Assert.Contains(TooMany, WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync()));
    }

    /// <summary>Đăng nhập: 10 lần / 5 phút / IP (mặc định); lần 11 trả 429 tiếng Việt kèm Retry-After, kể cả khi mật khẩu đúng.</summary>
    [Fact]
    public async Task Login_EleventhAttemptFromSameIp_Is429()
    {
        await using var app = await WebAppProcess.StartAsync(["--RateLimiting:LoginWindowSeconds", "300"]);
        await TestAuth.EnsureUserAsync(app.DatabasePath, TestUser.Engineer);
        using var client = Anonymous(app);
        for (var i = 1; i <= 10; i++)
        {
            using var response = await TestAuth.PostLoginAsync(client, "khong.co." + i, "mat-khau-sai-" + i);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        using (var limited = await TestAuth.PostLoginAsync(client, TestUser.Engineer.UserName, TestUser.Password))
        {
            await Assert429(limited);
            Assert.DoesNotContain(limited.Headers, h => h.Key == "Set-Cookie" && h.Value.Any(v => v.StartsWith("MSA.Auth=", StringComparison.Ordinal)));
        }
        // Trang đăng nhập (GET) vẫn mở được.
        using (var page = await client.GetAsync("/Account/Login")) Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        await Task.Delay(300);
        Assert.Contains("[2701]", await app.WaitForLogAsync("[2701]"));
        Assert.Contains("RateLimit", await app.WaitForLogAsync("RateLimit"));
    }

    /// <summary>Giới hạn chung theo người dùng: vượt thì 429; người khác, <c>/healthz</c> và tệp tĩnh không bị ảnh hưởng.</summary>
    [Fact]
    public async Task Global_PerUserLimit_Is429_OtherUsersHealthAndStaticUnaffected()
    {
        await using var app = await WebAppProcess.StartAsync(["--RateLimiting:GlobalPermitsPerMinute", "15"]);
        using var engineer = app.CreateClient(TestUser.Engineer);
        using var viewer = app.CreateClient(TestUser.Viewer);
        using (var first = await viewer.GetAsync("/Studies")) Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var ok = 0;
        HttpResponseMessage? limited = null;
        for (var i = 0; i < 20 && limited is null; i++)
        {
            var response = await engineer.GetAsync("/Studies");
            if (response.StatusCode == HttpStatusCode.OK) { ok++; response.Dispose(); }
            else limited = response;
        }
        Assert.NotNull(limited);
        using (limited) await Assert429(limited);
        Assert.InRange(ok, 1, 15);
        using (var other = await viewer.GetAsync("/Studies")) Assert.Equal(HttpStatusCode.OK, other.StatusCode);
        foreach (var url in new[] { "/healthz", "/css/site.css" })
            using (var response = await engineer.GetAsync(url)) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>Tải lên: 1 yêu cầu xem trước đồng thời / người (mặc định); người khác không bị chặn. 20 lần / phút / người.</summary>
    [Fact]
    public async Task Upload_ConcurrencyOnePerUser_AndPermitsPerMinute()
    {
        await using var app = await WebAppProcess.StartAsync(["--RateLimiting:UploadPermitsPerMinute", "4"]);
        var id = await DevFix027bHttpTests.CreateGrrStudyAsync(app);
        using var engineer = app.CreateClient(TestUser.Engineer);
        using var second = app.CreateClient(new TestUser("kysu.hai", Roles.MsaEngineer));
        var html = await engineer.GetStringAsync($"/GRR/{id}/Worksheet");
        MultipartFormDataContent Upload() => new()
        {
            { new StringContent(WebAppProcess.Antiforgery(html)), "__RequestVerificationToken" },
            { new StringContent(WebAppProcess.StudyToken(html)), "Token" },
            { new ByteArrayContent(Encoding.UTF8.GetBytes("Part,Operator,Trial,Measurement\nP01,OP01,1,6.25\n")), "ImportFile", "nhap.csv" }
        };
        var secondHtml = await second.GetStringAsync($"/GRR/{id}/Worksheet");
        // Yêu cầu đang chạy: header + một phần thân (máy chủ chờ phần còn lại khi đọc form).
        using (var held = await HeldRequest.OpenAsync(app, $"/GRR/{id}/Worksheet?handler=Preview", await app.CookieHeaderAsync(TestUser.Engineer),
                   "multipart/form-data; boundary=msa", 4096, "--msa\r\n"))
        {
            await Task.Delay(500);
            using (var blocked = await engineer.PostAsync($"/GRR/{id}/Worksheet?handler=Preview", Upload())) await Assert429(blocked, retryAfter: false);
            var other = new MultipartFormDataContent
            {
                { new StringContent(WebAppProcess.Antiforgery(secondHtml)), "__RequestVerificationToken" },
                { new StringContent(WebAppProcess.StudyToken(secondHtml)), "Token" },
                { new ByteArrayContent(Encoding.UTF8.GetBytes("Part,Operator,Trial,Measurement\nP01,OP01,1,6.25\n")), "ImportFile", "nhap.csv" }
            };
            using (var allowed = await second.PostAsync($"/GRR/{id}/Worksheet?handler=Preview", other)) Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        }
        await Task.Delay(500);
        // Giới hạn tần suất 4 / phút: lượt giữ ở trên và lượt bị 429 đã tính (lượt bị từ chối đồng thời vẫn lấy một lượt tần suất).
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 4; i++)
        {
            using var response = await engineer.PostAsync($"/GRR/{id}/Worksheet?handler=Preview", Upload());
            statuses.Add(response.StatusCode);
            if (response.StatusCode == HttpStatusCode.TooManyRequests) { await Assert429(response); break; }
        }
        Assert.Equal(HttpStatusCode.TooManyRequests, statuses[^1]);
        Assert.Contains(HttpStatusCode.OK, statuses);
    }

    /// <summary>Phân tích: 1 yêu cầu đồng thời / người (mặc định).</summary>
    [Fact]
    public async Task Analysis_ConcurrencyOnePerUser()
    {
        await using var app = await WebAppProcess.StartAsync(["--RateLimiting:AnalysisConcurrencyPerUser", "1"]);
        var id = await DevFix027bHttpTests.CreateGrrStudyAsync(app);
        using var engineer = app.CreateClient(TestUser.Engineer);
        var html = await engineer.GetStringAsync($"/GRR/{id}/Worksheet");
        var cookie = await app.CookieHeaderAsync(TestUser.Engineer);
        Task<HttpResponseMessage> Analyze() => engineer.PostAsync($"/GRR/{id}/Worksheet?handler=Analyze", new FormUrlEncodedContent([
            new("__RequestVerificationToken", WebAppProcess.Antiforgery(html)), new("Token", WebAppProcess.StudyToken(html)), new("DatasetVersion", "0")]));
        // DEV-FIX-076 (BUG-080): chờ yêu cầu giữ chỗ lấy chỗ bằng tín hiệu của máy chủ (429 của lượt dò), không bằng Task.Delay(500).
        using (var held = await ConcurrencyLimitProbe.HoldAsync(() => HeldRequest.OpenAsync(app, $"/GRR/{id}/Worksheet?handler=Analyze", cookie,
                   "application/x-www-form-urlencoded", 2048, "Token="), Analyze))
        {
            using var blocked = await Analyze();
            await Assert429(blocked, retryAfter: false);
        }
        using var again = await ConcurrencyLimitProbe.UntilNotLimitedAsync(Analyze);
        Assert.NotEqual(HttpStatusCode.TooManyRequests, again.StatusCode);
    }

    /// <summary>
    /// Đọc bỏ thân quá cỡ: tối đa 4 lượt đồng thời toàn máy chủ (mặc định). 4 lượt đang đọc bỏ (thân 9 MiB gửi dở) thì lượt thứ 5 nhận 413
    /// ngay kèm <c>Connection: close</c>, không đọc bỏ.
    /// </summary>
    [Fact]
    public async Task OversizedUpload_FifthConcurrentDrain_Is413Immediately()
    {
        await using var app = await WebAppProcess.StartAsync(["--RateLimiting:UploadConcurrencyPerUser", "10"]);
        var id = await DevFix027bHttpTests.CreateGrrStudyAsync(app);
        var cookie = await app.CookieHeaderAsync(TestUser.Engineer);
        var path = $"/GRR/{id}/Worksheet?handler=Preview";
        var held = new List<HeldRequest>();
        try
        {
            for (var i = 0; i < 4; i++)
                held.Add(await HeldRequest.OpenAsync(app, path, cookie, "multipart/form-data; boundary=msa", 9 * 1024 * 1024, "--msa\r\n" + new string('x', 64 * 1024)));
            await Task.Delay(800);
            foreach (var h in held) Assert.False(h.HasResponse, "Lượt đọc bỏ chưa xong thì chưa có phản hồi.");
            var watch = Stopwatch.StartNew();
            var (text, _) = await OversizedUploadClient.SendAsync(app.BaseAddress.Host, app.BaseAddress.Port, app.BaseAddress.Authority, path,
                9 * 1024 * 1024, extraHeaders: cookie);
            watch.Stop();
            Assert.StartsWith("HTTP/1.1 413", text);
            Assert.Contains("Connection: close", text, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("vượt giới hạn dung lượng", WebUtility.HtmlDecode(text));
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), watch.Elapsed.ToString());
        }
        finally
        {
            foreach (var h in held) h.Dispose();
        }
    }
}

/// <summary>Yêu cầu HTTP/1.1 thô gửi header và một phần thân rồi giữ kết nối (máy chủ đang chờ phần còn lại).</summary>
internal sealed class HeldRequest : IDisposable
{
    private readonly TcpClient tcp;
    private readonly NetworkStream stream;
    private readonly Task reader;
    private volatile bool hasResponse;
    public bool HasResponse => hasResponse;

    private HeldRequest(TcpClient tcp)
    {
        this.tcp = tcp;
        stream = tcp.GetStream();
        reader = Task.Run(async () =>
        {
            var buffer = new byte[1024];
            try { if (await stream.ReadAsync(buffer) > 0) hasResponse = true; }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
        });
    }

    public static async Task<HeldRequest> OpenAsync(WebAppProcess app, string path, string cookieHeader, string contentType, long contentLength, string partialBody)
    {
        var tcp = new TcpClient();
        await tcp.ConnectAsync(app.BaseAddress.Host, app.BaseAddress.Port);
        var request = new HeldRequest(tcp);
        var head = $"POST {path} HTTP/1.1\r\nHost: {app.BaseAddress.Authority}\r\n{cookieHeader}Content-Type: {contentType}\r\nContent-Length: {contentLength}\r\n\r\n";
        await request.stream.WriteAsync(Encoding.ASCII.GetBytes(head + partialBody));
        await request.stream.FlushAsync();
        return request;
    }

    public void Dispose()
    {
        tcp.Client.LingerState = new LingerOption(true, 0);
        tcp.Dispose();
        try { reader.Wait(TimeSpan.FromSeconds(5)); } catch (AggregateException) { }
    }
}

/// <summary>
/// DEV-FIX-076 (BUG-080): chờ trạng thái của bộ giới hạn đồng thời bằng tín hiệu từ chính máy chủ, không bằng thời gian cố định.
/// Trước đây test chờ <c>Task.Delay(500)</c> rồi coi như yêu cầu giữ chỗ đã lấy chỗ (và sau khi đóng thì chỗ đã nhả); khi thread pool của tiến trình web
/// bị chiếm, 500 ms không đủ và yêu cầu đáng lẽ bị chặn lại được phục vụ (FAIL giả). Nay:
/// <list type="bullet">
/// <item><see cref="HoldAsync"/>: mở yêu cầu giữ chỗ rồi gửi yêu cầu dò tới khi nhận <b>429 của giới hạn đồng thời</b> (không có <c>Retry-After</c>; 429 của
/// giới hạn tần suất có <c>Retry-After</c>). Yêu cầu dò tuần tự, nên 429 chỉ có thể do yêu cầu giữ chỗ. Nếu một lượt dò lấy chỗ trước và yêu cầu giữ chỗ
/// nhận phản hồi (bị từ chối), đóng nó và thử lại — không bỏ qua khẳng định nào. TASK-046: trước lượt dò đầu của mỗi lần thử chờ tăng dần (250 ms, 500 ms,
/// 1 s, 2 s, 4 s) để yêu cầu giữ chỗ (kết nối mới) đi trước lượt dò (kết nối sẵn có); gửi dò ngay thì dưới tải lượt dò có thể thắng cả 5 lần. Thời gian chờ
/// chỉ giảm tranh chấp, kết luận vẫn chỉ dựa vào 429 của máy chủ.</item>
/// <item><see cref="UntilNotLimitedAsync"/>: sau khi đóng yêu cầu giữ chỗ, gửi lại tới khi không còn 429 (chỗ đã nhả).</item>
/// </list>
/// Mỗi vòng có hạn mức 2 phút; hết hạn thì FAIL kèm danh sách mã trạng thái.
/// </summary>
internal static class ConcurrencyLimitProbe
{
    private static readonly TimeSpan Deadline = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(250);
    private const int Attempts = 5;

    public static bool IsConcurrencyLimited(HttpResponseMessage response) =>
        response.StatusCode == HttpStatusCode.TooManyRequests && !response.Headers.Contains("Retry-After");

    public static async Task<HeldRequest> HoldAsync(Func<Task<HeldRequest>> open, Func<Task<HttpResponseMessage>> probe)
    {
        var history = new List<string>();
        for (var attempt = 1; attempt <= Attempts; attempt++)
        {
            var held = await open();
            await Task.Delay(Interval * (1 << (attempt - 1)));
            var deadline = Environment.TickCount64 + (long)Deadline.TotalMilliseconds;
            while (!held.HasResponse)
            {
                using (var response = await probe())
                {
                    if (IsConcurrencyLimited(response) && !held.HasResponse) return held;
                    history.Add($"{attempt}:{(int)response.StatusCode}");
                }
                Assert.True(Environment.TickCount64 < deadline, "Yêu cầu giữ chỗ không lấy được chỗ của bộ giới hạn đồng thời: " + string.Join(" ", history));
                await Task.Delay(Interval);
            }
            history.Add($"{attempt}:giữ-chỗ-bị-từ-chối");
            held.Dispose();
        }
        Assert.Fail("Yêu cầu giữ chỗ bị lượt dò chiếm chỗ ở cả " + Attempts + " lần: " + string.Join(" ", history));
        throw new InvalidOperationException("Không tới được.");
    }

    public static async Task<HttpResponseMessage> UntilNotLimitedAsync(Func<Task<HttpResponseMessage>> send)
    {
        var deadline = Environment.TickCount64 + (long)Deadline.TotalMilliseconds;
        while (true)
        {
            var response = await send();
            if (!IsConcurrencyLimited(response)) return response;
            response.Dispose();
            Assert.True(Environment.TickCount64 < deadline, "Chỗ của bộ giới hạn đồng thời không được nhả sau khi yêu cầu giữ chỗ đóng.");
            await Task.Delay(Interval);
        }
    }
}

/// <summary>TASK-034: kiểm phân loại, khóa phân vùng, cấu hình và số chỗ đọc bỏ (không cần tiến trình ứng dụng).</summary>
public sealed class RateLimitUnitTests
{
    private static HttpContext Context(string method, string? page, string? handler)
    {
        var http = new DefaultHttpContext();
        http.Request.Method = method;
        if (handler is not null) http.Request.QueryString = new QueryString("?handler=" + handler);
        if (page is not null)
            http.SetEndpoint(new Endpoint(null, new EndpointMetadataCollection(new Microsoft.AspNetCore.Mvc.RazorPages.CompiledPageActionDescriptor { ViewEnginePath = page }), page));
        return http;
    }

    [Theory]
    [InlineData("POST", "/Account/Login", null, RateLimitedOperation.Login)]
    [InlineData("GET", "/Account/Login", null, RateLimitedOperation.None)]
    [InlineData("POST", "/GRR/Worksheet", "Preview", RateLimitedOperation.Upload)]
    [InlineData("POST", "/GRR/Worksheet", "preview", RateLimitedOperation.Upload)]
    [InlineData("POST", "/ARR/Import", "Preview", RateLimitedOperation.Upload)]
    [InlineData("POST", "/GRR/Worksheet", "Analyze", RateLimitedOperation.Analysis)]
    [InlineData("POST", "/ARR/Worksheet", "Analyze", RateLimitedOperation.Analysis)]
    [InlineData("POST", "/GRR/Worksheet", "Save", RateLimitedOperation.None)]
    [InlineData("POST", "/ARR/Worksheet", null, RateLimitedOperation.None)]
    [InlineData("POST", "/ARR/Import", "Confirm", RateLimitedOperation.None)]
    [InlineData("POST", "/Studies/Index", "Preview", RateLimitedOperation.None)]
    [InlineData("POST", null, "Preview", RateLimitedOperation.None)]
    public void Classify_ByRoutedPageAndHandler(string method, string? page, string? handler, RateLimitedOperation expected) =>
        Assert.Equal(expected, AnalyzerRateLimiting.Classify(Context(method, page, handler)));

    [Fact]
    public void PartitionKey_UserIdWhenSignedIn_ElseIp()
    {
        var http = new DefaultHttpContext();
        http.Connection.RemoteIpAddress = IPAddress.Parse("10.1.2.3");
        Assert.Equal("ip:10.1.2.3", AnalyzerRateLimiting.PartitionKey(http));
        http.User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
            [new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier, "u-1")], "test"));
        Assert.Equal("u:u-1", AnalyzerRateLimiting.PartitionKey(http));
    }

    [Fact]
    public void Settings_DefaultsMatchAdr()
    {
        var s = RateLimitSettings.Read(new ConfigurationBuilder().Build());
        Assert.Equal((10, 300, 1, 20, 1, 300, 4), (s.LoginPermitLimit, s.LoginWindowSeconds, s.UploadConcurrencyPerUser, s.UploadPermitsPerMinute,
            s.AnalysisConcurrencyPerUser, s.GlobalPermitsPerMinute, s.DrainConcurrency));
    }

    [Theory]
    [InlineData("LoginPermitLimit", "0")]
    [InlineData("UploadPermitsPerMinute", "-1")]
    [InlineData("GlobalPermitsPerMinute", "abc")]
    [InlineData("DrainConcurrency", "1001")]
    [InlineData("LoginWindowSeconds", "1.5")]
    public void Settings_InvalidValue_StopsStartupWithKeyName(string key, string value)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["RateLimiting:" + key] = value }).Build();
        var e = Assert.Throws<InvalidOperationException>(() => RateLimitSettings.Read(configuration));
        Assert.Contains("RateLimiting:" + key, e.Message);
    }

    [Fact]
    public void DrainSlots_CapacityIsShared_AndReleasedOnExit()
    {
        var slots = new UploadDrainSlots(4);
        Assert.All(Enumerable.Range(0, 4), _ => Assert.True(slots.TryEnter()));
        Assert.False(slots.TryEnter());
        Assert.Equal(4, slots.InUse);
        slots.Exit();
        Assert.True(slots.TryEnter());
        Assert.False(slots.TryEnter());
        Parallel.For(0, 4, _ => slots.Exit());
        Assert.Equal(0, slots.InUse);
        var winners = 0;
        Parallel.For(0, 64, _ => { if (slots.TryEnter()) Interlocked.Increment(ref winners); });
        Assert.Equal(4, winners);
    }
}
