using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.RazorPages.Infrastructure;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Entities;
using MSA.Analyzer.Infrastructure.Identity;
using MSA.Analyzer.Tests.Hosting;
using MSA.Analyzer.Tests.Http;
using MSA.Analyzer.Tests.Task026;
using MSA.Analyzer.Web.Hosting;
using MSA.Analyzer.Web.Security;

namespace MSA.Analyzer.Tests.Task034;

/// <summary>
/// DEV-FIX-034A (BUG-046, BUG-047): tên handler lấy đúng như Razor Pages và bộ đệm quyền bị chặn trên theo handler thật của trang.
/// Không cần tiến trình ứng dụng.
/// </summary>
public sealed class DevFix034aHandlerUnitTests
{
    private static DefaultHttpContext Http(string method, string query, string? routeHandler = null, string? page = null)
    {
        var http = new DefaultHttpContext();
        http.Request.Method = method;
        http.Request.QueryString = new QueryString(query);
        if (routeHandler is not null) http.Request.RouteValues["handler"] = routeHandler;
        if (page is not null)
            http.SetEndpoint(new Endpoint(null, new EndpointMetadataCollection(new CompiledPageActionDescriptor { ViewEnginePath = page }), page));
        return http;
    }

    /// <summary>Giống <c>DefaultPageHandlerMethodSelector</c>: route trước (khác rỗng), rồi giá trị <b>đầu tiên</b> của query.</summary>
    [Theory]
    [InlineData("?handler=Preview&handler=Preview", null, "Preview")]
    [InlineData("?handler=Analyze&handler=Save", null, "Analyze")]
    [InlineData("?handler=Save&handler=Analyze", null, "Save")]
    [InlineData("?handler=preview", null, "preview")]
    [InlineData("?handler=Save", "Export", "Export")]
    [InlineData("?handler=Save", "", "Save")]
    [InlineData("?handler=", null, "")]
    [InlineData("?handler=&handler=Analyze", null, "")]
    [InlineData("?other=1", null, null)]
    [InlineData("", null, null)]
    public void Selected_MatchesRazorPagesSelection(string query, string? route, string? expected) =>
        Assert.Equal(expected, PageHandlerName.Selected(Http("POST", query, route)));

    /// <summary>BUG-046: handler lặp vẫn bị phân loại là tải lên/phân tích (trước đây "Preview,Preview" ≠ "Preview" nên không bị giới hạn).</summary>
    [Theory]
    [InlineData("/GRR/Worksheet", "?handler=Preview&handler=Preview", RateLimitedOperation.Upload)]
    [InlineData("/GRR/Worksheet", "?handler=preview&handler=x", RateLimitedOperation.Upload)]
    [InlineData("/ARR/Import", "?handler=Preview&handler=Preview", RateLimitedOperation.Upload)]
    [InlineData("/GRR/Worksheet", "?handler=Analyze&handler=Analyze", RateLimitedOperation.Analysis)]
    [InlineData("/GRR/Worksheet", "?handler=Analyze&handler=Save", RateLimitedOperation.Analysis)]
    [InlineData("/ARR/Worksheet", "?handler=ANALYZE&handler=Analyze", RateLimitedOperation.Analysis)]
    [InlineData("/GRR/Worksheet", "?handler=Save&handler=Analyze", RateLimitedOperation.None)]
    [InlineData("/GRR/Worksheet", "?handler=&handler=Preview", RateLimitedOperation.None)]
    public void Classify_DuplicateHandler_UsesFirstValue(string page, string query, RateLimitedOperation expected) =>
        Assert.Equal(expected, AnalyzerRateLimiting.Classify(Http("POST", query, page: page)));

    [Fact]
    public void Classify_RouteHandler_WinsOverQuery()
    {
        Assert.Equal(RateLimitedOperation.Analysis, AnalyzerRateLimiting.Classify(Http("POST", "?handler=Save", "Analyze", "/GRR/Worksheet")));
        Assert.Equal(RateLimitedOperation.None, AnalyzerRateLimiting.Classify(Http("POST", "?handler=Preview", "Save", "/GRR/Worksheet")));
    }

    private sealed class FakeWorksheetModel : PageModel
    {
        [RequirePermission(Permissions.StudyRead)] public void OnGet() { }
        [RequirePermission(Permissions.WorksheetExport)] public void OnGetExport() { }
        [RequirePermission(Permissions.WorksheetEdit)] public void OnPostSave() { }
        [RequirePermission(Permissions.WorksheetImport)] public void OnPostPreview() { }
        [RequirePermission(Permissions.AnalysisRun)] public void OnPostAnalyze() { }
    }

    private sealed class FakeUnnamedPostModel : PageModel
    {
        [RequirePermission(Permissions.StudyRead)] public void OnGet() { }
        [RequirePermission(Permissions.StudyEdit)] public void OnPost() { }
        [RequirePermission(Permissions.StudyArchive)] public void OnPostArchive() { }
        public void OnPostUndeclared() { }
    }

    private static CompiledPageActionDescriptor Page(Type model, params (string Method, string? Name, string MethodName)[] handlers) => new()
    {
        ViewEnginePath = "/Fake/" + model.Name,
        HandlerTypeInfo = model.GetTypeInfo(),
        PageTypeInfo = model.GetTypeInfo(),
        HandlerMethods = handlers.Select(h => new HandlerMethodDescriptor
        {
            HttpMethod = h.Method, Name = h.Name, Parameters = [],
            MethodInfo = model.GetMethod(h.MethodName, BindingFlags.Public | BindingFlags.Instance)!
        }).ToList()
    };

