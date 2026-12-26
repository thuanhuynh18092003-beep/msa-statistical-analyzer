using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Entities;

namespace MSA.Analyzer.Infrastructure.Identity;

public enum UserAdministrationErrorKind
{
    Validation,
    NotFound,
    /// <summary>Tài khoản đã đổi sau khi trang được mở (ConcurrencyStamp khác) → 409.</summary>
    Conflict,
    /// <summary>DEV-FIX-034A: tài khoản bị tạm khóa do nhập sai mật khẩu (đổi mật khẩu) → đăng xuất phiên.</summary>
    LockedOut
}

public sealed class UserAdministrationException(string message, UserAdministrationErrorKind kind = UserAdministrationErrorKind.Validation,
    IReadOnlyList<string>? errors = null) : Exception(message)
{
    public UserAdministrationErrorKind Kind { get; } = kind;
    public IReadOnlyList<string> Errors { get; } = errors ?? [message];
}

/// <summary>Một tài khoản trên trang quản trị.</summary>
public sealed record UserAccountSummary(
    string Id,
    string UserName,
    string DisplayName,
    IReadOnlyList<string> Roles,
    bool IsActive,
    bool IsLockedOut,
    DateTimeOffset? LockoutEndUtc,
    bool MustChangePassword,
    DateTime CreatedAtUtc,
    string ConcurrencyStamp);

