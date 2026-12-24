using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using MSA.Analyzer.Infrastructure.Entities;
using MSA.Analyzer.Infrastructure.Identity;
using MSA.Analyzer.Web.Hosting;

namespace MSA.Analyzer.Web.Security;

/// <summary>TASK-034 (ADR-002 §4.5): thời hạn phiên đọc từ cấu hình <c>Authentication:*</c>; giá trị sai thì dừng khi khởi động.</summary>
public sealed record AuthenticationSettings
{
    public const string IdleTimeoutMinutesKey = "Authentication:IdleTimeoutMinutes";
    public const string AbsoluteTimeoutHoursKey = "Authentication:AbsoluteTimeoutHours";
    public const int DefaultIdleTimeoutMinutes = 30;
    public const int DefaultAbsoluteTimeoutHours = 12;

    /// <summary>Hết hạn khi không thao tác (cookie trượt hạn).</summary>
    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromMinutes(DefaultIdleTimeoutMinutes);
    /// <summary>Hết hạn tuyệt đối tính từ lúc đăng nhập bằng mật khẩu, dù có thao tác.</summary>
    public TimeSpan AbsoluteTimeout { get; init; } = TimeSpan.FromHours(DefaultAbsoluteTimeoutHours);
    /// <summary>Chu kỳ kiểm security stamp: đổi vai trò/vô hiệu hóa có hiệu lực trong ≤ 1 phút (ADR-002 §4.5).</summary>
    public static readonly TimeSpan SecurityStampValidationInterval = TimeSpan.FromMinutes(1);

    public static AuthenticationSettings Read(IConfiguration configuration)
    {
        var idle = ReadPositive(configuration, IdleTimeoutMinutesKey, 24 * 60) ?? DefaultIdleTimeoutMinutes;
        var absolute = ReadPositive(configuration, AbsoluteTimeoutHoursKey, 7 * 24) ?? DefaultAbsoluteTimeoutHours;
        if (TimeSpan.FromMinutes(idle) > TimeSpan.FromHours(absolute))
            throw new InvalidOperationException($"Cấu hình '{IdleTimeoutMinutesKey}' ({idle}) không được lớn hơn '{AbsoluteTimeoutHoursKey}' ({absolute} giờ).");
        return new() { IdleTimeout = TimeSpan.FromMinutes(idle), AbsoluteTimeout = TimeSpan.FromHours(absolute) };
    }

    private static int? ReadPositive(IConfiguration configuration, string key, int max)
    {
        var value = configuration[key];
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0 && number <= max) return number;
        throw new InvalidOperationException($"Cấu hình '{key}' = '{value}' không hợp lệ: phải là số nguyên dương tối đa {max}.");
    }
}