    private static CompiledPageActionDescriptor Worksheet() => Page(typeof(FakeWorksheetModel),
        ("Get", null, "OnGet"), ("Get", "Export", "OnGetExport"), ("Post", "Save", "OnPostSave"), ("Post", "Preview", "OnPostPreview"),
        ("Post", "Analyze", "OnPostAnalyze"));

    [Fact]
    public void For_FollowsRazorSelection_NamedThenUnnamedThenMethod()
    {
        var page = Worksheet();
        Assert.Equal([Permissions.AnalysisRun], PagePermissions.For(page, "POST", "Analyze").Permissions);
        Assert.Equal([Permissions.AnalysisRun], PagePermissions.For(page, "post", "aNaLyZe").Permissions);
        Assert.Equal([Permissions.WorksheetImport], PagePermissions.For(page, "POST", "Preview").Permissions);
        Assert.Equal([Permissions.WorksheetExport], PagePermissions.For(page, "GET", "export").Permissions);
        Assert.Equal([Permissions.StudyRead], PagePermissions.For(page, "HEAD", null).Permissions);
        // GET tên lạ: Razor chạy handler GET không tên.
        Assert.Equal([Permissions.StudyRead], PagePermissions.For(page, "GET", "Khong-co").Permissions);
        // POST tên lạ, trang không có POST không tên: hợp quyền POST (yêu cầu bị 404 ở bước sau).
        Assert.Equal(new[] { Permissions.WorksheetEdit, Permissions.WorksheetImport, Permissions.AnalysisRun }.Order(),
            PagePermissions.For(page, "POST", "Khong-co").Permissions.Order());
        Assert.True(PagePermissions.For(page, "PUT", "Save").Defer);
        Assert.True(PagePermissions.For(page, "FOO", null).Defer);

        var unnamed = Page(typeof(FakeUnnamedPostModel), ("Get", null, "OnGet"), ("Post", null, "OnPost"), ("Post", "Archive", "OnPostArchive"),
            ("Post", "Undeclared", "OnPostUndeclared"));
        Assert.Equal([Permissions.StudyEdit], PagePermissions.For(unnamed, "POST", "Khong-co").Permissions);
        Assert.Equal([Permissions.StudyEdit], PagePermissions.For(unnamed, "POST", null).Permissions);
        Assert.Equal([Permissions.StudyArchive], PagePermissions.For(unnamed, "POST", "ARCHIVE").Permissions);
        Assert.True(PagePermissions.For(unnamed, "POST", "Undeclared").Deny);
    }

    /// <summary>
    /// BUG-047: hàng nghìn tên handler (dài tới 4.000 ký tự) và phương thức HTTP khác nhau do máy khách gửi không làm bộ đệm của trang tăng
    /// thêm mục nào; số mục chỉ phụ thuộc handler thật của trang.
    /// </summary>
    [Fact]
    public void ClientSuppliedHandlerNamesAndMethods_DoNotGrowTheCache()
    {
        var page = Worksheet();
        var expectedUnion = PagePermissions.For(page, "POST", "Khong-co").Permissions;
        var entries = PagePermissions.CachedEntryCount(page);
        // GET, POST (theo phương thức) + GET không tên + 1 handler GET có tên + 3 handler POST có tên.
        Assert.Equal(2 + 1 + 1 + 3, entries);
        var random = new Random(34);
        for (var i = 0; i < 5000; i++)
        {
            var name = new string((char)('a' + random.Next(26)), 1 + random.Next(4000)) + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            Assert.Same(expectedUnion, PagePermissions.For(page, "POST", name).Permissions);
            Assert.Equal([Permissions.StudyRead], PagePermissions.For(page, i % 2 == 0 ? "GET" : "HEAD", name).Permissions);
            Assert.True(PagePermissions.For(page, "M" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), name).Defer);
            Assert.True(PagePermissions.ForMethod(page, "X-" + name[..Math.Min(name.Length, 64)]).Defer);
        }
        Assert.Equal(entries, PagePermissions.CachedEntryCount(page));
    }
}

/// <summary>
/// DEV-FIX-034A (BUG-049, QC-TASK-034 §7 mục 5): đăng nhập sai luôn băm mật khẩu đúng một lần; đổi mật khẩu sai tính vào bộ đếm khóa
/// chung với đăng nhập. Identity thật của ứng dụng trên CSDL SQLite tạm đã migrate.
/// </summary>
public sealed class DevFix034aAccountTests : IAsyncLifetime
{
    private sealed class CountingHasher : IPasswordHasher<ApplicationUser>
    {
        private readonly PasswordHasher<ApplicationUser> inner = new();
        private int verifications;
        public int Verifications => Volatile.Read(ref verifications);
        public void Reset() => Interlocked.Exchange(ref verifications, 0);
        public string HashPassword(ApplicationUser user, string password) => inner.HashPassword(user, password);
        public PasswordVerificationResult VerifyHashedPassword(ApplicationUser user, string hashedPassword, string providedPassword)
        {
            Interlocked.Increment(ref verifications);
            return inner.VerifyHashedPassword(user, hashedPassword, providedPassword);
        }
    }