/// <summary>
/// TASK-034 (ADR-002 §4.1, §4.5): quản trị tài khoản (chỉ người có <c>user.manage</c>, kiểm ở tầng Web). Mọi thao tác ghi nằm trong một
/// giao dịch ghi (cổng ghi ADR-003 §4.5), kiểm <c>ConcurrencyStamp</c> do trang gửi lên (409 khi lệch) và đổi security stamp để phiên
/// đang mở của tài khoản đó nhận thay đổi trong ≤ 1 phút. Không xóa tài khoản (khóa mềm <see cref="ApplicationUser.IsActive"/>).
/// </summary>
public sealed class UserAdministrationService(AnalyzerDbContext db, AnalyzerUserManager users, ICurrentUser currentUser,
    Auditing.AuditTrail? audit = null)
{
    public const string LastAdminMessage = "Phải còn ít nhất một tài khoản Quản trị đang hoạt động.";
    private readonly Auditing.AuditTrail audit = audit ?? Auditing.AuditTrail.Unattended;

    public async Task<IReadOnlyList<UserAccountSummary>> ListAsync(CancellationToken ct = default)
    {
        var accounts = await db.Users.AsNoTracking().OrderBy(u => u.UserName).ToListAsync(ct);
        var roles = await RolesByUserAsync(ct);
        return accounts.Select(u => Summary(u, roles.TryGetValue(u.Id, out var r) ? r : [])).ToList();
    }

    public async Task<UserAccountSummary?> GetAsync(string id, CancellationToken ct = default)
    {
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == id, ct);
        if (user is null) return null;
        var roles = await RolesByUserAsync(ct);
        return Summary(user, roles.TryGetValue(user.Id, out var r) ? r : []);
    }

    /// <summary>
    /// DEV-FIX-055 (BUG-056): kiểm tên đăng nhập và tên hiển thị của tài khoản mới mà không cần CSDL (cùng quy tắc và thông điệp với
    /// <see cref="CreateAsync"/> và bộ kiểm tên của Identity): trống, quá dài, ký tự ngoài <see cref="AnalyzerIdentity.AllowedUserNameCharacters"/>.
    /// <c>create-admin</c> gọi trước khi dựng host, để tham số sai không mở/tạo/migrate tệp CSDL. Tên trùng vẫn chỉ kiểm được khi đã mở CSDL.
    /// </summary>
    public static IReadOnlyList<string> ValidateNewAccountNames(string? userName, string? displayName)
    {
        userName = (userName ?? "").Trim();
        displayName = (displayName ?? "").Trim();
        var errors = new List<string>();
        if (userName.Length == 0) errors.Add("Nhập tên đăng nhập.");
        else if (userName.Length > ApplicationUser.UserNameMaxLength) errors.Add($"Tên đăng nhập tối đa {ApplicationUser.UserNameMaxLength} ký tự.");
        else if (userName.Any(c => !AnalyzerIdentity.AllowedUserNameCharacters.Contains(c, StringComparison.Ordinal)))
            errors.Add(new VietnameseIdentityErrorDescriber().InvalidUserName(userName).Description);
        ValidateDisplayName(displayName, errors);
        return errors;
    }

    /// <summary>
    /// DEV-FIX-057 (QS-10): kiểm mật khẩu của tài khoản mới theo các bộ kiểm mật khẩu đã đăng ký (<see cref="UserManager{TUser}.PasswordValidators"/>,
    /// chính sách <see cref="IdentityOptions.Password"/> và <see cref="PasswordNotUserNameValidator"/>) mà không truy vấn CSDL: các bộ kiểm này chỉ
    /// đọc <c>IdentityOptions</c> và tên đăng nhập. Cùng bộ kiểm, cùng thông điệp với <see cref="CreateAsync"/> (Identity kiểm mật khẩu trước khi
    /// kiểm tên trùng). <c>create-admin</c> gọi trước khi tạo hay migrate tệp CSDL.
    /// </summary>
    public static async Task<IReadOnlyList<string>> ValidateNewAccountPasswordAsync(UserManager<ApplicationUser> users, string userName, string password)
    {
        var user = new ApplicationUser { UserName = (userName ?? "").Trim() };
        var errors = new List<string>();
        foreach (var validator in users.PasswordValidators)
        {
            var result = await validator.ValidateAsync(users, user, password ?? "");
            if (!result.Succeeded) errors.AddRange(result.Errors.Select(e => e.Description));
        }
        return errors;
    }

    /// <summary>Tạo tài khoản với mật khẩu tạm (phải đổi ở lần đăng nhập đầu khi <paramref name="mustChangePassword"/>).</summary>
    public async Task<string> CreateAsync(string userName, string displayName, IReadOnlyCollection<string> roles, string password,
        bool mustChangePassword = true, CancellationToken ct = default)
    {
        userName = (userName ?? "").Trim();
        displayName = (displayName ?? "").Trim();
        var errors = new List<string>();
        if (userName.Length == 0) errors.Add("Nhập tên đăng nhập.");
        else if (userName.Length > ApplicationUser.UserNameMaxLength) errors.Add($"Tên đăng nhập tối đa {ApplicationUser.UserNameMaxLength} ký tự.");
        ValidateDisplayName(displayName, errors);
        ValidateRoles(roles, errors);
        if (errors.Count > 0) throw new UserAdministrationException(errors[0], errors: errors);

        await using var transaction = await db.BeginWriteTransactionAsync(ct);
        var user = new ApplicationUser
        {
            UserName = userName,
            DisplayName = displayName,
            IsActive = true,
            MustChangePassword = mustChangePassword,
            CreatedAtUtc = users.Time.GetUtcNow().UtcDateTime,
            LockoutEnabled = true
        };
        Check(await users.CreateAsync(user, password ?? ""));
        if (roles.Count > 0) Check(await users.AddToRolesAsync(user, roles.Distinct(StringComparer.Ordinal)));
        // TASK-035 (ADR-002 §4.6): sự kiện trong cùng giao dịch; không ghi mật khẩu.
        await AddEventAsync(Core.Auditing.AuditActions.UserCreate, user, new
        {
            targetUserId = user.Id, targetUserName = user.UserName, displayName, roles = roles.Distinct(StringComparer.Ordinal).ToArray(),
            mustChangePassword
        }, ct);
        await transaction.CommitAsync(ct);
        return user.Id;
    }

    /// <summary>Sửa tên hiển thị và vai trò.</summary>
    public async Task UpdateAsync(string id, string concurrencyStamp, string displayName, IReadOnlyCollection<string> roles,
        CancellationToken ct = default)
    {
        displayName = (displayName ?? "").Trim();
        var errors = new List<string>();
        ValidateDisplayName(displayName, errors);
        ValidateRoles(roles, errors);
        if (errors.Count > 0) throw new UserAdministrationException(errors[0], errors: errors);

        await using var transaction = await db.BeginWriteTransactionAsync(ct);
        var user = await LoadForWriteAsync(id, concurrencyStamp);
        var current = await users.GetRolesAsync(user);
        var wanted = roles.Distinct(StringComparer.Ordinal).ToList();
        if (current.Contains(Roles.Admin) && !wanted.Contains(Roles.Admin) && user.IsActive)
            await EnsureAnotherActiveAdminAsync(user.Id, ct);
        var oldDisplayName = user.DisplayName;
        user.DisplayName = displayName;
        Check(await users.UpdateAsync(user));
        var remove = current.Except(wanted, StringComparer.Ordinal).ToList();
        var add = wanted.Except(current, StringComparer.Ordinal).ToList();
        if (remove.Count > 0) Check(await users.RemoveFromRolesAsync(user, remove));
        if (add.Count > 0) Check(await users.AddToRolesAsync(user, add));
        Check(await users.UpdateSecurityStampAsync(user));
        await AddEventAsync(remove.Count + add.Count > 0 ? Core.Auditing.AuditActions.UserRoleChange : Core.Auditing.AuditActions.UserEdit, user, new
        {
            targetUserId = user.Id, targetUserName = user.UserName,
            displayName = oldDisplayName == displayName ? null : new { oldValue = oldDisplayName, newValue = displayName },
            rolesAdded = add, rolesRemoved = remove
        }, ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>Đặt mật khẩu tạm; người dùng phải đổi ở lần đăng nhập kế tiếp. Đồng thời mở khóa đăng nhập sai.</summary>
    public async Task ResetPasswordAsync(string id, string concurrencyStamp, string temporaryPassword, CancellationToken ct = default)
    {
        await using var transaction = await db.BeginWriteTransactionAsync(ct);
        var user = await LoadForWriteAsync(id, concurrencyStamp);
        // Kiểm chính sách mật khẩu trước khi gỡ mật khẩu cũ (lỗi thì không đổi gì).
        var errors = new List<string>();
        foreach (var validator in users.PasswordValidators)
        {
            var result = await validator.ValidateAsync(users, user, temporaryPassword ?? "");
            if (!result.Succeeded) errors.AddRange(result.Errors.Select(e => e.Description));
        }
        if (errors.Count > 0) throw new UserAdministrationException(errors[0], errors: errors);
        Check(await users.RemovePasswordAsync(user));
        Check(await users.AddPasswordAsync(user, temporaryPassword!));
        user.MustChangePassword = true;
        Check(await users.SetLockoutEndDateAsync(user, null));
        Check(await users.ResetAccessFailedCountAsync(user));
        Check(await users.UpdateSecurityStampAsync(user));
        await AddEventAsync(Core.Auditing.AuditActions.UserResetPassword, user, new { targetUserId = user.Id, targetUserName = user.UserName }, ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>Vô hiệu hóa (khóa mềm) hoặc kích hoạt lại tài khoản.</summary>
    public async Task SetActiveAsync(string id, string concurrencyStamp, bool active, CancellationToken ct = default)
    {
        await using var transaction = await db.BeginWriteTransactionAsync(ct);
        var user = await LoadForWriteAsync(id, concurrencyStamp);
        if (!active)
        {
            if (user.Id == currentUser.UserId) throw new UserAdministrationException("Không thể tự vô hiệu hóa tài khoản đang đăng nhập.");
            if (await users.IsInRoleAsync(user, Roles.Admin)) await EnsureAnotherActiveAdminAsync(user.Id, ct);
        }
        user.IsActive = active;
        Check(await users.UpdateAsync(user));
        Check(await users.UpdateSecurityStampAsync(user));
        await AddEventAsync(active ? Core.Auditing.AuditActions.UserReactivate : Core.Auditing.AuditActions.UserLock, user,
            new { targetUserId = user.Id, targetUserName = user.UserName }, ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>Mở khóa tài khoản bị khóa do đăng nhập sai (không cần chờ hết 15 phút).</summary>
    public async Task UnlockAsync(string id, string concurrencyStamp, CancellationToken ct = default)
    {
        await using var transaction = await db.BeginWriteTransactionAsync(ct);
        var user = await LoadForWriteAsync(id, concurrencyStamp);
        Check(await users.SetLockoutEndDateAsync(user, null));
        Check(await users.ResetAccessFailedCountAsync(user));
        await AddEventAsync(Core.Auditing.AuditActions.UserUnlock, user, new { targetUserId = user.Id, targetUserName = user.UserName }, ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>Thông điệp khi đổi mật khẩu bị khóa (sai mật khẩu hiện tại đủ số lần khóa, hoặc tài khoản đang tạm khóa).</summary>
    public const string ChangePasswordLockedOutMessage =
        "Nhập sai mật khẩu hiện tại quá nhiều lần: tài khoản tạm khóa 15 phút và bạn đã được đăng xuất. Hãy thử lại sau 15 phút hoặc liên hệ người quản trị.";

    /// <summary>
    /// Người dùng tự đổi mật khẩu (kể cả mật khẩu tạm). Trả về tài khoản sau khi đổi để tầng Web đăng nhập lại cookie.
    /// DEV-FIX-034A (QC-TASK-034 §7 mục 5): mật khẩu hiện tại sai được tính vào <b>cùng</b> bộ đếm khóa với đăng nhập (5 lần → khóa 15 phút,
    /// ADR-002 §4.5). Khi tài khoản bị khóa (hoặc đang bị khóa) thì từ chối với <see cref="UserAdministrationErrorKind.LockedOut"/> và đổi
    /// security stamp, để mọi phiên đang mở của tài khoản (kể cả bản sao cookie) hết hiệu lực trong ≤ 1 phút; tầng Web đăng xuất phiên hiện tại.
    /// Đổi thành công thì đặt lại bộ đếm (đã chứng minh biết mật khẩu, như đăng nhập thành công).
    /// </summary>
    public async Task<ApplicationUser> ChangeOwnPasswordAsync(string userId, string currentPassword, string newPassword, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(newPassword)) throw new UserAdministrationException("Nhập mật khẩu mới.");
        if (string.Equals(currentPassword, newPassword, StringComparison.Ordinal))
            throw new UserAdministrationException("Mật khẩu mới phải khác mật khẩu hiện tại.");
        await using var transaction = await db.BeginWriteTransactionAsync(ct);
        var user = await users.FindByIdAsync(userId) ?? throw new UserAdministrationException("Không tìm thấy tài khoản.", UserAdministrationErrorKind.NotFound);
        if (!user.IsActive) throw new UserAdministrationException("Tài khoản đã bị vô hiệu hóa.");
        if (users.IsLockedOutNow(user))
        {
            Check(await users.UpdateSecurityStampAsync(user));
            await AddEventAsync(Core.Auditing.AuditActions.AuthPasswordChangeFailed, user, new { reason = "LockedOut" }, ct,
                Core.Auditing.AuditOutcomes.Denied);
            await transaction.CommitAsync(ct);
            throw new UserAdministrationException(ChangePasswordLockedOutMessage, UserAdministrationErrorKind.LockedOut);
        }
        if (!await users.CheckPasswordAsync(user, currentPassword ?? ""))
        {
            Check(await users.AccessFailedAsync(user));
            var locked = users.IsLockedOutNow(user);
            if (locked) Check(await users.UpdateSecurityStampAsync(user));
            // Sai mật khẩu hiện tại: Failed (cùng giao dịch với bộ đếm khóa; số lần bị chặn trên bởi khóa tài khoản).
            await AddEventAsync(locked ? Core.Auditing.AuditActions.AuthLockout : Core.Auditing.AuditActions.AuthPasswordChangeFailed, user,
                new { reason = "PasswordMismatch", source = "ChangePassword" }, ct, Core.Auditing.AuditOutcomes.Failed);
            await transaction.CommitAsync(ct);
            throw locked
                ? new UserAdministrationException(ChangePasswordLockedOutMessage, UserAdministrationErrorKind.LockedOut)
                : new UserAdministrationException(users.ErrorDescriber.PasswordMismatch().Description);
        }
        Check(await users.ChangePasswordAsync(user, currentPassword ?? "", newPassword));
        user.MustChangePassword = false;
        Check(await users.UpdateAsync(user));
        if (user.AccessFailedCount > 0) Check(await users.ResetAccessFailedCountAsync(user));
        await AddEventAsync(Core.Auditing.AuditActions.AuthPasswordChange, user, null, ct);
        await transaction.CommitAsync(ct);
        return user;
    }

    /// <summary>
    /// TASK-035: thêm sự kiện kiểm toán vào giao dịch đang mở rồi ghi. Sự kiện quản trị mang người thao tác (người dùng hiện hành);
    /// sự kiện tự đổi mật khẩu mang chính tài khoản đó.
    /// </summary>
    private async Task AddEventAsync(string action, ApplicationUser target, object? details, CancellationToken ct,
        string outcome = Core.Auditing.AuditOutcomes.Success)
    {
        var self = action.StartsWith("Auth.", StringComparison.Ordinal);
        db.AuditEvents.Add(audit.Create(action, outcome, details: details, overrideUser: self && audit.UserId is null,
            userId: target.Id, userName: target.UserName));
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Số tài khoản Quản trị đang hoạt động.</summary>
    public async Task<int> CountActiveAdminsAsync(CancellationToken ct = default)
    {
        var adminRole = AdminRoleId;
        return await db.Users.CountAsync(u => u.IsActive && db.UserRoles.Any(ur => ur.UserId == u.Id && ur.RoleId == adminRole), ct);
    }

    private static string AdminRoleId => AnalyzerDbContext.SeedRoles.Single(r => r.Name == Roles.Admin).Id;

    private async Task EnsureAnotherActiveAdminAsync(string exceptUserId, CancellationToken ct)
    {
        var adminRole = AdminRoleId;
        var others = await db.Users.CountAsync(u => u.Id != exceptUserId && u.IsActive &&
            db.UserRoles.Any(ur => ur.UserId == u.Id && ur.RoleId == adminRole), ct);
        if (others == 0) throw new UserAdministrationException(LastAdminMessage);
    }

    private async Task<ApplicationUser> LoadForWriteAsync(string id, string concurrencyStamp)
    {
        var user = await users.FindByIdAsync(id ?? "")
            ?? throw new UserAdministrationException("Không tìm thấy tài khoản.", UserAdministrationErrorKind.NotFound);
        if (!string.Equals(user.ConcurrencyStamp, concurrencyStamp, StringComparison.Ordinal))
            throw new UserAdministrationException("Tài khoản vừa được người khác thay đổi. Hãy tải lại trang rồi thực hiện lại.",
                UserAdministrationErrorKind.Conflict);
        return user;
    }

    private static void ValidateDisplayName(string displayName, List<string> errors)
    {
        if (displayName.Length == 0) errors.Add("Nhập tên hiển thị.");
        else if (displayName.Length > ApplicationUser.DisplayNameMaxLength)
            errors.Add($"Tên hiển thị tối đa {ApplicationUser.DisplayNameMaxLength} ký tự.");
    }

    private static void ValidateRoles(IReadOnlyCollection<string> roles, List<string> errors)
    {
        if (roles.Count == 0) errors.Add("Chọn ít nhất một vai trò.");
        foreach (var role in roles.Where(r => !Roles.IsKnown(r))) errors.Add($"Vai trò '{role}' không hợp lệ.");
    }

    private static void Check(IdentityResult result)
    {
        if (result.Succeeded) return;
        var errors = result.Errors.Select(e => e.Description).ToList();
        var kind = result.Errors.Any(e => e.Code == nameof(IdentityErrorDescriber.ConcurrencyFailure))
            ? UserAdministrationErrorKind.Conflict : UserAdministrationErrorKind.Validation;
        throw new UserAdministrationException(errors.FirstOrDefault() ?? "Không thể lưu tài khoản.", kind, errors);
    }

    private async Task<Dictionary<string, List<string>>> RolesByUserAsync(CancellationToken ct)
    {
        var pairs = await (from ur in db.UserRoles
                           join r in db.Roles on ur.RoleId equals r.Id
                           select new { ur.UserId, r.Name }).AsNoTracking().ToListAsync(ct);
        return pairs.GroupBy(p => p.UserId)
            .ToDictionary(g => g.Key, g => g.Select(p => p.Name!).OrderBy(n => Roles.All.ToList().IndexOf(n)).ToList());
    }

    private UserAccountSummary Summary(ApplicationUser u, IReadOnlyList<string> roles) => new(
        u.Id, u.UserName ?? "", u.DisplayName, roles, u.IsActive, users.IsLockedOutNow(u), u.LockoutEnd, u.MustChangePassword,
        u.CreatedAtUtc, u.ConcurrencyStamp ?? "");
}
