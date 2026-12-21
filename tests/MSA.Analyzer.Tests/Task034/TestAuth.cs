using System.Collections.Concurrent;
using System.Net;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Identity;
using MSA.Analyzer.Tests.Http;
using MSA.Analyzer.Web.Security;

namespace MSA.Analyzer.Tests.Task034;

/// <summary>Tài khoản dùng trong test HTTP (TASK-034). Mật khẩu chỉ dùng cho CSDL tạm của test.</summary>
public sealed record TestUser(string UserName, params string[] Roles)
{
    public const string Password = "Mat-khau-thu-nghiem-2026";

    /// <summary>Mặc định của <see cref="WebAppProcess.CreateClient()"/>: Kỹ sư MSA (mọi thao tác nghiệp vụ hiện có).</summary>
    public static readonly TestUser Engineer = new("kysu.test", Core.Security.Roles.MsaEngineer);
    public static readonly TestUser Admin = new("quantri.test", Core.Security.Roles.Admin);
    public static readonly TestUser DataEntry = new("nhaplieu.test", Core.Security.Roles.DataEntry);
    public static readonly TestUser Approver = new("pheduyet.test", Core.Security.Roles.Approver);
    public static readonly TestUser Viewer = new("nguoixem.test", Core.Security.Roles.Viewer);

    public static TestUser ForRole(string role) => role switch
    {
        Core.Security.Roles.Admin => Admin,
        Core.Security.Roles.MsaEngineer => Engineer,
        Core.Security.Roles.DataEntry => DataEntry,
        Core.Security.Roles.Approver => Approver,
        Core.Security.Roles.Viewer => Viewer,
        _ => throw new ArgumentOutOfRangeException(nameof(role))
    };
}

/// <summary>
/// TASK-034: tạo tài khoản trực tiếp trong CSDL SQLite cô lập của ứng dụng chạy thật (qua <see cref="UserAdministrationService"/>, cùng
/// chính sách mật khẩu của ứng dụng) và đăng nhập qua trang <c>/Account/Login</c> thật. Mỗi người dùng chỉ đăng nhập một lần cho mỗi
/// tiến trình ứng dụng; cookie được chép vào mọi client của người đó.
/// </summary>
public static class TestAuth
{
    public static ServiceProvider IdentityServices(string connectionString)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AnalyzerDbContext>(o => o.UseSqlite(connectionString));
        services.AddAnalyzerIdentityCore();
        services.AddScoped<ICurrentUser, NoCurrentUser>();
        services.AddScoped<UserAdministrationService>();
        return services.BuildServiceProvider();
    }

    /// <summary>Tạo tài khoản (không phải đổi mật khẩu) nếu chưa có; trả Id.</summary>
    public static async Task<string> EnsureUserAsync(string databasePath, TestUser user, string password = TestUser.Password,
        bool mustChangePassword = false)
    {
        await using var provider = IdentityServices($"Data Source={databasePath};Pooling=False");
        await using var scope = provider.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<AnalyzerUserManager>();
        if (await users.FindByNameAsync(user.UserName) is { } existing) return existing.Id;
        var id = await scope.ServiceProvider.GetRequiredService<UserAdministrationService>()
            .CreateAsync(user.UserName, "Người thử " + user.UserName, user.Roles, password, mustChangePassword);
        SqliteConnection.ClearAllPools();
        return id;
    }

    /// <summary>Đăng nhập bằng trang thật; trả cookie <see cref="AuthenticationSetup.CookieName"/>.</summary>
    public static async Task<Cookie> LoginAsync(Uri baseAddress, string userName, string password)
    {
        var cookies = new CookieContainer();
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = true, CookieContainer = cookies })
        { BaseAddress = baseAddress, Timeout = TimeSpan.FromMinutes(2) };
        using var response = await PostLoginAsync(client, userName, password);
        if (response.StatusCode != HttpStatusCode.Redirect)
            throw new InvalidOperationException($"Đăng nhập {userName} không thành công: {(int)response.StatusCode}\n" +
                await response.Content.ReadAsStringAsync());
        return cookies.GetCookies(baseAddress).Cast<Cookie>().SingleOrDefault(c => c.Name == AuthenticationSetup.CookieName)
            ?? throw new InvalidOperationException("Không thấy cookie đăng nhập.");
    }

    /// <summary>GET trang đăng nhập (lấy antiforgery) rồi POST tên/mật khẩu bằng client đã cho.</summary>
    public static async Task<HttpResponseMessage> PostLoginAsync(HttpClient client, string userName, string password, string? returnUrl = null)
    {
        var html = await client.GetStringAsync("/Account/Login");
        var form = new List<KeyValuePair<string, string>>
        {
            new("__RequestVerificationToken", WebAppProcess.Antiforgery(html)), new("UserName", userName), new("Password", password)
        };
        if (returnUrl is not null) form.Add(new("ReturnUrl", returnUrl));
        return await client.PostAsync("/Account/Login", new FormUrlEncodedContent(form));
    }
}

/// <summary>
/// Handler HTTP đăng nhập lười: ở yêu cầu đầu tiên lấy cookie đăng nhập của người dùng (tạo tài khoản + đăng nhập một lần cho mỗi ứng dụng)
/// rồi đặt vào <see cref="CookieContainer"/> của client.
/// </summary>
internal sealed class SignedInHandler(Func<Task<Cookie>> cookie, CookieContainer container, Uri baseAddress) : DelegatingHandler
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private bool ready;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (!ready)
        {
            await gate.WaitAsync(cancellationToken);
            try
            {
                if (!ready)
                {
                    var value = await cookie();
                    container.Add(baseAddress, new Cookie(value.Name, value.Value, "/") { HttpOnly = true });
                    ready = true;
                }
            }
            finally { gate.Release(); }
        }
        return await base.SendAsync(request, cancellationToken);
    }
}

/// <summary>Bộ nhớ cookie theo người dùng cho một tiến trình ứng dụng.</summary>
internal sealed class SessionCache
{
    private readonly ConcurrentDictionary<string, Lazy<Task<Cookie>>> sessions = new(StringComparer.Ordinal);

    public Task<Cookie> GetAsync(WebAppProcess app, TestUser user) => sessions.GetOrAdd(user.UserName, _ => new Lazy<Task<Cookie>>(async () =>
    {
        await TestAuth.EnsureUserAsync(app.DatabasePath, user);
        return await TestAuth.LoginAsync(app.BaseAddress, user.UserName, TestUser.Password);
    })).Value;
}
