using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Entities;

namespace MSA.Analyzer.Infrastructure.Identity;

/// <summary>Loại claim riêng của ứng dụng trong cookie đăng nhập.</summary>
public static class AnalyzerClaimTypes
{
    public const string DisplayName = "msa:display_name";
    /// <summary>Có mặt (giá trị "true") khi tài khoản đang dùng mật khẩu tạm và phải đổi trước khi làm việc khác.</summary>
    public const string MustChangePassword = "msa:must_change_password";
    /// <summary>Thời điểm đăng nhập bằng mật khẩu (Unix giây, UTC). Giữ nguyên khi cookie trượt hạn hoặc làm mới security stamp.</summary>
    public const string AuthTime = "msa:auth_time";
}

/// <summary>
/// TASK-034 (ADR-002 §4.1, §4.5): đăng ký Identity cục bộ (lõi + kho EF trên <see cref="AnalyzerDbContext"/>) và chính sách mật khẩu,
/// khóa tài khoản. Không phụ thuộc ASP.NET Core: tầng Web thêm SignInManager và cookie.
/// </summary>
public static class AnalyzerIdentity
{
    public const int PasswordMinLength = 10;
    public const int MaxFailedAccessAttempts = 5;
    public static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);

    /// <summary>Ký tự được dùng trong tên đăng nhập (giá trị không đổi từ TASK-034; DEV-FIX-055 tách thành hằng để <c>create-admin</c> kiểm trước khi mở CSDL).</summary>
    public const string AllowedUserNameCharacters = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-._@";

    /// <summary>Áp dụng chính sách ADR-002 §4.5 lên <see cref="IdentityOptions"/>.</summary>
    public static void Configure(IdentityOptions options)
    {
        // NIST SP 800-63B: độ dài tối thiểu, không bắt buộc nhóm ký tự.
        options.Password.RequiredLength = PasswordMinLength;
        options.Password.RequireDigit = false;
        options.Password.RequireLowercase = false;
        options.Password.RequireUppercase = false;
        options.Password.RequireNonAlphanumeric = false;
        options.Password.RequiredUniqueChars = 1;
        // Sai 5 lần → khóa 15 phút; áp dụng cả Admin.
        options.Lockout.AllowedForNewUsers = true;
        options.Lockout.MaxFailedAccessAttempts = MaxFailedAccessAttempts;
        options.Lockout.DefaultLockoutTimeSpan = LockoutDuration;
        options.User.RequireUniqueEmail = false;
        options.User.AllowedUserNameCharacters = AllowedUserNameCharacters;
        options.SignIn.RequireConfirmedAccount = false;
        options.SignIn.RequireConfirmedEmail = false;
        options.SignIn.RequireConfirmedPhoneNumber = false;
    }

    /// <summary>
    /// Đăng ký Identity lõi. Trả về builder để tầng Web gọi tiếp <c>AddSignInManager</c>.
    /// </summary>
    public static IdentityBuilder AddAnalyzerIdentityCore(this IServiceCollection services)
    {
        services.TryAddTimeProvider();
        return services.AddIdentityCore<ApplicationUser>(Configure)
            .AddRoles<IdentityRole>()
            .AddEntityFrameworkStores<AnalyzerDbContext>()
            .AddUserManager<AnalyzerUserManager>()
            .AddErrorDescriber<VietnameseIdentityErrorDescriber>()
            .AddPasswordValidator<PasswordNotUserNameValidator>()
            .AddClaimsPrincipalFactory<AnalyzerClaimsPrincipalFactory>();
    }

    private static void TryAddTimeProvider(this IServiceCollection services)
    {
        if (!services.Any(d => d.ServiceType == typeof(TimeProvider))) services.AddSingleton(TimeProvider.System);
    }
}

