using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Tests.Http;
using MSA.Analyzer.Tests.Task026;
using MSA.Analyzer.Tests.Task032;

namespace MSA.Analyzer.Tests.Task034;

/// <summary>
/// TASK-034 (ADR-002 §4.1, §4.2, §4.4, §4.5, §9 mục 1, 2, 4, 5, 6, 11, 12): luồng đăng nhập trên ứng dụng chạy thật.
/// Mỗi test dùng một tiến trình ứng dụng và CSDL tạm riêng (không dùng chung phiên đăng nhập với hồi quy khác).
/// </summary>
public sealed partial class AuthFlowHttpTests
{
    private static HttpClient Anonymous(WebAppProcess app, CookieContainer? cookies = null) => new(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = true, CookieContainer = cookies ?? new CookieContainer()
    })
    { BaseAddress = app.BaseAddress, Timeout = TimeSpan.FromMinutes(2) };

    private static string Text(string html) => WebUtility.HtmlDecode(html);

    /// <summary>§9 mục 1: chưa đăng nhập thì mọi trang nghiệp vụ chuyển về đăng nhập (kèm ReturnUrl), không lộ dữ liệu; POST ghi bị chặn trước khi ghi.</summary>
    [Fact]
    public async Task Anonymous_EveryBusinessPage_RedirectsToLogin_WithoutData_AndCannotWrite()
    {
        await using var app = await WebAppProcess.StartAsync();
        Guid grr, grrRun, arr, arrRun;
        await using (var db = app.CreateDbContext())
        {
            (grr, grrRun) = await Task026Data.GrrWithRunAsync(db, "ANON-GRR-BIMAT");
            (arr, arrRun) = await Task026Data.ArrWithRunAsync(db, "ANON-ARR-BIMAT");
        }
        using var client = Anonymous(app);
        string[] pages =
        [
            "/", "/Dashboard", "/Studies", $"/Studies/{grr}", "/Studies/Create", $"/Studies/{grr}/Edit", "/GRR", "/ARR",
            $"/GRR/{grr}/Worksheet", $"/GRR/{grr}/Results/{grrRun}", $"/GRR/{grr}/History", $"/GRR/{grr}/Worksheet?handler=Export&format=csv",
            $"/GRR/{grr}/Worksheet?handler=Template", $"/ARR/{arr}/Worksheet", $"/ARR/{arr}/Results/{arrRun}", $"/ARR/{arr}/Import",
            $"/ARR/{arr}/Worksheet?handler=Download&format=csv&template=true", "/Reports", $"/Reports/grr/{grr}/{grrRun}",
            $"/Reports/Versions/{Guid.NewGuid()}/Download", "/Admin/Users", "/Admin/Users/Create", "/Admin/Users/x/Edit",
            "/Account/ChangePassword", "/Account/Logout", $"/Studies/{Guid.NewGuid()}", "/khong-ton-tai"
        ];
        foreach (var url in pages)
        {
            using var response = await client.GetAsync(url);
            Assert.True(response.StatusCode == HttpStatusCode.Redirect, $"{url}: {(int)response.StatusCode}");
            var location = response.Headers.Location!.OriginalString;
            Assert.StartsWith(app.BaseAddress + "Account/Login?ReturnUrl=", location.StartsWith("http", StringComparison.Ordinal) ? location : app.BaseAddress + location.TrimStart('/'));
            var body = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain("BIMAT", body);
        }
        // POST ghi: 302 về đăng nhập (kiểm quyền trước antiforgery), CSDL không đổi.
        var before = await RoleMatrixHttpTests.SnapshotAsync(app.DatabasePath);
        foreach (var url in new[] { "/Studies/Create", $"/Studies?handler=Duplicate", $"/GRR/{grr}/Worksheet?handler=Save", $"/GRR/{grr}/Worksheet?handler=Analyze",
                     $"/ARR/{arr}/Worksheet", $"/Reports/grr/{grr}/{grrRun}?handler=Export", "/Admin/Users/Create" })
        {
            using var response = await client.PostAsync(url, new FormUrlEncodedContent([new("id", grr.ToString()), new("format", "pdf")]));
            Assert.True(response.StatusCode == HttpStatusCode.Redirect, $"POST {url}: {(int)response.StatusCode}");
            Assert.Contains("/Account/Login", response.Headers.Location!.OriginalString);
        }
        Assert.Equal(before, await RoleMatrixHttpTests.SnapshotAsync(app.DatabasePath));
        // Trang ẩn danh hợp lệ.
        foreach (var url in new[] { "/Account/Login", "/healthz", "/Error", "/StatusCode/404", "/css/site.css" })
        {
            using var response = await client.GetAsync(url);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{url}: {(int)response.StatusCode}");
        }
        var login = Text(await client.GetStringAsync("/Account/Login"));
        Assert.Contains("Đăng nhập", login);
        Assert.DoesNotContain("nav-admin-users", login);
        Assert.DoesNotContain("href=\"/Studies\"", login);
    }

    /// <summary>
    /// §9 mục 11 + kiểm quyền trước <c>UploadRequestGuard</c>: người không có quyền gửi thân 9 MiB tới xem trước bị trả 302/403 ngay, máy chủ không đọc bỏ thân.
    /// DEV-FIX-076 (BUG-080): tính chất "trước khi đọc thân" được khẳng định không dựa vào đồng hồ — máy khách chỉ gửi 16 KiB đầu của thân khai báo 9 MiB rồi
    /// <b>giữ</b> phần còn lại (<see cref="OversizedUploadClient"/>), nên phản hồi 302/403 chỉ có được khi máy chủ quyết định mà không chờ thân; máy chủ
    /// chờ/đọc bỏ thân thì không trả 302/403 (hết hạn tốc độ thân → 400/408, hoặc đọc bỏ → 413 kèm [2701]). Ngưỡng &lt; 1 s (§9 mục 4) ở
    /// <see cref="Upload9MiB_WithoutPermission_RejectedWithinOneSecond"/> (nhóm hiệu năng).
    /// </summary>
    [Fact]
    public Task Upload9MiB_WithoutPermission_RejectedBeforeBodyIsRead() => Upload9MiBWithoutPermissionAsync(measure: false);

    /// <summary>DEV-FIX-076 (BUG-080): ngưỡng ADR-002 §9 mục 4 (&lt; 1 s) của cùng kịch bản — nhóm hiệu năng, không chạy ở lượt dưới tải.</summary>
    [Trait(Hosting.TestCategories.Name, Hosting.TestCategories.Performance)]
    [Fact]
    public Task Upload9MiB_WithoutPermission_RejectedWithinOneSecond() => Upload9MiBWithoutPermissionAsync(measure: true);

    private async Task Upload9MiBWithoutPermissionAsync(bool measure)
    {
        await using var app = await WebAppProcess.StartAsync();
        var grr = await DevFix027bHttpTests.CreateGrrStudyAsync(app);
        var arr = await DevFix027bHttpTests.CreateArrStudyAsync(app);
        foreach (var (who, header, expected) in new[]
                 {
                     ("ẩn danh", "", "HTTP/1.1 302"),
                     ("Người xem", await app.CookieHeaderAsync(TestUser.Viewer), "HTTP/1.1 403"),
                     ("Người phê duyệt", await app.CookieHeaderAsync(TestUser.Approver), "HTTP/1.1 403")
                 })
            foreach (var path in new[] { $"/GRR/{grr}/Worksheet?handler=Preview", $"/ARR/{arr}/Import?handler=Preview" })
            {
                var watch = Stopwatch.StartNew();
                var (text, _) = await OversizedUploadClient.SendAsync(app.BaseAddress.Host, app.BaseAddress.Port, app.BaseAddress.Authority, path,
                    9 * 1024 * 1024, extraHeaders: header);
                watch.Stop();
                Assert.True(text.StartsWith(expected, StringComparison.Ordinal), $"{who} {path}: {text[..Math.Min(text.Length, 200)]}");
                if (measure) Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), $"{who} {path}: {watch.Elapsed}"); // ADR-002 §9 mục 4: < 1 s
            }
        // Có quyền một số handler POST của trang (Nhập liệu: Save, Preview) nhưng không có quyền handler đích (Analyze): vẫn 403 ngay,
        // vì bộ lọc cấp trang xét đúng handler theo tham số handler của URL.
        {
            var watch = Stopwatch.StartNew();
            var (text, _) = await OversizedUploadClient.SendAsync(app.BaseAddress.Host, app.BaseAddress.Port, app.BaseAddress.Authority,
                $"/GRR/{grr}/Worksheet?handler=Analyze", 9 * 1024 * 1024, extraHeaders: await app.CookieHeaderAsync(TestUser.DataEntry));
            watch.Stop();
            Assert.StartsWith("HTTP/1.1 403", text);
            if (measure) Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), watch.Elapsed.ToString());
        }
        await Task.Delay(300);
        Assert.DoesNotContain("[2701]", app.Log);
        Assert.Contains("[2702]", await app.WaitForLogAsync("[2702]")); // nhật ký từ chối quyền
    }

    /// <summary>§9 mục 4: sai mật khẩu 5 lần thì khóa (thông điệp riêng ngay cả khi lần sau nhập đúng); thông điệp sai không cho biết tài khoản có tồn tại không.</summary>
    [Fact]
    public async Task FiveFailedLogins_LockAccount_WithGenericMessages()
    {
        await using var app = await WebAppProcess.StartAsync();
        var user = new TestUser("khoa.thu", Roles.MsaEngineer);
        await TestAuth.EnsureUserAsync(app.DatabasePath, user);
        using var client = Anonymous(app);
        foreach (var name in new[] { "khong.ton.tai", user.UserName })
        {
            using var response = await TestAuth.PostLoginAsync(client, name, "sai-mat-khau-0");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("Tên đăng nhập hoặc mật khẩu không đúng.", Text(await response.Content.ReadAsStringAsync()));
        }
        for (var i = 1; i < 5; i++) (await TestAuth.PostLoginAsync(client, user.UserName, "sai-mat-khau-" + i)).Dispose();
        using (var locked = await TestAuth.PostLoginAsync(client, user.UserName, TestUser.Password))
        {
            Assert.Equal(HttpStatusCode.OK, locked.StatusCode);
            var html = Text(await locked.Content.ReadAsStringAsync());
            Assert.Contains("Tài khoản đang tạm khóa", html);
            Assert.DoesNotContain(locked.Headers, h => h.Key == "Set-Cookie" && h.Value.Any(v => v.StartsWith("MSA.Auth=", StringComparison.Ordinal) && !v.Contains("expires=Thu, 01 Jan 1970")));
        }
        // Quản trị mở khóa qua trang thì đăng nhập được.
        using var admin = app.CreateClient(TestUser.Admin);
        var id = await TestAuth.EnsureUserAsync(app.DatabasePath, user);
        var edit = await admin.GetStringAsync($"/Admin/Users/{id}/Edit");
        Assert.Contains("Tạm khóa do đăng nhập sai", Text(edit));
        using (var unlock = await admin.PostAsync($"/Admin/Users/{id}/Edit?handler=Unlock", new FormUrlEncodedContent([
                   new("__RequestVerificationToken", WebAppProcess.Antiforgery(edit)), new("ConcurrencyStamp", Hidden(edit, "ConcurrencyStamp"))])))
            Assert.Equal(HttpStatusCode.Redirect, unlock.StatusCode);
        using (var ok = await TestAuth.PostLoginAsync(Anonymous(app), user.UserName, TestUser.Password))
            Assert.Equal(HttpStatusCode.Redirect, ok.StatusCode);
    }

    /// <summary>§4.5: Quản trị tạo tài khoản bằng trang; người dùng mới bị buộc đổi mật khẩu trước khi vào trang nghiệp vụ; thanh trên cùng hiện người dùng.</summary>
    [Fact]
    public async Task AdminCreatesUser_FirstLoginMustChangePassword_ThenTopbarShowsUser()
    {
        await using var app = await WebAppProcess.StartAsync();
        using var admin = app.CreateClient(TestUser.Admin);
        var createHtml = await admin.GetStringAsync("/Admin/Users/Create");
        using (var created = await admin.PostAsync("/Admin/Users/Create", new FormUrlEncodedContent([
                   new("__RequestVerificationToken", WebAppProcess.Antiforgery(createHtml)), new("UserName", "nhanvien.moi"),
                   new("DisplayName", "Nguyễn Văn Mới"), new("SelectedRoles", Roles.DataEntry), new("SelectedRoles", Roles.Approver),
                   new("TemporaryPassword", "mat-khau-tam-123"), new("ConfirmPassword", "mat-khau-tam-123")])))
        {
            Assert.Equal(HttpStatusCode.Redirect, created.StatusCode);
        }
        var list = Text(await admin.GetStringAsync("/Admin/Users"));
        Assert.Contains("nhanvien.moi", list);
        Assert.Contains("Nguyễn Văn Mới", list);

        var cookies = new CookieContainer();
        using var client = Anonymous(app, cookies);
        using (var login = await TestAuth.PostLoginAsync(client, "nhanvien.moi", "mat-khau-tam-123", "/Studies"))
        {
            Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
            Assert.StartsWith("/Account/ChangePassword", login.Headers.Location!.OriginalString);
        }
        using (var blocked = await client.GetAsync("/Dashboard"))
        {
            Assert.Equal(HttpStatusCode.Redirect, blocked.StatusCode);
            Assert.StartsWith("/Account/ChangePassword", blocked.Headers.Location!.OriginalString);
        }
        var change = await client.GetStringAsync("/Account/ChangePassword");
        Assert.Contains("Bạn đang dùng mật khẩu tạm", Text(change));
        using (var changed = await client.PostAsync("/Account/ChangePassword", new FormUrlEncodedContent([
                   new("__RequestVerificationToken", WebAppProcess.Antiforgery(change)), new("CurrentPassword", "mat-khau-tam-123"),
                   new("NewPassword", "mat-khau-rieng-456"), new("ConfirmPassword", "mat-khau-rieng-456"), new("ReturnUrl", "/Studies")])))
        {
            Assert.Equal(HttpStatusCode.Redirect, changed.StatusCode);
            Assert.Equal("/Studies", changed.Headers.Location!.OriginalString);
        }
        var studies = Text(await client.GetStringAsync("/Studies"));
        Assert.Contains("id=\"current-user\"", studies);
        Assert.Contains("Nguyễn Văn Mới", studies);
        Assert.Contains("Nhập liệu", studies);
        Assert.Contains("Người phê duyệt", studies);
        Assert.DoesNotContain("nav-admin-users", studies);
        Assert.Contains("nav-admin-users", Text(await admin.GetStringAsync("/Studies")));

        // Đăng xuất (POST) thì phiên cũ hết dùng được trên client này.
        var logoutForm = await client.GetStringAsync("/Account/Logout");
        using (var logout = await client.PostAsync("/Account/Logout", new FormUrlEncodedContent([new("__RequestVerificationToken", WebAppProcess.Antiforgery(logoutForm))])))
        {
            Assert.Equal(HttpStatusCode.Redirect, logout.StatusCode);
            Assert.Contains("/Account/Login", logout.Headers.Location!.OriginalString);
        }
        using (var after = await client.GetAsync("/Studies")) Assert.Equal(HttpStatusCode.Redirect, after.StatusCode);
    }

    /// <summary>§4.5: sửa tài khoản bằng dấu phiên bản cũ trả 409 (không ghi đè); vô hiệu hóa thì không đăng nhập được nữa; giữ ít nhất một Quản trị.</summary>
    [Fact]
    public async Task AdminEdit_StaleStamp409_Deactivate_LastAdminGuard()
    {
        await using var app = await WebAppProcess.StartAsync();
        var target = await TestAuth.EnsureUserAsync(app.DatabasePath, new TestUser("bi.sua", Roles.Viewer));
        using var admin = app.CreateClient(TestUser.Admin);
        var edit = await admin.GetStringAsync($"/Admin/Users/{target}/Edit");
        var stamp = Hidden(edit, "ConcurrencyStamp");
        var token = WebAppProcess.Antiforgery(edit);
        FormUrlEncodedContent Save(string name) => new([new("__RequestVerificationToken", token), new("ConcurrencyStamp", stamp),
            new("DisplayName", name), new("SelectedRoles", Roles.MsaEngineer)]);
        using (var first = await admin.PostAsync($"/Admin/Users/{target}/Edit?handler=Save", Save("Lần một"))) Assert.Equal(HttpStatusCode.Redirect, first.StatusCode);
        using (var stale = await admin.PostAsync($"/Admin/Users/{target}/Edit?handler=Save", Save("Lần hai")))
        {
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
            Assert.Contains("vừa được người khác thay đổi", Text(await stale.Content.ReadAsStringAsync()));
        }
        Assert.Equal("Lần một", (await TestAuthAccounts.GetAsync(app, target)).DisplayName);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/Admin/Users/khong-co/Edit")).StatusCode);

        edit = await admin.GetStringAsync($"/Admin/Users/{target}/Edit");
        using (var off = await admin.PostAsync($"/Admin/Users/{target}/Edit?handler=SetActive", new FormUrlEncodedContent([
                   new("__RequestVerificationToken", WebAppProcess.Antiforgery(edit)), new("ConcurrencyStamp", Hidden(edit, "ConcurrencyStamp")), new("Active", "false")])))
            Assert.Equal(HttpStatusCode.Redirect, off.StatusCode);
        using (var login = await TestAuth.PostLoginAsync(Anonymous(app), "bi.sua", TestUser.Password))
        {
            Assert.Equal(HttpStatusCode.OK, login.StatusCode);
            Assert.Contains("Tên đăng nhập hoặc mật khẩu không đúng.", Text(await login.Content.ReadAsStringAsync()));
        }

        // Quản trị duy nhất: trang cảnh báo; không tự vô hiệu hóa; không bỏ vai trò Quản trị của chính mình.
        var self = await TestAuth.EnsureUserAsync(app.DatabasePath, TestUser.Admin);
        Assert.Contains("Hiện có 1 tài khoản Quản trị đang hoạt động", Text(await admin.GetStringAsync("/Admin/Users")));
        edit = await admin.GetStringAsync($"/Admin/Users/{self}/Edit");
        Assert.DoesNotContain("id=\"deactivate-form\"", edit);
        using (var demote = await admin.PostAsync($"/Admin/Users/{self}/Edit?handler=Save", new FormUrlEncodedContent([
                   new("__RequestVerificationToken", WebAppProcess.Antiforgery(edit)), new("ConcurrencyStamp", Hidden(edit, "ConcurrencyStamp")),
                   new("DisplayName", "X"), new("SelectedRoles", Roles.Viewer)])))
        {
            Assert.Equal(HttpStatusCode.OK, demote.StatusCode);
            Assert.Contains("Phải còn ít nhất một tài khoản Quản trị đang hoạt động", Text(await demote.Content.ReadAsStringAsync()));
        }
    }

    /// <summary>§9 mục 12: bản xem trước nhập GR&amp;R gắn với người tải lên; người khác (cùng vai trò) không xác nhận được.</summary>
    [Fact]
    public async Task GrrImportPreview_IsBoundToUploader()
    {
        await using var app = await WebAppProcess.StartAsync();
        var id = await DevFix027bHttpTests.CreateGrrStudyAsync(app);
        using var a = app.CreateClient(TestUser.Engineer);
        using var b = app.CreateClient(new TestUser("kysu.hai", Roles.MsaEngineer));
        var html = await a.GetStringAsync($"/GRR/{id}/Worksheet");
        var upload = new MultipartFormDataContent
        {
            { new StringContent(WebAppProcess.Antiforgery(html)), "__RequestVerificationToken" },
            { new StringContent(WebAppProcess.StudyToken(html)), "Token" },
            { new ByteArrayContent(Encoding.UTF8.GetBytes("Part,Operator,Trial,Measurement\nP01,OP01,1,6.25\nP01,OP01,2,8.25\nP01,OP02,1,7.75\nP01,OP02,2,9.75\nP02,OP01,1,9.75\nP02,OP01,2,11.75\nP02,OP02,1,12.25\nP02,OP02,2,14.25\n")), "ImportFile", "nhap.csv" }
        };
        string key;
        using (var preview = await a.PostAsync($"/GRR/{id}/Worksheet?handler=Preview", upload))
            key = Task029Http.ImportKey().Match(await preview.Content.ReadAsStringAsync()).Groups[1].Value;
        Assert.NotEmpty(key);
        var bHtml = await b.GetStringAsync($"/GRR/{id}/Worksheet");
        var before = await RoleMatrixHttpTests.SnapshotAsync(app.DatabasePath);
        using (var other = await b.PostAsync($"/GRR/{id}/Worksheet?handler=Confirm", new FormUrlEncodedContent([
                   new("__RequestVerificationToken", WebAppProcess.Antiforgery(bHtml)), new("Token", WebAppProcess.StudyToken(bHtml)), new("importKey", key)])))
        {
            Assert.Equal(HttpStatusCode.OK, other.StatusCode);
            Assert.Contains("Bản xem trước đã hết hạn", Text(await other.Content.ReadAsStringAsync()));
        }
        Assert.Equal(before, await RoleMatrixHttpTests.SnapshotAsync(app.DatabasePath));
        using (var own = await a.PostAsync($"/GRR/{id}/Worksheet?handler=Confirm", new FormUrlEncodedContent([
                   new("__RequestVerificationToken", WebAppProcess.Antiforgery(html)), new("Token", WebAppProcess.StudyToken(html)), new("importKey", key)])))
            Assert.Equal(HttpStatusCode.Redirect, own.StatusCode);
        Assert.NotEqual(before, await RoleMatrixHttpTests.SnapshotAsync(app.DatabasePath));
    }

    /// <summary>§9 mục 12: bản xem trước nhập AR&amp;R gắn với người tải lên; người khác không xác nhận được và bản xem trước vẫn còn cho chủ.</summary>
    [Fact]
    public async Task ArrImportPreview_IsBoundToUploader()
    {
        await using var app = await WebAppProcess.StartAsync();
        var id = await DevFix027bHttpTests.CreateArrStudyAsync(app);
        using var a = app.CreateClient(TestUser.Engineer);
        using var b = app.CreateClient(TestUser.DataEntry);
        var html = await a.GetStringAsync($"/ARR/{id}/Import");
        var upload = new MultipartFormDataContent
        {
            { new StringContent(WebAppProcess.Antiforgery(html)), "__RequestVerificationToken" },
            { new StringContent(WebAppProcess.StudyToken(html)), "Token" },
            { new ByteArrayContent(Encoding.UTF8.GetBytes("RecordType,PartId,AppraiserId,Trial,Decision\nReference,1,,,NG\nReference,2,,,OK\n")), "Upload", "tep.csv" }
        };
        string previewId;
        using (var preview = await a.PostAsync($"/ARR/{id}/Import?handler=Preview", upload))
            previewId = Hidden(await preview.Content.ReadAsStringAsync(), "previewId");
        var bHtml = await b.GetStringAsync($"/ARR/{id}/Import");
        var before = await RoleMatrixHttpTests.SnapshotAsync(app.DatabasePath);
        using (var other = await b.PostAsync($"/ARR/{id}/Import?handler=Confirm", new FormUrlEncodedContent([
                   new("__RequestVerificationToken", WebAppProcess.Antiforgery(bHtml)), new("previewId", previewId)])))
        {
            Assert.Equal(HttpStatusCode.OK, other.StatusCode);
            Assert.Contains("Phiên xem trước không hợp lệ hoặc đã hết hạn", Text(await other.Content.ReadAsStringAsync()));
        }
        Assert.Equal(before, await RoleMatrixHttpTests.SnapshotAsync(app.DatabasePath));
        using (var own = await a.PostAsync($"/ARR/{id}/Import?handler=Confirm", new FormUrlEncodedContent([
                   new("__RequestVerificationToken", WebAppProcess.Antiforgery(html)), new("previewId", previewId)])))
            Assert.Equal(HttpStatusCode.Redirect, own.StatusCode);
        Assert.NotEqual(before, await RoleMatrixHttpTests.SnapshotAsync(app.DatabasePath));
    }

    /// <summary>§4.4 / ADR-004: qua HTTPS cookie đăng nhập có Secure, HttpOnly, SameSite=Lax, là cookie phiên (không Expires).</summary>
    [Fact]
    public async Task AuthCookie_OverHttps_IsSecureHttpOnlyLaxSessionCookie()
    {
        using var temp = new Task032Support.TempDir();
        var (pfx, password, thumbprint) = Task032Support.CreateTestCertificate(temp.Path);
        await using var app = await WebAppProcess.StartAsync([
            "--urls", $"https://127.0.0.1:{Task032Support.FreeTcpPort()};http://127.0.0.1:0",
            "--Kestrel:Certificates:Default:Path", pfx, "--Kestrel:Certificates:Default:Password", password]);
        await TestAuth.EnsureUserAsync(app.DatabasePath, TestUser.Engineer);
        var cookies = new CookieContainer();
        using var client = Task032Support.HttpsClient(Task032Support.HttpsAddress(app), thumbprint, cookies);
        using var response = await TestAuth.PostLoginAsync(client, TestUser.Engineer.UserName, TestUser.Password);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var auth = Assert.Single(response.Headers.GetValues("Set-Cookie"), c => c.StartsWith("MSA.Auth=", StringComparison.Ordinal));
        Assert.Contains("; secure", auth, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("; httponly", auth, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("; samesite=lax", auth, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("expires=", auth, StringComparison.OrdinalIgnoreCase);
        using var studies = await client.GetAsync("/Studies");
        Assert.Equal(HttpStatusCode.OK, studies.StatusCode);
    }

    private static string Hidden(string html, string name) =>
        Regex.Match(html, $@"name=""{Regex.Escape(name)}""[^>]*value=""([^""]*)""|value=""([^""]*)""[^>]*name=""{Regex.Escape(name)}""") is { Success: true } m
            ? WebUtility.HtmlDecode(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value)
            : throw new InvalidOperationException($"Không thấy trường {name}.");
}
