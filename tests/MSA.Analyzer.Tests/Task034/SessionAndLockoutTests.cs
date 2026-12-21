using Microsoft.Extensions.Configuration;
using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Identity;
using MSA.Analyzer.Tests.Hosting;
using MSA.Analyzer.Web.Hosting;
using MSA.Analyzer.Web.Security;

namespace MSA.Analyzer.Tests.Task034;

/// <summary>
/// TASK-034 (ADR-002 §9 mục 5, 6, 7): khóa tài khoản, hết hạn phiên và thu hồi quyền kiểm bằng <b>đồng hồ giả</b>.
/// Chạy cấu hình xác thực thật của ứng dụng (<see cref="AuthenticationSetup.AddAnalyzerAuthentication"/>, Identity lõi của Infrastructure,
/// CSDL SQLite tạm đã migrate) trên Kestrel trong tiến trình test, thay <see cref="TimeProvider"/> bằng <see cref="ManualTimeProvider"/>.
/// Ứng dụng chạy thật (tiến trình con) không nhận đồng hồ giả, nên không có cấu hình "dời giờ" nào trong sản phẩm.
/// </summary>
public sealed class SessionAndLockoutTests
{
    private sealed class Harness : IAsyncDisposable
    {
        public ManualTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 12, 21, 1, 0, 0, TimeSpan.Zero));
        public string Directory { get; } = TestTempDirectories.Create("msa-task034-");
        public string ConnectionString => $"Data Source={Path.Combine(Directory, "s.db")};Pooling=False";
        public WebApplication App { get; private set; } = null!;
        public Uri BaseAddress { get; private set; } = null!;

        public static async Task<Harness> StartAsync()
        {
            var harness = new Harness();
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Logging.ClearProviders();
            builder.Services.AddSingleton<TimeProvider>(harness.Clock);
            builder.Services.AddDbContext<AnalyzerDbContext>(o => o.UseSqlite(harness.ConnectionString));
            builder.Services.AddAnalyzerIdentityCore();
            builder.Services.AddScoped<UserAdministrationService>();
            builder.Services.AddAnalyzerAuthentication(new DeploymentSettings(), new AuthenticationSettings());
            var app = builder.Build();
            await using (var scope = app.Services.CreateAsyncScope())
                await scope.ServiceProvider.GetRequiredService<AnalyzerDbContext>().Database.MigrateAsync();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapPost("/login", async (HttpContext http, AnalyzerSignInManager signIn) =>
            {
                var form = await http.Request.ReadFormAsync();
                var result = await signIn.PasswordSignInAsync(form["u"].ToString(), form["p"].ToString(), false, true);
                return result.Succeeded ? Results.Ok("ok") : Results.Text(result.IsLockedOut ? "locked" : "failed", statusCode: 401);
            }).AllowAnonymous();
            app.MapGet("/me", (ClaimsPrincipal user) =>
                Results.Text(user.Identity!.Name + "|" + string.Join(",", user.RoleCodes().Order()) + "|" + user.HasPermission(Permissions.AnalysisRun)));
            await app.StartAsync();
            harness.App = app;
            harness.BaseAddress = new Uri(app.Urls.First());
            return harness;
        }

        public HttpClient Client() => new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = true, CookieContainer = new CookieContainer() })
        { BaseAddress = BaseAddress };

        public async Task<string> CreateUserAsync(string name, params string[] roles)
        {
            await using var scope = App.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<UserAdministrationService>()
                .CreateAsync(name, name, roles, TestUser.Password, mustChangePassword: false);
        }

        public async Task<T> WithAccountsAsync<T>(Func<UserAdministrationService, AnalyzerUserManager, Task<T>> action)
        {
            await using var scope = App.Services.CreateAsyncScope();
            return await action(scope.ServiceProvider.GetRequiredService<UserAdministrationService>(),
                scope.ServiceProvider.GetRequiredService<AnalyzerUserManager>());
        }

        public async ValueTask DisposeAsync()
        {
            if (App is not null) { await App.StopAsync(); await App.DisposeAsync(); }
            SqliteConnection.ClearAllPools();
            TestTempDirectories.TryDelete(Directory);
        }
    }

    private static async Task<HttpStatusCode> LoginAsync(HttpClient client, string user, string password = TestUser.Password)
    {
        using var response = await client.PostAsync("/login", new FormUrlEncodedContent([new("u", user), new("p", password)]));
        return response.StatusCode;
    }

    private static async Task<(HttpStatusCode Status, string Body)> MeAsync(HttpClient client)
    {
        using var response = await client.GetAsync("/me");
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    /// <summary>ADR-002 §9 mục 6: không thao tác 30 phút → phải đăng nhập lại; thao tác đều đặn thì phiên trượt hạn.</summary>
    [Fact]
    public async Task IdleTimeout_ThirtyMinutes_Sliding()
    {
        await using var h = await Harness.StartAsync();
        await h.CreateUserAsync("idle.user", Roles.Viewer);
        using var client = h.Client();
        Assert.Equal(HttpStatusCode.OK, await LoginAsync(client, "idle.user"));
        for (var i = 0; i < 6; i++)
        {
            h.Clock.Advance(TimeSpan.FromMinutes(20)); // > nửa hạn trượt: cookie được cấp lại
            Assert.Equal(HttpStatusCode.OK, (await MeAsync(client)).Status);
        }
        h.Clock.Advance(TimeSpan.FromMinutes(30) + TimeSpan.FromSeconds(1));
        var expired = await MeAsync(client);
        Assert.Equal(HttpStatusCode.Redirect, expired.Status);
    }

    /// <summary>ADR-002 §9 mục 6: quá 12 giờ kể từ lúc đăng nhập → phải đăng nhập lại dù vẫn thao tác.</summary>
    [Fact]
    public async Task AbsoluteTimeout_TwelveHours_EvenWithActivity()
    {
        await using var h = await Harness.StartAsync();
        await h.CreateUserAsync("ca.dai", Roles.Viewer);
        using var client = h.Client();
        Assert.Equal(HttpStatusCode.OK, await LoginAsync(client, "ca.dai"));
        var elapsed = TimeSpan.Zero;
        while (elapsed + TimeSpan.FromMinutes(20) < TimeSpan.FromHours(12))
        {
            h.Clock.Advance(TimeSpan.FromMinutes(20));
            elapsed += TimeSpan.FromMinutes(20);
            Assert.True((await MeAsync(client)).Status == HttpStatusCode.OK, $"Sau {elapsed}: phiên phải còn hiệu lực.");
        }
        h.Clock.Advance(TimeSpan.FromHours(12) - elapsed + TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.Redirect, (await MeAsync(client)).Status);
        // Đăng nhập lại thì được.
        Assert.Equal(HttpStatusCode.OK, await LoginAsync(client, "ca.dai"));
        Assert.Equal(HttpStatusCode.OK, (await MeAsync(client)).Status);
    }

    /// <summary>ADR-002 §9 mục 7: vô hiệu hóa tài khoản đang đăng nhập có hiệu lực ở yêu cầu kế tiếp sau ≤ 1 phút.</summary>
    [Fact]
    public async Task Deactivate_WhileSignedIn_TakesEffectWithinOneMinute()
    {
        await using var h = await Harness.StartAsync();
        await h.CreateUserAsync("quantri.1", Roles.Admin);
        var id = await h.CreateUserAsync("bi.khoa", Roles.MsaEngineer);
        using var client = h.Client();
        Assert.Equal(HttpStatusCode.OK, await LoginAsync(client, "bi.khoa"));
        Assert.Equal(HttpStatusCode.OK, (await MeAsync(client)).Status);
        await h.WithAccountsAsync(async (accounts, _) =>
        {
            var stamp = (await accounts.GetAsync(id))!.ConcurrencyStamp;
            await accounts.SetActiveAsync(id, stamp, active: false);
            return 0;
        });
        h.Clock.Advance(TimeSpan.FromSeconds(61));
        Assert.Equal(HttpStatusCode.Redirect, (await MeAsync(client)).Status);
        // Không đăng nhập lại được.
        Assert.Equal(HttpStatusCode.Unauthorized, await LoginAsync(client, "bi.khoa"));
    }

    /// <summary>
    /// ADR-002 §9 mục 7: đổi vai trò người đang đăng nhập có hiệu lực ở yêu cầu kế tiếp sau ≤ 1 phút. Đổi vai trò đổi security stamp nên
    /// phiên cũ bị hủy (phải đăng nhập lại) thay vì tiếp tục với quyền cũ; đăng nhập lại thì nhận vai trò mới.
    /// </summary>
    [Fact]
    public async Task RoleChange_WhileSignedIn_TakesEffectWithinOneMinute()
    {
        await using var h = await Harness.StartAsync();
        await h.CreateUserAsync("quantri.2", Roles.Admin);
        var id = await h.CreateUserAsync("doi.vaitro", Roles.MsaEngineer);
        using var client = h.Client();
        Assert.Equal(HttpStatusCode.OK, await LoginAsync(client, "doi.vaitro"));
        Assert.Equal("doi.vaitro|MsaEngineer|True", (await MeAsync(client)).Body);
        await h.WithAccountsAsync(async (accounts, _) =>
        {
            var stamp = (await accounts.GetAsync(id))!.ConcurrencyStamp;
            await accounts.UpdateAsync(id, stamp, "doi.vaitro", [Roles.Viewer]);
            return 0;
        });
        // Trong khoảng kiểm 1 phút: vẫn là phiên cũ.
        h.Clock.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal("doi.vaitro|MsaEngineer|True", (await MeAsync(client)).Body);
        h.Clock.Advance(TimeSpan.FromSeconds(31));
        Assert.Equal(HttpStatusCode.Redirect, (await MeAsync(client)).Status);
        Assert.Equal(HttpStatusCode.OK, await LoginAsync(client, "doi.vaitro"));
        var after = await MeAsync(client);
        Assert.Equal(HttpStatusCode.OK, after.Status);
        Assert.Equal("doi.vaitro|Viewer|False", after.Body);
    }

    /// <summary>ADR-002 §9 mục 5: sai 5 lần → khóa 15 phút (đúng mật khẩu cũng bị từ chối); sau 15 phút đăng nhập được. Áp dụng cả Admin.</summary>
    [Theory]
    [InlineData(Roles.MsaEngineer)]
    [InlineData(Roles.Admin)]
    public async Task FiveFailures_LockFifteenMinutes_ThenUnlocked(string role)
    {
        await using var h = await Harness.StartAsync();
        await h.CreateUserAsync("doan.sai", role);
        using var client = h.Client();
        for (var i = 0; i < 4; i++) Assert.Equal(HttpStatusCode.Unauthorized, await LoginAsync(client, "doan.sai", "sai-mat-khau-" + i));
        using (var fifth = await client.PostAsync("/login", new FormUrlEncodedContent([new("u", "doan.sai"), new("p", "sai-lan-5")])))
            Assert.Equal("locked", await fifth.Content.ReadAsStringAsync());
        using (var correct = await client.PostAsync("/login", new FormUrlEncodedContent([new("u", "doan.sai"), new("p", TestUser.Password)])))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, correct.StatusCode);
            Assert.Equal("locked", await correct.Content.ReadAsStringAsync());
        }
        h.Clock.Advance(TimeSpan.FromMinutes(15) - TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.Unauthorized, await LoginAsync(client, "doan.sai"));
        h.Clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(HttpStatusCode.OK, await LoginAsync(client, "doan.sai"));
        // Đếm sai được đặt lại sau khi khóa: 4 lần sai tiếp theo chưa khóa.
        using var other = h.Client();
        for (var i = 0; i < 4; i++) Assert.Equal(HttpStatusCode.Unauthorized, await LoginAsync(other, "doan.sai", "sai-" + i));
        Assert.Equal(HttpStatusCode.OK, await LoginAsync(other, "doan.sai"));
    }

    /// <summary>Cookie đăng nhập: tên riêng, HttpOnly, SameSite=Lax, không lưu bền (không có "ghi nhớ đăng nhập").</summary>
    [Fact]
    public async Task AuthCookie_IsHttpOnly_Lax_SessionOnly()
    {
        await using var h = await Harness.StartAsync();
        await h.CreateUserAsync("cookie.user", Roles.Viewer);
        using var client = new HttpClient(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false }) { BaseAddress = h.BaseAddress };
        using var response = await client.PostAsync("/login", new FormUrlEncodedContent([new("u", "cookie.user"), new("p", TestUser.Password)]));
        var setCookie = Assert.Single(response.Headers.GetValues("Set-Cookie"), c => c.StartsWith(AuthenticationSetup.CookieName + "=", StringComparison.Ordinal));
        Assert.Contains("httponly", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("expires=", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("max-age", setCookie, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(null, null, 30, 12)]
    [InlineData("15", "8", 15, 8)]
    public void AuthenticationSettings_ReadValidValues(string? idle, string? absolute, int idleMinutes, int absoluteHours)
    {
        var settings = AuthenticationSettings.Read(Config(idle, absolute));
        Assert.Equal(TimeSpan.FromMinutes(idleMinutes), settings.IdleTimeout);
        Assert.Equal(TimeSpan.FromHours(absoluteHours), settings.AbsoluteTimeout);
    }

    [Theory]
    [InlineData("0", null)]
    [InlineData("-5", null)]
    [InlineData("abc", null)]
    [InlineData(null, "0")]
    [InlineData("600", "2")] // trượt hạn dài hơn hạn tuyệt đối
    public void AuthenticationSettings_InvalidValues_StopStartupWithKeyName(string? idle, string? absolute)
    {
        var e = Assert.Throws<InvalidOperationException>(() => AuthenticationSettings.Read(Config(idle, absolute)));
        Assert.Contains("Authentication:", e.Message);
    }

    private static Microsoft.Extensions.Configuration.IConfiguration Config(string? idle, string? absolute) =>
        new Microsoft.Extensions.Configuration.ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [AuthenticationSettings.IdleTimeoutMinutesKey] = idle,
            [AuthenticationSettings.AbsoluteTimeoutHoursKey] = absolute
        }).Build();

    [Fact]
    public void AbsoluteLifetime_RejectsMissingOrFutureOrExpiredAuthTime()
    {
        var now = DateTimeOffset.UnixEpoch.AddDays(20000);
        ClaimsPrincipal With(DateTimeOffset? at) => new(new ClaimsIdentity(at is null ? [] :
            [AnalyzerSignInManager.AuthTimeClaim(at.Value.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture))], "t"));
        Assert.False(AuthenticationSetup.IsWithinAbsoluteLifetime(With(null), now, TimeSpan.FromHours(12)));
        Assert.True(AuthenticationSetup.IsWithinAbsoluteLifetime(With(now.AddHours(-11)), now, TimeSpan.FromHours(12)));
        Assert.False(AuthenticationSetup.IsWithinAbsoluteLifetime(With(now.AddHours(-12)), now, TimeSpan.FromHours(12)));
        Assert.False(AuthenticationSetup.IsWithinAbsoluteLifetime(With(now.AddHours(1)), now, TimeSpan.FromHours(12)));
    }
}
