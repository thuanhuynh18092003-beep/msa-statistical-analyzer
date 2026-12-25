using Microsoft.Extensions.Configuration;
using System.Net;
using System.Security.AccessControl;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Tests.Http;
using MSA.Analyzer.Web.Hosting;

namespace MSA.Analyzer.Tests.Task032;

/// <summary>
/// TASK-032 (ADR-004 §9 mục 2, 3, 5 phần ứng dụng, 7): log tệp Serilog, Data Protection bền vững qua khởi động lại, HTTPS/HSTS/cookie Secure,
/// <c>https_port</c>, <c>/healthz</c>. Mỗi test chạy ứng dụng thật (Kestrel, Production) với CSDL/thư mục tạm cô lập.
/// </summary>
public sealed partial class DeploymentHttpTests
{
    // ---------- ADR-004 §9.7: /healthz ----------

    [Fact]
    public async Task Healthz_Returns200Healthy_OnlyGetHead_NoCache_NoDetails()
    {
        await using var app = await WebAppProcess.StartAsync();
        using var client = app.CreateClient();
        using (var response = await client.GetAsync("/healthz"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("Healthy", await response.Content.ReadAsStringAsync());
            Assert.Equal("text/plain", response.Content.Headers.ContentType?.MediaType);
            Assert.True(response.Headers.CacheControl?.NoStore, "Phản hồi /healthz không được lưu đệm.");
            Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        }
        using (var head = await client.SendAsync(new HttpRequestMessage(HttpMethod.Head, "/healthz")))
            Assert.Equal(HttpStatusCode.OK, head.StatusCode);
        using (var post = await client.PostAsync("/healthz", new StringContent("")))
            Assert.Equal(HttpStatusCode.MethodNotAllowed, post.StatusCode);
        // AllowedHosts vẫn áp dụng (giám sát phải dùng tên máy chủ hợp lệ).
        using var evil = new HttpRequestMessage(HttpMethod.Get, "/healthz");
        evil.Headers.Host = "evil.example";
        using (var response = await client.SendAsync(evil)) Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Healthz_Returns503_WhenLogDirectoryNotWritable_OrDatabaseCannotBeOpened_ThenRecovers()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var temp = new Task032Support.TempDir();
        var logs = Directory.CreateDirectory(temp.Combine("logs"));
        var database = temp.Combine("db", "health.db");
        await using var app = await WebAppProcess.StartAsync(["--Logging:File:Path", Path.Combine(logs.FullName, "msa-.log")],
            connectionString: $"Data Source={database}");
        using var client = app.CreateClient();
        Assert.Equal("Healthy", await client.GetStringAsync("/healthz"));

        // Khóa quyền tạo tệp trong thư mục log (tệp log đang mở vẫn ghi được, nhưng thư mục không ghi được tệp mới).
        using (new Task032Support.DenyAccess(logs, FileSystemRights.CreateFiles | FileSystemRights.WriteData))
        using (var response = await client.GetAsync("/healthz"))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            var body = await response.Content.ReadAsStringAsync();
            Assert.Equal("Unhealthy", body);
        }
        Assert.Equal("Healthy", await client.GetStringAsync("/healthz"));

        // Khóa quyền đọc tệp CSDL đối với kết nối mới (kết nối đang mở của ứng dụng không bị ảnh hưởng).
        using (new Task032Support.DenyAccess(new FileInfo(database), FileSystemRights.ReadData))
        using (var response = await client.GetAsync("/healthz"))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Equal("Unhealthy", await response.Content.ReadAsStringAsync());
        }
        Assert.Equal("Healthy", await client.GetStringAsync("/healthz"));
        Assert.DoesNotContain("Unhandled", app.Log);
    }

    [Fact]
    public async Task DatabaseHealthCheck_MissingFile_IsUnhealthy_AndDoesNotCreateFile()
    {
        using var temp = new Task032Support.TempDir();
        var missing = temp.Combine("khong-co.db");
        var configuration = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:AnalyzerDatabase"] = $"Data Source={missing}" }).Build();
        var check = (Microsoft.Extensions.Diagnostics.HealthChecks.IHealthCheck)Activator.CreateInstance(
            typeof(HealthEndpoints).Assembly.GetType("MSA.Analyzer.Web.Hosting.DatabaseHealthCheck")!, configuration)!;
        var result = await check.CheckHealthAsync(new());
        Assert.Equal(Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Unhealthy, result.Status);
        Assert.False(File.Exists(missing), "Health check không được tạo CSDL rỗng.");
    }

    // ---------- ADR-004 §9.3 (Kestrel thay IIS recycle): Data Protection bền vững ----------

    [Fact]
    public async Task FormOpenedBeforeRestart_PostsSuccessfully_WithPersistentKeys_AndFailsWithOtherKeys()
    {
        using var temp = new Task032Support.TempDir();
        var database = temp.Combine("db", "dp.db");
        var keys = temp.Combine("keys");
        var cookies = new CookieContainer();
        string antiforgery, token, url;
        Guid id;
        await using (var first = await WebAppProcess.StartAsync(["--DataProtection:KeysPath", keys], connectionString: $"Data Source={database}"))
        {
            await using (var db = Context(database))
                id = await new MSA.Analyzer.Infrastructure.Services.StudyService(db).CreateAsync(Task031.Task031Db.GrrRequest("T032-DP"));
            using var client = Client(first.BaseAddress, cookies);
            // TASK-034: đăng nhập (cookie MSA.Auth cũng được bảo vệ bằng Data Protection, chép sang các lần khởi động sau).
            await Task034.TestAuth.EnsureUserAsync(first.DatabasePath, Task034.TestUser.Engineer);
            using (var login = await Task034.TestAuth.PostLoginAsync(client, Task034.TestUser.Engineer.UserName, Task034.TestUser.Password))
                Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
            url = $"/GRR/{id}/Worksheet";
            var html = await client.GetStringAsync(url);
            (antiforgery, token) = (WebAppProcess.Antiforgery(html), WebAppProcess.StudyToken(html));
            Assert.NotEmpty(Directory.GetFiles(keys, "key-*.xml"));
            // ADR-004 §4.4: khóa được mã hóa (DPAPI) khi lưu trên Windows.
            if (OperatingSystem.IsWindows())
                Assert.Contains("encryptedSecret", await File.ReadAllTextAsync(Directory.GetFiles(keys, "key-*.xml")[0]));
            Assert.DoesNotContain("DataProtection:KeysPath", first.Log);
        }

        // Thư mục khóa khác (mô phỏng khóa chỉ nằm trong bộ nhớ bị mất khi recycle): form đã mở bị từ chối. TASK-034: cookie đăng nhập cũng
        // không giải mã được nên yêu cầu là ẩn danh và bị chuyển về đăng nhập (302) trước bước kiểm antiforgery (trước TASK-034: 400).
        await using (var other = await WebAppProcess.StartAsync(["--DataProtection:KeysPath", temp.Combine("other-keys")],
                         connectionString: $"Data Source={database}"))
        {
            using var client = Client(other.BaseAddress, CopyCookies(cookies, other.BaseAddress));
            using var response = await client.PostAsync(url + "?handler=Save", Save(antiforgery, token));
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.Contains("/Account/Login", response.Headers.Location!.OriginalString);
        }
        await using (var db = Context(database)) Assert.Equal(0, await db.GrrObservations.CountAsync(x => x.StudyId == id));

        // Cùng thư mục khóa sau khi khởi động lại, từ content root khác (như đổi sang releases\<phiên bản mới>; cần SetApplicationName cố định):
        // gửi form đã mở trước đó thành công.
        var release = Directory.CreateDirectory(temp.Combine("releases", "v2")).FullName;
        await using (var second = await WebAppProcess.StartAsync(["--DataProtection:KeysPath", keys, "--contentRoot", release],
                         connectionString: $"Data Source={database}"))
        {
            using var client = Client(second.BaseAddress, CopyCookies(cookies, second.BaseAddress));
            using var response = await client.PostAsync(url + "?handler=Save", Save(antiforgery, token));
            Assert.True(response.StatusCode == HttpStatusCode.Redirect, $"HTTP {(int)response.StatusCode}\n{second.Log}");
            Assert.DoesNotContain("/Account/Login", response.Headers.Location!.OriginalString); // TASK-034: phiên đăng nhập còn hiệu lực
        }
        await using (var db = Context(database)) Assert.Equal(8, await db.GrrObservations.CountAsync(x => x.StudyId == id));
    }

    private static FormUrlEncodedContent Save(string antiforgery, string token)
    {
        var form = new List<KeyValuePair<string, string>> { new("__RequestVerificationToken", antiforgery), new("WorksheetMarker", "complete"), new("Token", token) };
        for (var i = 0; i < 8; i++) form.Add(new($"Measurements[{i}]", (10.5m + i).ToString(System.Globalization.CultureInfo.InvariantCulture)));
        return new(form);
    }

    private static HttpClient Client(Uri baseAddress, CookieContainer cookies) =>
        new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = true, CookieContainer = cookies }) { BaseAddress = baseAddress };

    /// <summary>Cookie gắn với host:cổng của ứng dụng trước; chép sang địa chỉ (cổng) mới như trình duyệt giữ cookie qua lần khởi động lại.</summary>
    private static CookieContainer CopyCookies(CookieContainer from, Uri to)
    {
        var copy = new CookieContainer();
        foreach (Cookie cookie in from.GetAllCookies()) copy.Add(to, new Cookie(cookie.Name, cookie.Value, "/"));
        return copy;
    }

    private static AnalyzerDbContext Context(string database) =>
        new(new DbContextOptionsBuilder<AnalyzerDbContext>().UseSqlite($"Data Source={database};Pooling=False").Options);

    // ---------- Cảnh báo cấu hình thiếu, cấu hình sai ----------

    [Fact]
    public async Task Production_WithoutKeysPathOrLogFile_LogsVietnameseWarnings_AndInvalidValueStopsStartup()
    {
        await using (var app = await WebAppProcess.StartAsync())
        {
            Assert.Contains($"warn: {Program.DeploymentLogCategory}", await app.WaitForLogAsync($"warn: {Program.DeploymentLogCategory}"));
            Assert.Contains("Chưa cấu hình DataProtection:KeysPath: khóa Data Protection nằm trong hồ sơ người dùng", await app.WaitForLogAsync("Chưa cấu hình DataProtection:KeysPath: khóa Data Protection nằm trong hồ sơ người dùng"));
            Assert.Contains("Chưa cấu hình Logging:File:Path: nhật ký chỉ ghi ra console và Windows Event Log", await app.WaitForLogAsync("Chưa cấu hình Logging:File:Path: nhật ký chỉ ghi ra console và Windows Event Log"));
        }
        foreach (var (key, value, rule) in new[]
                 {
                     ("Hsts:MaxAgeDays", "0", "phải là số nguyên dương"),
                     ("Cookies:SecurePolicy", "None", "phải là SameAsRequest hoặc Always"),
                     ("Logging:File:RetainedDays", "-5", "phải là số nguyên dương"),
                     ("DataProtection:ProtectKeysWithDpapi", "co", "phải là true hoặc false")
                 })
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => WebAppProcess.StartAsync([$"--{key}", value]));
            Assert.Contains($"Cấu hình '{key}' = '{value}' không hợp lệ: {rule}.", error.Message);
        }
    }

    // ---------- ADR-004 §9.2: log tệp Serilog ----------

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3}Z \[(VRB|DBG|INF|WRN|ERR|FTL)\] \S+ ")]
    private static partial Regex LogLine();

    [GeneratedRegex(@"CorrelationId=00-[0-9a-f]{32}-[0-9a-f]{16}-0[0-9a-f]")]
    private static partial Regex Correlation();

    [Fact]
    public async Task FileLog_IsUtf8WithoutBom_RollsBySize_KeepsNinetyDays_AndHasNoMeasurementValues()
    {
        using var temp = new Task032Support.TempDir();
        var logs = Directory.CreateDirectory(temp.Combine("logs")).FullName;
        var today = DateTime.Now.Date;
        var expired = Path.Combine(logs, $"msa-{today.AddDays(-120):yyyyMMdd}.log");
        var kept = Path.Combine(logs, $"msa-{today.AddDays(-10):yyyyMMdd}.log");
        await File.WriteAllTextAsync(expired, "cũ\n");
        await File.WriteAllTextAsync(kept, "còn hạn\n");

        await using var app = await WebAppProcess.StartAsync(["--Logging:File:Path", Path.Combine(logs, "msa-.log"),
            "--Logging:File:FileSizeLimitBytes", "512"]);
        var id = await DevFix027bHttpTests.CreateGrrStudyAsync(app, 2, 2, 2);
        using var client = app.CreateClient();
        var html = await client.GetStringAsync($"/GRR/{id}/Worksheet");
        var (af, token) = (WebAppProcess.Antiforgery(html), WebAppProcess.StudyToken(html));
        // Lưu giá trị đo dễ nhận diện, rồi một yêu cầu bị từ chối (Warning có CorrelationId, ứng dụng ghi trong yêu cầu).
        var fields = new List<KeyValuePair<string, string>> { new("__RequestVerificationToken", af), new("WorksheetMarker", "complete"), new("Token", token) };
        for (var i = 0; i < 8; i++) fields.Add(new($"Measurements[{i}]", "4242.4242"));
        using (var r = await client.PostAsync($"/GRR/{id}/Worksheet?handler=Save", new FormUrlEncodedContent(fields)))
            Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        var tooMany = new List<KeyValuePair<string, string>>(fields);
        for (var i = 8; i < 10_040; i++) tooMany.Add(new($"Measurements[{i}]", "5353.5353"));
        using (var r = await client.PostAsync($"/GRR/{id}/Worksheet?handler=Validate", new FormUrlEncodedContent(tooMany)))
            Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        for (var i = 0; i < 20; i++) using (await client.GetAsync($"/khong-ton-tai-{i}")) { }

        string[] files = [];
        string all = "";
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            files = Directory.GetFiles(logs, "msa-*.log").Where(f => f != kept).Order(StringComparer.Ordinal).ToArray();
            all = string.Concat(files.Select(ReadShared));
            if (all.Contains("RequestLimitLogger")) break;
            await Task.Delay(200);
        }
        // Xoay vòng theo kích thước: nhiều tệp trong ngày, tệp sau có hậu tố _001, _002…
        Assert.True(files.Length >= 2, $"Phải có ít nhất 2 tệp log sau khi vượt 512 B (có {files.Length}).");
        Assert.Contains(files, f => Regex.IsMatch(Path.GetFileName(f), $@"^msa-{today:yyyyMMdd}_\d{{3}}\.log$"));
        // Giữ 90 ngày: tệp 120 ngày trước bị xóa khi mở tệp mới, tệp 10 ngày trước còn.
        Assert.False(File.Exists(expired), "Tệp log quá 90 ngày phải bị xóa.");
        Assert.True(File.Exists(kept), "Tệp log trong 90 ngày phải được giữ.");

        foreach (var file in files)
        {
            var bytes = await ReadBytesShared(file);
            Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, $"{file} có BOM.");
            new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes); // ném lỗi nếu không phải UTF-8 hợp lệ
            foreach (var line in Encoding.UTF8.GetString(bytes).Split('\n').Where(l => l.Length > 0 && !l.StartsWith(' ') && !l.StartsWith('\t')))
                if (!line.StartsWith("   ", StringComparison.Ordinal) && Regex.IsMatch(line, @"^\d{4}-"))
                    Assert.Matches(LogLine(), line);
        }
        // Tiếng Việt có dấu đọc đúng bằng UTF-8.
        Assert.Contains("Chưa cấu hình DataProtection:KeysPath: khóa Data Protection nằm trong hồ sơ người dùng", all);
        Assert.Contains("[WRN] MSA.Analyzer.Web.Hosting.Deployment", all);
        // Có CorrelationId (= "Mã yêu cầu" trên trang lỗi) và EventId trên dòng log trong yêu cầu.
        var limit = all.Split('\n').Single(l => l.Contains("MSA.Analyzer.Web.Hosting.RequestLimitLogger"));
        Assert.Matches(Correlation(), limit);
        Assert.Contains("Id: 2701", limit);
        // Không ghi giá trị đo, tên trường đo; mức theo Logging:LogLevel (EF Core Warning: không có câu SQL, không có DBG).
        Assert.DoesNotContain("4242.4242", all);
        Assert.DoesNotContain("5353.5353", all);
        Assert.DoesNotContain("Measurements[", all);
        Assert.DoesNotContain("Executed DbCommand", all);
        Assert.DoesNotContain("[DBG]", all);
        Assert.DoesNotContain("__RequestVerificationToken", all);
        // Console vẫn ghi như trước (BUG-019).
        Assert.Contains("RequestLimitLogger[2701]", await app.WaitForLogAsync("RequestLimitLogger[2701]"));
    }

    private static string ReadShared(string path) => Encoding.UTF8.GetString(ReadBytesShared(path).GetAwaiter().GetResult());

    private static async Task<byte[]> ReadBytesShared(string path)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer);
        return buffer.ToArray();
    }

    // ---------- ADR-004 §4.3, §9.5 (phần ứng dụng, Kestrel + chứng chỉ thử): HTTPS, HSTS, https_port, cookie Secure ----------

    [Fact]
    public async Task Https_SendsHsts_OneDay_NoSubdomains_RedirectsToHttpsPort_AndSecureCookies()
    {
        using var temp = new Task032Support.TempDir();
        var (pfx, password, thumbprint) = Task032Support.CreateTestCertificate(temp.Path);
        var httpsPort = Task032Support.FreeTcpPort();
        await using var app = await WebAppProcess.StartAsync([
            "--urls", $"https://127.0.0.1:{httpsPort};http://127.0.0.1:0",
            "--Kestrel:Certificates:Default:Path", pfx, "--Kestrel:Certificates:Default:Password", password,
            "--AllowedHosts", "localhost;127.0.0.1;msa.test", "--https_port", "443"]);
        var https = Task032Support.HttpsAddress(app);
        Assert.Equal(httpsPort, https.Port);

        // HTTP → chuyển hướng tới cổng https_port đã cấu hình (443: không ghi cổng), không phải cổng Kestrel tự dò.
        using (var http = app.CreateAnonymousClient()) // TASK-034: chuyển hướng HTTPS xảy ra trước xác thực
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/Studies?x=1");
            request.Headers.Host = "msa.test";
            using var response = await http.SendAsync(request);
            Assert.Equal(HttpStatusCode.TemporaryRedirect, response.StatusCode);
            Assert.Equal("https://msa.test/Studies?x=1", response.Headers.Location?.ToString());
            Assert.False(response.Headers.Contains("Strict-Transport-Security"), "Không gửi HSTS qua HTTP.");
        }
        Assert.DoesNotContain("Failed to determine the https port", app.Log);

        // TASK-034: trang có form cho người chưa đăng nhập là /Account/Login (client mới, chưa có cookie).
        using (var fresh = Task032Support.HttpsClient(https, thumbprint))
        using (var request = new HttpRequestMessage(HttpMethod.Get, "/Account/Login"))
        {
            request.Headers.Host = "msa.test";
            using var response = await fresh.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("max-age=86400", Assert.Single(response.Headers.GetValues("Strict-Transport-Security")));
            var setCookies = response.Headers.GetValues("Set-Cookie").ToArray();
            var antiforgery = Assert.Single(setCookies, c => c.StartsWith(".AspNetCore.Antiforgery.", StringComparison.Ordinal));
            Assert.Contains("; secure", antiforgery, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("httponly", antiforgery, StringComparison.OrdinalIgnoreCase);
        }
        // TASK-034: đăng nhập qua HTTPS (cookie MSA.Auth có Secure) rồi mở trang nghiệp vụ.
        await Task034.TestAuth.EnsureUserAsync(app.DatabasePath, Task034.TestUser.Engineer);
        using var client = Task032Support.HttpsClient(https, thumbprint, new CookieContainer());
        using (var login = await Task034.TestAuth.PostLoginAsync(client, Task034.TestUser.Engineer.UserName, Task034.TestUser.Password))
        {
            Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
            Assert.Contains("; secure", Assert.Single(login.Headers.GetValues("Set-Cookie"), c => c.StartsWith("MSA.Auth=", StringComparison.Ordinal)),
                StringComparison.OrdinalIgnoreCase);
        }
        using (var request = new HttpRequestMessage(HttpMethod.Get, "/Studies/Create"))
        {
            request.Headers.Host = "msa.test";
            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("max-age=86400", Assert.Single(response.Headers.GetValues("Strict-Transport-Security")));
        }
        // Tên loopback được loại khỏi HSTS (mặc định framework), tránh khóa HTTPS cho localhost của máy phát triển.
        using (var response = await client.GetAsync("/Studies"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.False(response.Headers.Contains("Strict-Transport-Security"));
        }
        using (var health = await client.GetAsync("/healthz")) Assert.Equal(HttpStatusCode.OK, health.StatusCode);
    }

    [Fact]
    public async Task Cookies_OverHttp_AreNotSecureByDefault_AndSecureWhenPolicyAlways()
    {
        await using (var app = await WebAppProcess.StartAsync())
        {
            using var client = new HttpClient(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false }) { BaseAddress = app.BaseAddress };
            using var response = await client.GetAsync("/Account/Login"); // TASK-034: trang có form cho người chưa đăng nhập
            var antiforgery = Assert.Single(response.Headers.GetValues("Set-Cookie"), c => c.StartsWith(".AspNetCore.Antiforgery.", StringComparison.Ordinal));
            Assert.DoesNotContain("secure", antiforgery, StringComparison.OrdinalIgnoreCase);
        }
        await using (var app = await WebAppProcess.StartAsync(["--Cookies:SecurePolicy", "Always"]))
        {
            using var client = new HttpClient(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false }) { BaseAddress = app.BaseAddress };
            // Always chỉ dùng khi mọi truy cập qua HTTPS (UseHttpsRedirection). Qua HTTP, framework từ chối phát cookie antiforgery không Secure
            // (lỗi cấu hình → trang lỗi 500 tiếng Việt), nên không bao giờ có cookie antiforgery thiếu Secure.
            using var response = await client.GetAsync("/Account/Login");
            Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
            Assert.False(response.Headers.TryGetValues("Set-Cookie", out var setCookies) &&
                setCookies.Any(c => c.StartsWith(".AspNetCore.Antiforgery.", StringComparison.Ordinal) && !c.Contains("; secure", StringComparison.OrdinalIgnoreCase)));
            Assert.Contains("Cookie.SecurePolicy = Always, but the current request is not an SSL request", await app.WaitForLogAsync("Cookie.SecurePolicy = Always, but the current request is not an SSL request"));
        }
    }
}