/// <summary>
/// TASK-034: SignInManager của ứng dụng. Tài khoản vô hiệu hóa không đăng nhập được; cookie mang thời điểm đăng nhập bằng mật khẩu
/// (<see cref="AnalyzerClaimTypes.AuthTime"/>) để áp hết hạn tuyệt đối 12 giờ dù cookie trượt hạn.
/// </summary>
public sealed class AnalyzerSignInManager(
    UserManager<ApplicationUser> userManager,
    IHttpContextAccessor contextAccessor,
    IUserClaimsPrincipalFactory<ApplicationUser> claimsFactory,
    IOptions<IdentityOptions> optionsAccessor,
    ILogger<SignInManager<ApplicationUser>> logger,
    IAuthenticationSchemeProvider schemes,
    IUserConfirmation<ApplicationUser> confirmation,
    TimeProvider time)
    : SignInManager<ApplicationUser>(userManager, contextAccessor, claimsFactory, optionsAccessor, logger, schemes, confirmation)
{
    public override async Task<bool> CanSignInAsync(ApplicationUser user) => user.IsActive && await base.CanSignInAsync(user);

    /// <summary>Hash mật khẩu ngẫu nhiên dùng cho lần băm giả (tạo một lần cho mỗi tiến trình, cùng thuật toán và số vòng lặp).</summary>
    private static string? dummyPasswordHash;

    /// <summary>
    /// DEV-FIX-034A (BUG-049): tên đăng nhập không tồn tại vẫn băm mật khẩu một lần (với hash giả), để thời gian đáp bằng tài khoản có thật
    /// nhập sai mật khẩu; kết quả và thông điệp không đổi (<see cref="SignInResult.Failed"/>, thông điệp chung). Bản gốc trả ngay khi
    /// không tìm thấy người dùng (khoảng 2 ms so với khoảng 60 ms), nên dò được tài khoản có tồn tại hay không qua thời gian đáp.
    /// </summary>
    public override async Task<SignInResult> PasswordSignInAsync(string userName, string password, bool isPersistent, bool lockoutOnFailure)
    {
        var user = await UserManager.FindByNameAsync(userName);
        if (user is null)
        {
            SpendPasswordHashTime(password);
            return SignInResult.Failed;
        }
        return await PasswordSignInAsync(user, password, isPersistent, lockoutOnFailure);
    }

    /// <summary>
    /// DEV-FIX-034A (BUG-049): lớp gốc trả <c>NotAllowed</c> (tài khoản vô hiệu hóa) hoặc <c>LockedOut</c> <b>trước</b> khi băm mật khẩu;
    /// băm giả ở các nhánh đó để thời gian đáp tương đương. Thuật toán kiểm mật khẩu và khóa tài khoản giữ nguyên lớp gốc.
    /// </summary>
    public override async Task<SignInResult> CheckPasswordSignInAsync(ApplicationUser user, string password, bool lockoutOnFailure)
    {
        if (!await CanSignInAsync(user) || await IsLockedOut(user)) SpendPasswordHashTime(password);
        return await base.CheckPasswordSignInAsync(user, password, lockoutOnFailure);
    }

    /// <summary>Một lần kiểm mật khẩu với hash giả: tốn đúng thời gian của một lần kiểm thật, kết quả bị bỏ.</summary>
    private void SpendPasswordHashTime(string? password)
    {
        var hasher = UserManager.PasswordHasher;
        var hash = Volatile.Read(ref dummyPasswordHash);
        if (hash is null)
        {
            hash = hasher.HashPassword(new ApplicationUser(), Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24)));
            hash = Interlocked.CompareExchange(ref dummyPasswordHash, hash, null) ?? hash;
        }
        _ = hasher.VerifyHashedPassword(new ApplicationUser(), hash, password ?? "");
    }

    public override Task SignInWithClaimsAsync(ApplicationUser user, AuthenticationProperties? authenticationProperties, IEnumerable<Claim> additionalClaims)
    {
        var claims = additionalClaims.ToList();
        if (!claims.Any(c => c.Type == AnalyzerClaimTypes.AuthTime))
            claims.Add(AuthTimeClaim(time.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)));
        authenticationProperties ??= new AuthenticationProperties();
        authenticationProperties.IsPersistent = false; // ADR-002 §4.5: không có "ghi nhớ đăng nhập"
        return base.SignInWithClaimsAsync(user, authenticationProperties, claims);
    }

    /// <summary>Cấp lại cookie (sau khi đổi mật khẩu) nhưng giữ thời điểm đăng nhập gốc, để không kéo dài hạn tuyệt đối.</summary>
    public Task RefreshKeepingAuthTimeAsync(ApplicationUser user, ClaimsPrincipal current)
    {
        var authTime = current.FindFirst(AnalyzerClaimTypes.AuthTime)?.Value;
        return SignInWithClaimsAsync(user, new AuthenticationProperties(), authTime is null ? [] : [AuthTimeClaim(authTime)]);
    }

    public static Claim AuthTimeClaim(string unixSeconds) => new(AnalyzerClaimTypes.AuthTime, unixSeconds, ClaimValueTypes.Integer64);
}

/// <summary>TASK-034 (ADR-002 §4.1, §4.4 mục 1, §4.5): xác thực cookie Identity, chính sách mặc định từ chối.</summary>
public static class AuthenticationSetup
{
    public const string CookieName = "MSA.Auth";
    public const string LoginPath = "/Account/Login";
    public const string LogoutPath = "/Account/Logout";
    public const string ChangePasswordPath = "/Account/ChangePassword";