    private readonly string directory = TestTempDirectories.Create("msa-task034-");
    private readonly CountingHasher hasher = new();
    private ServiceProvider provider = null!;
    private string ConnectionString => $"Data Source={Path.Combine(directory, "a.db")};Pooling=False";

    public async ValueTask InitializeAsync()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AnalyzerDbContext>(o => o.UseSqlite(ConnectionString));
        services.AddAnalyzerIdentityCore();
        services.AddSingleton<IPasswordHasher<ApplicationUser>>(hasher);
        services.AddScoped<ICurrentUser, NoCurrentUser>();
        services.AddScoped<UserAdministrationService>();
        services.AddHttpContextAccessor();
        services.AddAuthentication();
        new IdentityBuilder(typeof(ApplicationUser), typeof(IdentityRole), services).AddSignInManager<AnalyzerSignInManager>();
        provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AnalyzerDbContext>().Database.MigrateAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await provider.DisposeAsync();
        SqliteConnection.ClearAllPools();
        TestTempDirectories.TryDelete(directory);
    }

    private async Task<T> Run<T>(Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = provider.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }

    private Task<string> Create(string name) => Run(sp => sp.GetRequiredService<UserAdministrationService>()
        .CreateAsync(name, "Tên " + name, [Roles.Viewer], TestUser.Password));

    private Task<SignInResult> SignIn(string name, string password) => Run(sp =>
    {
        var signIn = sp.GetRequiredService<AnalyzerSignInManager>();
        signIn.Context = new DefaultHttpContext { RequestServices = sp };
        return signIn.PasswordSignInAsync(name, password, isPersistent: false, lockoutOnFailure: true);
    });

    private Task<ApplicationUser> User(string id) => Run(async sp => (await sp.GetRequiredService<AnalyzerUserManager>().FindByIdAsync(id))!);

    private Task<UserAdministrationException> ChangeFails(string id, string current) =>
        Assert.ThrowsAsync<UserAdministrationException>(() => Run(sp =>
            sp.GetRequiredService<UserAdministrationService>().ChangeOwnPasswordAsync(id, current, "mat-khau-moi-2026")));

    /// <summary>BUG-049: tài khoản không tồn tại, vô hiệu hóa, đang khóa và có thật nhập sai đều kiểm mật khẩu đúng một lần (thời gian đáp như nhau).</summary>
    [Fact]
    public async Task FailedSignIn_VerifiesPasswordExactlyOnce_ForEveryKindOfAccount()
    {
        await Create("co.that");
        var disabled = await Create("vo.hieu");
        var locked = await Create("dang.khoa");
        await Run(async sp =>
        {
            var users = sp.GetRequiredService<AnalyzerUserManager>();
            var d = (await users.FindByIdAsync(disabled))!;
            d.IsActive = false;
            Assert.True((await users.UpdateAsync(d)).Succeeded);
            var l = (await users.FindByIdAsync(locked))!;
            Assert.True((await users.SetLockoutEndDateAsync(l, DateTimeOffset.UtcNow.AddHours(1))).Succeeded);
            return 0;
        });
        foreach (var (name, expected) in new[]
                 {
                     ("khong.ton.tai", SignInResult.Failed), ("co.that", SignInResult.Failed), ("vo.hieu", SignInResult.NotAllowed),
                     ("dang.khoa", SignInResult.LockedOut), ("khong.ton.tai.2", SignInResult.Failed)
                 })
        {
            hasher.Reset();
            var result = await SignIn(name, "mat-khau-sai-2026");
            Assert.Equal(expected.ToString(), result.ToString());
            Assert.True(hasher.Verifications == 1, $"{name}: {hasher.Verifications} lần kiểm mật khẩu");
        }
        // Mật khẩu đúng của tài khoản hợp lệ cũng kiểm đúng một lần (không thêm lần băm giả).
        hasher.Reset();
        var ok = await Run(async sp =>
        {
            var signIn = sp.GetRequiredService<AnalyzerSignInManager>();
            var user = (await sp.GetRequiredService<AnalyzerUserManager>().FindByNameAsync("co.that"))!;
            return await signIn.CheckPasswordSignInAsync(user, TestUser.Password, lockoutOnFailure: true);
        });
        Assert.True(ok.Succeeded);
        Assert.Equal(1, hasher.Verifications);
    }

    /// <summary>§7 mục 5: 5 lần sai mật khẩu hiện tại khi đổi mật khẩu → khóa 15 phút, đổi security stamp; khi đang khóa thì không đổi được.</summary>
    [Fact]
    public async Task ChangePassword_WrongCurrentPassword_CountsTowardLockout()
    {
        var id = await Create("doi.sai");
        var stamp = (await User(id)).SecurityStamp;
        for (var i = 1; i <= 4; i++)
        {
            var e = await ChangeFails(id, "sai-mat-khau-" + i);
            Assert.Equal(UserAdministrationErrorKind.Validation, e.Kind);
            Assert.Equal("Mật khẩu hiện tại không đúng.", e.Message);
            Assert.Equal(i, (await User(id)).AccessFailedCount);
        }
        Assert.Equal(stamp, (await User(id)).SecurityStamp);
        var lockedOut = await ChangeFails(id, "sai-mat-khau-5");
        Assert.Equal(UserAdministrationErrorKind.LockedOut, lockedOut.Kind);
        Assert.Equal(UserAdministrationService.ChangePasswordLockedOutMessage, lockedOut.Message);
        var user = await User(id);
        Assert.True(user.LockoutEnd > DateTimeOffset.UtcNow.AddMinutes(14) && user.LockoutEnd <= DateTimeOffset.UtcNow.AddMinutes(15).AddSeconds(5));
        Assert.NotEqual(stamp, user.SecurityStamp);
        // Đang khóa: mật khẩu hiện tại đúng cũng bị từ chối, mật khẩu không đổi; đăng nhập cũng bị khóa.
        Assert.Equal(UserAdministrationErrorKind.LockedOut, (await ChangeFails(id, TestUser.Password)).Kind);
        Assert.True(await Run(async sp => await sp.GetRequiredService<AnalyzerUserManager>().CheckPasswordAsync((await sp.GetRequiredService<AnalyzerUserManager>().FindByIdAsync(id))!, TestUser.Password)));
        Assert.True((await SignIn("doi.sai", TestUser.Password)).IsLockedOut);
    }

    /// <summary>Bộ đếm dùng chung với đăng nhập: 3 lần đăng nhập sai + 2 lần đổi mật khẩu sai = khóa. Đổi thành công thì đặt lại bộ đếm.</summary>
    [Fact]
    public async Task ChangePassword_SharesCounterWithLogin_AndSuccessResetsIt()
    {
        var shared = await Create("dung.chung");
        for (var i = 0; i < 3; i++) Assert.False((await SignIn("dung.chung", "sai-" + i + "-mat-khau")).Succeeded);
        Assert.Equal(UserAdministrationErrorKind.Validation, (await ChangeFails(shared, "sai-mat-khau-a")).Kind);
        Assert.Equal(UserAdministrationErrorKind.LockedOut, (await ChangeFails(shared, "sai-mat-khau-b")).Kind);

        var reset = await Create("dat.lai");
        await ChangeFails(reset, "sai-mat-khau-a");
        await ChangeFails(reset, "sai-mat-khau-b");
        Assert.Equal(2, (await User(reset)).AccessFailedCount);
        await Run(sp => sp.GetRequiredService<UserAdministrationService>().ChangeOwnPasswordAsync(reset, TestUser.Password, "mat-khau-moi-2026"));
        Assert.Equal(0, (await User(reset)).AccessFailedCount);
    }
}