/// <summary>
/// UserManager dùng <see cref="TimeProvider"/> cho khóa tài khoản (bản gốc dùng <see cref="DateTimeOffset.UtcNow"/>), để kiểm được
/// "khóa 15 phút rồi mở" bằng đồng hồ giả (ADR-002 §9 mục 5). Thuật toán giữ nguyên bản gốc của Identity.
/// </summary>
public sealed class AnalyzerUserManager(
    IUserStore<ApplicationUser> store,
    IOptions<IdentityOptions> optionsAccessor,
    IPasswordHasher<ApplicationUser> passwordHasher,
    IEnumerable<IUserValidator<ApplicationUser>> userValidators,
    IEnumerable<IPasswordValidator<ApplicationUser>> passwordValidators,
    ILookupNormalizer keyNormalizer,
    IdentityErrorDescriber errors,
    IServiceProvider services,
    ILogger<UserManager<ApplicationUser>> logger,
    TimeProvider time)
    : UserManager<ApplicationUser>(store, optionsAccessor, passwordHasher, userValidators, passwordValidators, keyNormalizer, errors, services, logger)
{
    private IUserLockoutStore<ApplicationUser> LockoutStore =>
        Store as IUserLockoutStore<ApplicationUser> ?? throw new NotSupportedException("Kho người dùng không hỗ trợ khóa tài khoản.");

    public TimeProvider Time => time;

    public override async Task<bool> IsLockedOutAsync(ApplicationUser user)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(user);
        if (!await LockoutStore.GetLockoutEnabledAsync(user, CancellationToken)) return false;
        var lockoutEnd = await LockoutStore.GetLockoutEndDateAsync(user, CancellationToken);
        return lockoutEnd >= time.GetUtcNow();
    }

    public override async Task<IdentityResult> AccessFailedAsync(ApplicationUser user)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(user);
        var count = await LockoutStore.IncrementAccessFailedCountAsync(user, CancellationToken);
        if (count < Options.Lockout.MaxFailedAccessAttempts) return await UpdateUserAsync(user);
        Logger.LogWarning("Tài khoản {UserId} bị khóa {Minutes} phút do đăng nhập sai {Count} lần.", user.Id,
            Options.Lockout.DefaultLockoutTimeSpan.TotalMinutes, count);
        await LockoutStore.SetLockoutEndDateAsync(user, time.GetUtcNow().Add(Options.Lockout.DefaultLockoutTimeSpan), CancellationToken);
        await LockoutStore.ResetAccessFailedCountAsync(user, CancellationToken);
        return await UpdateUserAsync(user);
    }

    /// <summary>Tài khoản đang bị khóa do đăng nhập sai (chưa hết 15 phút).</summary>
    public bool IsLockedOutNow(ApplicationUser user) => user.LockoutEnabled && user.LockoutEnd >= time.GetUtcNow();
}

/// <summary>ADR-002 §4.5: chặn mật khẩu trùng tên đăng nhập (không phân biệt hoa thường, bỏ khoảng trắng hai đầu).</summary>
public sealed class PasswordNotUserNameValidator : IPasswordValidator<ApplicationUser>
{
    public const string Code = "PasswordEqualsUserName";

    public Task<IdentityResult> ValidateAsync(UserManager<ApplicationUser> manager, ApplicationUser user, string? password)
    {
        var name = user.UserName?.Trim();
        return Task.FromResult(!string.IsNullOrEmpty(name) && string.Equals(password?.Trim(), name, StringComparison.OrdinalIgnoreCase)
            ? IdentityResult.Failed(new IdentityError { Code = Code, Description = "Mật khẩu không được trùng tên đăng nhập." })
            : IdentityResult.Success);
    }
}

/// <summary>Thêm tên hiển thị và cờ "phải đổi mật khẩu" vào cookie; vai trò do lớp gốc thêm.</summary>
public sealed class AnalyzerClaimsPrincipalFactory(
    UserManager<ApplicationUser> userManager, RoleManager<IdentityRole> roleManager, IOptions<IdentityOptions> options)
    : UserClaimsPrincipalFactory<ApplicationUser, IdentityRole>(userManager, roleManager, options)
{
    protected override async Task<ClaimsIdentity> GenerateClaimsAsync(ApplicationUser user)
    {
        var identity = await base.GenerateClaimsAsync(user);
        identity.AddClaim(new Claim(AnalyzerClaimTypes.DisplayName, string.IsNullOrWhiteSpace(user.DisplayName) ? user.UserName ?? "" : user.DisplayName));
        if (user.MustChangePassword) identity.AddClaim(new Claim(AnalyzerClaimTypes.MustChangePassword, "true"));
        return identity;
    }
}