    public static IServiceCollection AddAnalyzerAuthentication(this IServiceCollection services, DeploymentSettings deployment,
        AuthenticationSettings settings)
    {
        services.AddSingleton(settings);
        services.AddHttpContextAccessor();
        services.AddScoped<MSA.Analyzer.Core.Security.ICurrentUser, HttpContextCurrentUser>();
        // TASK-035: IP và mã yêu cầu cho nhật ký kiểm toán (thay bản mặc định không có HTTP của Infrastructure).
        services.AddScoped<MSA.Analyzer.Core.Auditing.IAuditRequestContext, HttpContextAuditRequestContext>();
        new IdentityBuilder(typeof(ApplicationUser), typeof(IdentityRole), services).AddSignInManager<AnalyzerSignInManager>();
        // SignInManager.SignOutAsync đăng xuất cả External/TwoFactor nên cần đủ các scheme cookie của Identity; chỉ Application được dùng.
        services.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies();
        services.ConfigureApplicationCookie(options =>
        {
            options.Cookie.Name = CookieName;
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Lax;
            // ADR-004 §4.3: Secure khi yêu cầu qua HTTPS (Cookies:SecurePolicy=Always: luôn Secure).
            options.Cookie.SecurePolicy = deployment.CookieSecurePolicy;
            options.ExpireTimeSpan = settings.IdleTimeout;
            options.SlidingExpiration = true;
            options.LoginPath = LoginPath;
            options.LogoutPath = LogoutPath;
            options.AccessDeniedPath = LoginPath;
            options.ReturnUrlParameter = "ReturnUrl";
            // Thiếu quyền: 403 (trang tiếng Việt qua /StatusCode/403), không chuyển hướng.
            // Chưa đăng nhập: chuyển về đăng nhập; thân yêu cầu chưa đọc thì đóng kết nối (RejectedRequest).
            options.Events.OnRedirectToLogin = context =>
            {
                RejectedRequest.CloseIfBodyPending(context.HttpContext);
                context.Response.Redirect(context.RedirectUri);
                return Task.CompletedTask;
            };
            options.Events.OnRedirectToAccessDenied = context =>
            {
                RejectedRequest.CloseIfBodyPending(context.HttpContext);
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return Task.CompletedTask;
            };
            options.Events.OnValidatePrincipal = ValidatePrincipalAsync;
        });
        services.AddOptions<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme)
            .Configure<TimeProvider>((options, time) => options.TimeProvider = time);
        services.AddOptions<SecurityStampValidatorOptions>().Configure<TimeProvider>((options, time) =>
        {
            options.ValidationInterval = AuthenticationSettings.SecurityStampValidationInterval;
            options.TimeProvider = time;
            // Làm mới principal (đổi vai trò) nhưng giữ thời điểm đăng nhập gốc.
            options.OnRefreshingPrincipal = context =>
            {
                if (context.CurrentPrincipal?.FindFirst(AnalyzerClaimTypes.AuthTime) is { } authTime &&
                    context.NewPrincipal?.Identity is ClaimsIdentity identity && !identity.HasClaim(c => c.Type == AnalyzerClaimTypes.AuthTime))
                    identity.AddClaim(AnalyzerSignInManager.AuthTimeClaim(authTime.Value));
                return Task.CompletedTask;
            };
        });
        services.AddAuthorization(options =>
            options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
        return services;
    }

    /// <summary>Hết hạn tuyệt đối (từ lúc đăng nhập) rồi tới kiểm security stamp mỗi phút.</summary>
    public static async Task ValidatePrincipalAsync(CookieValidatePrincipalContext context)
    {
        var services = context.HttpContext.RequestServices;
        var settings = services.GetRequiredService<AuthenticationSettings>();
        var now = services.GetRequiredService<TimeProvider>().GetUtcNow();
        if (!IsWithinAbsoluteLifetime(context.Principal, now, settings.AbsoluteTimeout))
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(IdentityConstants.ApplicationScheme);
            return;
        }
        await SecurityStampValidator.ValidatePrincipalAsync(context);
    }

    public static bool IsWithinAbsoluteLifetime(ClaimsPrincipal? principal, DateTimeOffset now, TimeSpan absolute)
    {
        if (principal?.FindFirst(AnalyzerClaimTypes.AuthTime)?.Value is not { } value ||
            !long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var seconds)) return false;
        var authTime = DateTimeOffset.FromUnixTimeSeconds(seconds);
        return authTime <= now + TimeSpan.FromMinutes(5) && now - authTime < absolute;
    }
}