/// <summary>DEV-FIX-034A trên ứng dụng chạy thật (tiến trình con, Production, CSDL SQLite cô lập).</summary>
public sealed class DevFix034aHttpTests
{
    private static string Text(string html) => WebUtility.HtmlDecode(html);

    private static MultipartFormDataContent Upload(string html) => new()
    {
        { new StringContent(WebAppProcess.Antiforgery(html)), "__RequestVerificationToken" },
        { new StringContent(WebAppProcess.StudyToken(html)), "Token" },
        { new ByteArrayContent(Encoding.UTF8.GetBytes("Part,Operator,Trial,Measurement\nP01,OP01,1,6.25\n")), "ImportFile", "nhap.csv" }
    };

    /// <summary>BUG-046: <c>?handler=Preview&amp;handler=Preview</c> (và chữ thường) bị tính hạn mức tải lên như <c>?handler=Preview</c>; Razor vẫn chạy Preview.</summary>
    [Fact]
    public async Task DuplicateHandler_Upload_IsRateLimitedLikeSingleHandler()
    {
        await using var app = await WebAppProcess.StartAsync(["--RateLimiting:UploadPermitsPerMinute", "3"]);
        var id = await DevFix027bHttpTests.CreateGrrStudyAsync(app);
        using var engineer = app.CreateClient(TestUser.Engineer);
        var html = await engineer.GetStringAsync($"/GRR/{id}/Worksheet");
        var statuses = new List<HttpStatusCode>();
        foreach (var url in new[] { "?handler=Preview&handler=Preview", "?handler=preview&handler=Save", "?handler=Preview&handler=Preview", "?handler=Preview&handler=Preview" })
        {
            using var response = await engineer.PostAsync($"/GRR/{id}/Worksheet{url}", Upload(html));
            statuses.Add(response.StatusCode);
            if (response.StatusCode == HttpStatusCode.OK) Assert.Contains("name=\"importKey\"", await response.Content.ReadAsStringAsync());
            else Assert.Contains("Thao tác quá nhiều lần trong thời gian ngắn", Text(await response.Content.ReadAsStringAsync()));
        }
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests], statuses);
        using (var single = await engineer.PostAsync($"/GRR/{id}/Worksheet?handler=Preview", Upload(html)))
            Assert.Equal(HttpStatusCode.TooManyRequests, single.StatusCode);
    }

    /// <summary>BUG-046: phân tích đồng thời 1 / người áp dụng cả khi handler lặp hoặc kèm handler khác ở vị trí sau.</summary>
    [Fact]
    public async Task DuplicateHandler_Analysis_IsConcurrencyLimited()
    {
        await using var app = await WebAppProcess.StartAsync(["--RateLimiting:AnalysisConcurrencyPerUser", "1"]);
        var id = await DevFix027bHttpTests.CreateGrrStudyAsync(app);
        using var engineer = app.CreateClient(TestUser.Engineer);
        var html = await engineer.GetStringAsync($"/GRR/{id}/Worksheet");
        FormUrlEncodedContent Form() => new([new("__RequestVerificationToken", WebAppProcess.Antiforgery(html)),
            new("Token", WebAppProcess.StudyToken(html)), new("DatasetVersion", "0")]);
        var cookie = await app.CookieHeaderAsync(TestUser.Engineer);
        // DEV-FIX-076 (BUG-080): yêu cầu giữ chỗ (handler lặp) đã lấy chỗ khi lượt dò "?handler=Analyze" nhận 429 của giới hạn đồng thời — tín hiệu của
        // máy chủ thay cho Task.Delay(500), vốn không đủ khi thread pool của tiến trình web bị chiếm.
        using (var held = await ConcurrencyLimitProbe.HoldAsync(() => HeldRequest.OpenAsync(app, $"/GRR/{id}/Worksheet?handler=Analyze&handler=Analyze", cookie,
                   "application/x-www-form-urlencoded", 2048, "Token="), () => engineer.PostAsync($"/GRR/{id}/Worksheet?handler=Analyze", Form())))
        {
            Assert.False(held.HasResponse, "Lượt phân tích đang giữ chưa được có phản hồi.");
            foreach (var url in new[] { "?handler=Analyze&handler=Save", "?handler=Analyze", "?handler=analyze&handler=analyze" })
                using (var blocked = await engineer.PostAsync($"/GRR/{id}/Worksheet{url}", Form()))
                    Assert.True(blocked.StatusCode == HttpStatusCode.TooManyRequests, $"{url}: {(int)blocked.StatusCode}");
        }
        using var again = await ConcurrencyLimitProbe.UntilNotLimitedAsync(() => engineer.PostAsync($"/GRR/{id}/Worksheet?handler=Analyze&handler=Analyze", Form()));
        Assert.NotEqual(HttpStatusCode.TooManyRequests, again.StatusCode);
    }

    /// <summary>BUG-046: người thiếu quyền handler đích gửi thân 9 MiB với handler lặp nhận 403 ngay (&lt; 1 s), thân không bị đọc bỏ (không có [2701]).</summary>
    /// <remarks>DEV-FIX-076 (BUG-080): "trước khi đọc thân" không dựa vào đồng hồ — máy khách chỉ gửi 16 KiB của thân 9 MiB rồi giữ phần còn lại, nên 403
    /// chỉ có được khi máy chủ quyết định mà không chờ thân (xem <see cref="AuthFlowHttpTests.Upload9MiB_WithoutPermission_RejectedBeforeBodyIsRead"/>).
    /// Ngưỡng &lt; 1 s ở <see cref="DuplicateHandler_WithoutPermission_403WithinOneSecond"/> (nhóm hiệu năng).</remarks>
    [Fact]
    public Task DuplicateHandler_WithoutPermission_403BeforeBodyIsRead() => DuplicateHandlerWithoutPermissionAsync(measure: false);

    /// <summary>DEV-FIX-076 (BUG-080): ngưỡng &lt; 1 s (ADR-002 §9 mục 4) của cùng kịch bản — nhóm hiệu năng, không chạy ở lượt dưới tải.</summary>
    [Trait(TestCategories.Name, TestCategories.Performance)]
    [Fact]
    public Task DuplicateHandler_WithoutPermission_403WithinOneSecond() => DuplicateHandlerWithoutPermissionAsync(measure: true);

    private static async Task DuplicateHandlerWithoutPermissionAsync(bool measure)
    {
        await using var app = await WebAppProcess.StartAsync();
        var grr = await DevFix027bHttpTests.CreateGrrStudyAsync(app);
        var arr = await DevFix027bHttpTests.CreateArrStudyAsync(app);
        var dataEntry = await app.CookieHeaderAsync(TestUser.DataEntry);
        var viewer = await app.CookieHeaderAsync(TestUser.Viewer);
        foreach (var (who, header, path) in new[]
                 {
                     ("Nhập liệu", dataEntry, $"/GRR/{grr}/Worksheet?handler=Analyze&handler=Save"),
                     ("Nhập liệu", dataEntry, $"/GRR/{grr}/Worksheet?handler=Analyze&handler=Analyze"),
                     ("Nhập liệu", dataEntry, $"/GRR/{grr}/Worksheet?handler=aNaLyZe&handler=Preview"),
                     ("Nhập liệu", dataEntry, $"/ARR/{arr}/Worksheet?handler=Analyze&handler=Analyze"),
                     ("Người xem", viewer, $"/GRR/{grr}/Worksheet?handler=Preview&handler=x"),
                     ("Người xem", viewer, $"/ARR/{arr}/Import?handler=Preview&handler=Preview"),
                     ("Người xem", viewer, $"/GRR/{grr}/Worksheet?handler=Khong-co&handler=Save")
                 })
        {
            var watch = Stopwatch.StartNew();
            var (text, _) = await OversizedUploadClient.SendAsync(app.BaseAddress.Host, app.BaseAddress.Port, app.BaseAddress.Authority, path,
                9 * 1024 * 1024, extraHeaders: header);
            watch.Stop();
            Assert.True(text.StartsWith("HTTP/1.1 403", StringComparison.Ordinal), $"{who} {path}: {text[..Math.Min(text.Length, 200)]}");
            if (measure) Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), $"{who} {path}: {watch.Elapsed}");
        }
        await Task.Delay(300);
        Assert.DoesNotContain("[2701]", app.Log);
        Assert.Contains("Handler=Analyze ", await app.WaitForLogAsync("Handler=Analyze ")); // nhật ký [2702] ghi đúng handler được chọn, không nối "Analyze,Save"
        Assert.DoesNotContain("Handler=Analyze?Save", app.Log);
    }

    /// <summary>BUG-047: tên handler lạ (người chưa đăng nhập, mỗi lần một tên) vẫn được phục vụ bình thường.</summary>
    [Fact]
    public async Task AnonymousRandomHandlerNames_AreServedNormally()
    {
        await using var app = await WebAppProcess.StartAsync(WebAppProcess.RelaxedRateLimits);
        using var anonymous = app.CreateAnonymousClient();
        for (var i = 0; i < 200; i++)
        {
            using var response = await anonymous.GetAsync($"/Account/Login?handler={new string('h', 2000)}{i}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        using (var error = await anonymous.GetAsync("/StatusCode/404?handler=Khong-co")) Assert.True((int)error.StatusCode < 500, error.StatusCode.ToString());
        Assert.DoesNotContain("fail:", app.Log);
    }

    /// <summary>
    /// BUG-048 (thoái lui BUG-029): mọi trang có bố cục, kể cả <c>/Reports</c>, trang lỗi toàn vẹn của Tải lại và trang xem trước dựng lại sau
    /// khi xuất lỗi, không ghi Warning <c>DefaultAntiforgery[8]</c> khi người dùng đã đăng nhập (form Đăng xuất có antiforgery); phản hồi vẫn
    /// không được lưu đệm.
    /// </summary>
    [Fact]
    public async Task SignedInPages_LogNoAntiforgeryCacheWarning()
    {
        await using var app = await WebAppProcess.StartAsync(WebAppProcess.RelaxedRateLimits);
        Guid grr, grrRun, arr, arrRun, tampered, dup, dupRun;
        await using (var db = app.CreateDbContext())
        {
            (grr, grrRun) = await Task026Data.GrrWithRunAsync(db, "F34A-AF-G");
            (arr, arrRun) = await Task026Data.ArrWithRunAsync(db, "F34A-AF-A");
        }
        using var engineer = app.CreateClient(TestUser.Engineer);
        using (var export = await Task026Http.ExportAsync(engineer, "grr", grr, grrRun, "xlsx")) Assert.Equal(HttpStatusCode.OK, export.StatusCode);
        using (var export = await Task026Http.ExportAsync(engineer, "arr", arr, arrRun, "pdf")) Assert.Equal(HttpStatusCode.OK, export.StatusCode);
        await using (var db = app.CreateDbContext())
            tampered = await db.ReportRecords.Where(x => x.StudyId == arr).Select(x => x.Id).SingleAsync();
        // Mã báo cáo trùng (409, trang xem trước dựng lại có form Xuất).
        await using (var db = app.CreateDbContext())
            Assert.Equal(1, await db.ExecuteSqlRawInWriteTransactionAsync("UPDATE \"AnalysisStudies\" SET \"Code\" = 'F34A-AF-G-CU' WHERE \"Id\" = {0}", grr));
        await using (var db = app.CreateDbContext()) (dup, dupRun) = await Task026Data.GrrWithRunAsync(db, "F34A-AF-G");
        var mark = app.Log.Length;

        await using (var connection = new SqliteConnection($"Data Source={app.DatabasePath};Pooling=False"))
        {
            await connection.OpenAsync();
            await Task026Data.ExecuteAsync(connection, "DROP TRIGGER \"TR_ReportRecordContents_NoUpdate\"");
            Assert.Equal(1, await Task026Data.ExecuteAsync(connection,
                $"UPDATE ReportRecordContents SET Content = X'504B0304' WHERE ReportRecordId = '{tampered.ToString().ToUpperInvariant()}'"));
        }
        var pages = new[]
        {
            "/", "/Dashboard", "/Dashboard?search=khong-co-gi", "/Studies", $"/Studies/{grr}", $"/Studies/{arr}", "/Studies/Create", $"/Studies/{grr}/Edit",
            "/GRR", "/ARR", $"/GRR/{grr}/Worksheet", $"/GRR/{grr}/History", $"/GRR/{grr}/Results", $"/ARR/{arr}/Worksheet", $"/ARR/{arr}/Import",
            $"/ARR/{arr}/Results", "/Reports", "/Reports?search=F34A&pageNumber=2", $"/Reports?runId={grrRun}", $"/Reports/grr/{grr}/{grrRun}",
            $"/Reports/arr/{arr}/{arrRun}", $"/Reports/Versions/{Guid.NewGuid()}/Download", $"/Reports/Versions/{tampered}/Download",
            "/Admin/Users", "/Admin/Users/Create", "/Account/ChangePassword", "/Account/Logout", "/StatusCode/404", "/khong-co-trang"
        };
        foreach (var user in new[] { TestUser.Engineer, TestUser.Admin, TestUser.Viewer, TestUser.DataEntry, TestUser.Approver })
        {
            using var client = app.CreateClient(user);
            foreach (var url in pages)
            {
                using var response = await client.GetAsync(url);
                var tamperedDownload = url.EndsWith($"{tampered}/Download", StringComparison.Ordinal);
                Assert.True((int)response.StatusCode < 500 || (tamperedDownload && response.StatusCode == HttpStatusCode.InternalServerError),
                    $"{user.UserName} {url}: {(int)response.StatusCode}");
                if (url == "/Reports" || (tamperedDownload && response.StatusCode == HttpStatusCode.InternalServerError))
                {
                    var html = await response.Content.ReadAsStringAsync();
                    Assert.Contains("id=\"logout-form-topbar\"", html);
                    Assert.Contains("name=\"__RequestVerificationToken\"", html);
                    Assert.True(response.Headers.CacheControl?.NoStore, url);
                    Assert.True(response.Headers.CacheControl?.NoCache, url);
                    Assert.Contains("no-cache", response.Headers.Pragma.Select(p => p.Name));
                    if (tamperedDownload) Assert.Contains("id=\"report-integrity-error\"", html);
                }
            }
        }
        using (var conflict = await Task026Http.ExportAsync(engineer, "grr", dup, dupRun, "pdf"))
        {
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
            Assert.Contains("id=\"export-error\"", await conflict.Content.ReadAsStringAsync());
        }
        var log = await DevFix026aHttpTests.LogUntilSentinelAsync(app, engineer, mark, "F34A-AF-MOC");
        Assert.DoesNotContain("DefaultAntiforgery", log);
        Assert.DoesNotContain("have been overridden", log);
        Assert.Contains("[2702]", log); // các trang thiếu quyền đã thật sự được thử (403)
    }

    /// <summary>BUG-050: nút/liên kết thao tác chỉ hiện với vai trò có quyền của handler đích (bảng quyền ADR-002 §4.3).</summary>
    [Fact]
    public async Task ActionControls_FollowHandlerPermissions()
    {
        await using var app = await WebAppProcess.StartAsync(WebAppProcess.RelaxedRateLimits);
        Guid grr, grrRun, arr;
        await using (var db = app.CreateDbContext()) (grr, grrRun) = await Task026Data.GrrWithRunAsync(db, "F34A-UI");
        arr = await DevFix027bHttpTests.CreateArrStudyAsync(app);
        using (var engineer = app.CreateClient(TestUser.Engineer))
        using (var export = await Task026Http.ExportAsync(engineer, "grr", grr, grrRun, "xlsx")) Assert.Equal(HttpStatusCode.OK, export.StatusCode);

        // (vai trò, kiểm tra/lưu, nhập tệp, xuất, tải lại báo cáo, tạo nghiên cứu)
        foreach (var (user, edit, import, export, reload, create) in new[]
                 {
                     (TestUser.Engineer, true, true, true, true, true),
                     (TestUser.DataEntry, true, true, true, false, false),
                     (TestUser.Approver, false, false, true, true, false),
                     (TestUser.Viewer, false, false, false, false, false),
                     (TestUser.Admin, false, false, false, false, false)
                 })
        {
            using var client = app.CreateClient(user);
            var who = user.UserName;
            var worksheet = await client.GetStringAsync($"/GRR/{grr}/Worksheet");
            Assert.True(edit == worksheet.Contains("id=\"validate\""), $"{who}: Kiểm tra dữ liệu đã lưu");
            Assert.True(edit == worksheet.Contains("Lưu bản nháp"), $"{who}: Lưu bản nháp");
            Assert.True(import == worksheet.Contains("id=\"import-form\""), $"{who}: form Xem trước tệp");
            Assert.True(import == worksheet.Contains("handler=Preview"), $"{who}: action Preview");
            Assert.True(export == worksheet.Contains("handler=Export"), $"{who}: Xuất CSV/XLSX");
            Assert.True(export == worksheet.Contains("handler=Template"), $"{who}: Tải file mẫu");
            Assert.True((import || export) == Text(worksheet).Contains("Nhập và xuất dữ liệu"), $"{who}: khối Nhập và xuất");
            Assert.DoesNotContain("DEV-FIX-034A", worksheet);

            foreach (var url in new[] { "/Reports", $"/Studies/{grr}", $"/GRR/{grr}/Results" })
            {
                var html = await client.GetStringAsync(url);
                Assert.True(html.Contains("data-report-id="), $"{who} {url}: phải có dòng báo cáo");
                Assert.True(reload == html.Contains("/Reports/Versions/"), $"{who} {url}: Tải lại");
            }
            var dashboard = await client.GetStringAsync("/Dashboard?search=khong-co-nghien-cuu-nao");
            Assert.Contains("Không có nghiên cứu phù hợp", Text(dashboard));
            Assert.True(create == dashboard.Contains("href=\"/Studies/Create\""), $"{who}: Tạo nghiên cứu trên Tổng quan");

            using var import2 = await client.GetAsync($"/ARR/{arr}/Import");
            if (import)
            {
                var html = await import2.Content.ReadAsStringAsync();
                Assert.True(export == html.Contains("template=true"), $"{who}: Mẫu CSV/XLSX AR&R");
            }
            else Assert.Equal(HttpStatusCode.Forbidden, import2.StatusCode);
        }
    }

    /// <summary>
    /// BUG-049: thời gian đáp đăng nhập sai với tên không tồn tại tương đương tài khoản có thật (trước khi sửa: khoảng 2 ms so với 60 ms).
    /// Ngưỡng rộng (trung vị ca không tồn tại ≥ 50% ca có thật) để không phụ thuộc tải máy; test đơn vị đếm số lần băm ở trên là kiểm chặt.
    /// </summary>
    [Fact]
    public async Task FailedLogin_TimingDoesNotRevealWhetherAccountExists()
    {
        await using var app = await WebAppProcess.StartAsync(WebAppProcess.RelaxedRateLimits);
        var user = new TestUser("do.thoi.gian", Roles.Viewer);
        await TestAuth.EnsureUserAsync(app.DatabasePath, user);
        async Task<double> MeasureAsync(string name)
        {
            using var client = app.CreateAnonymousClient();
            var html = await client.GetStringAsync("/Account/Login");
            var form = new FormUrlEncodedContent([new("__RequestVerificationToken", WebAppProcess.Antiforgery(html)), new("UserName", name),
                new("Password", "mat-khau-sai-2026")]);
            var watch = Stopwatch.StartNew();
            using var response = await client.PostAsync("/Account/Login", form);
            var body = Text(await response.Content.ReadAsStringAsync());
            watch.Stop();
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains(MSA.Analyzer.Web.Pages.Account.LoginModel.InvalidCredentialsMessage, body);
            return watch.Elapsed.TotalMilliseconds;
        }
        await MeasureAsync("khong.ton.tai.khoi.dong");
        var real = new List<double>();
        var ghost = new List<double>();
        for (var i = 0; i < 4; i++)
        {
            real.Add(await MeasureAsync(user.UserName));
            ghost.Add(await MeasureAsync("khong.ton.tai." + i));
        }
        static double Median(List<double> values) { var s = values.Order().ToList(); return (s[s.Count / 2 - 1] + s[s.Count / 2]) / 2; }
        Assert.True(Median(ghost) >= 0.5 * Median(real), $"Có thật: {string.Join("; ", real)} ms; không tồn tại: {string.Join("; ", ghost)} ms");
    }

    /// <summary>§7 mục 5: đổi mật khẩu sai lần thứ 5 → tài khoản khóa, phiên bị đăng xuất, trang đăng nhập báo tiếng Việt; đăng nhập đúng vẫn bị khóa.</summary>
    [Fact]
    public async Task ChangePassword_FifthWrongCurrentPassword_LocksAndSignsOut()
    {
        await using var app = await WebAppProcess.StartAsync(WebAppProcess.RelaxedRateLimits);
        var user = new TestUser("doi.mk.khoa", Roles.MsaEngineer);
        var id = await TestAuth.EnsureUserAsync(app.DatabasePath, user);
        using var client = app.CreateAnonymousClient();
        using (var login = await TestAuth.PostLoginAsync(client, user.UserName, TestUser.Password)) Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        async Task<HttpResponseMessage> ChangeAsync(string current)
        {
            var html = await client.GetStringAsync("/Account/ChangePassword");
            return await client.PostAsync("/Account/ChangePassword", new FormUrlEncodedContent([
                new("__RequestVerificationToken", WebAppProcess.Antiforgery(html)), new("CurrentPassword", current),
                new("NewPassword", "mat-khau-moi-2026"), new("ConfirmPassword", "mat-khau-moi-2026")]));
        }
        for (var i = 1; i <= 4; i++)
        {
            using var wrong = await ChangeAsync("sai-mat-khau-" + i);
            Assert.Equal(HttpStatusCode.OK, wrong.StatusCode);
            Assert.Contains("Mật khẩu hiện tại không đúng.", Text(await wrong.Content.ReadAsStringAsync()));
        }
        using (var locked = await ChangeAsync("sai-mat-khau-5"))
        {
            Assert.Equal(HttpStatusCode.Redirect, locked.StatusCode);
            Assert.Equal("/Account/Login?LockedOut=True", locked.Headers.Location?.OriginalString);
            Assert.Contains(locked.Headers.GetValues("Set-Cookie"), v => v.StartsWith("MSA.Auth=;", StringComparison.Ordinal) && v.Contains("expires=Thu, 01 Jan 1970"));
        }
        var loginPage = Text(await client.GetStringAsync("/Account/Login?LockedOut=True"));
        Assert.Contains("id=\"locked-out-message\"", loginPage);
        Assert.Contains(UserAdministrationService.ChangePasswordLockedOutMessage, loginPage);
        using (var studies = await client.GetAsync("/Studies"))
        {
            Assert.Equal(HttpStatusCode.Redirect, studies.StatusCode);
            Assert.Contains("/Account/Login?ReturnUrl=", studies.Headers.Location?.OriginalString);
        }
        using (var again = await TestAuth.PostLoginAsync(app.CreateAnonymousClient(), user.UserName, TestUser.Password))
        {
            Assert.Equal(HttpStatusCode.OK, again.StatusCode);
            Assert.Contains("Tài khoản đang tạm khóa", Text(await again.Content.ReadAsStringAsync()));
        }
        await using var db = app.CreateDbContext();
        var account = await db.Users.AsNoTracking().SingleAsync(u => u.Id == id);
        Assert.True(account.LockoutEnd > DateTimeOffset.UtcNow.AddMinutes(14));
        Assert.Contains("Doi mat khau bi khoa, dang xuat: User=doi.mk.khoa", await app.WaitForLogAsync("Doi mat khau bi khoa, dang xuat: User=doi.mk.khoa"));
    }
}