/// <summary>Thông điệp lỗi Identity bằng tiếng Việt.</summary>
public sealed class VietnameseIdentityErrorDescriber : IdentityErrorDescriber
{
    private static IdentityError E(string code, string description) => new() { Code = code, Description = description };

    public override IdentityError DefaultError() => E(nameof(DefaultError), "Đã xảy ra lỗi không xác định.");
    public override IdentityError ConcurrencyFailure() =>
        E(nameof(ConcurrencyFailure), "Tài khoản vừa được người khác thay đổi. Hãy tải lại trang rồi thực hiện lại.");
    public override IdentityError PasswordMismatch() => E(nameof(PasswordMismatch), "Mật khẩu hiện tại không đúng.");
    public override IdentityError InvalidToken() => E(nameof(InvalidToken), "Mã xác nhận không hợp lệ.");
    public override IdentityError LoginAlreadyAssociated() => E(nameof(LoginAlreadyAssociated), "Đăng nhập ngoài đã gắn với tài khoản khác.");
    public override IdentityError InvalidUserName(string? userName) => E(nameof(InvalidUserName),
        $"Tên đăng nhập '{userName}' không hợp lệ: chỉ dùng chữ cái không dấu, chữ số và các ký tự - . _ @.");
    public override IdentityError InvalidEmail(string? email) => E(nameof(InvalidEmail), $"Email '{email}' không hợp lệ.");
    public override IdentityError DuplicateUserName(string userName) => E(nameof(DuplicateUserName), $"Tên đăng nhập '{userName}' đã tồn tại.");
    public override IdentityError DuplicateEmail(string email) => E(nameof(DuplicateEmail), $"Email '{email}' đã được dùng.");
    public override IdentityError InvalidRoleName(string? role) => E(nameof(InvalidRoleName), $"Vai trò '{role}' không hợp lệ.");
    public override IdentityError DuplicateRoleName(string role) => E(nameof(DuplicateRoleName), $"Vai trò '{role}' đã tồn tại.");
    public override IdentityError UserAlreadyHasPassword() => E(nameof(UserAlreadyHasPassword), "Tài khoản đã có mật khẩu.");
    public override IdentityError UserLockoutNotEnabled() => E(nameof(UserLockoutNotEnabled), "Tài khoản không bật khóa đăng nhập.");
    public override IdentityError UserAlreadyInRole(string role) => E(nameof(UserAlreadyInRole), $"Tài khoản đã có vai trò '{role}'.");
    public override IdentityError UserNotInRole(string role) => E(nameof(UserNotInRole), $"Tài khoản không có vai trò '{role}'.");
    public override IdentityError PasswordTooShort(int length) => E(nameof(PasswordTooShort), $"Mật khẩu phải có ít nhất {length} ký tự.");
    public override IdentityError PasswordRequiresUniqueChars(int uniqueChars) =>
        E(nameof(PasswordRequiresUniqueChars), $"Mật khẩu phải có ít nhất {uniqueChars} ký tự khác nhau.");
    public override IdentityError PasswordRequiresNonAlphanumeric() =>
        E(nameof(PasswordRequiresNonAlphanumeric), "Mật khẩu phải có ít nhất một ký tự đặc biệt.");
    public override IdentityError PasswordRequiresDigit() => E(nameof(PasswordRequiresDigit), "Mật khẩu phải có ít nhất một chữ số.");
    public override IdentityError PasswordRequiresLower() => E(nameof(PasswordRequiresLower), "Mật khẩu phải có ít nhất một chữ thường.");
    public override IdentityError PasswordRequiresUpper() => E(nameof(PasswordRequiresUpper), "Mật khẩu phải có ít nhất một chữ hoa.");
    public override IdentityError RecoveryCodeRedemptionFailed() => E(nameof(RecoveryCodeRedemptionFailed), "Mã khôi phục không đúng.");
}
