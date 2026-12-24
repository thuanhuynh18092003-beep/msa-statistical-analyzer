using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using MSA.Analyzer.Core.Auditing;
using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Infrastructure.Entities;
using MSA.Analyzer.Infrastructure.Data.WriteGate;
using MSA.Analyzer.Infrastructure.Identity;
using MSA.Analyzer.Web.Hosting;
using MSA.Analyzer.Web.Security;

namespace MSA.Analyzer.Web.Pages.Account;

/// <summary>
/// TASK-034 (ADR-002 §4.1, §4.5): đăng nhập bằng tài khoản cục bộ. Không có đăng ký tự do, không "ghi nhớ đăng nhập".
/// Sai 5 lần → khóa 15 phút. Thông báo không phân biệt "sai tên" và "sai mật khẩu". POST bị giới hạn 10 lần / 5 phút / IP (§4.7).
/// </summary>
[AllowAnonymous]
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class LoginModel(AnalyzerSignInManager signIn, AnalyzerUserManager users, MSA.Analyzer.Infrastructure.Auditing.AuditLog audit,
    ILogger<LoginModel> logger) : PageModel
{
    public const string InvalidCredentialsMessage = "Tên đăng nhập hoặc mật khẩu không đúng.";
    public const string LockedOutMessage = "Tài khoản đang tạm khóa do đăng nhập sai nhiều lần. Hãy thử lại sau 15 phút hoặc liên hệ người quản trị.";

    [BindProperty] public string? UserName { get; set; }
    [BindProperty] public string? Password { get; set; }
    [BindProperty(SupportsGet = true)] public string? ReturnUrl { get; set; }
    [BindProperty(SupportsGet = true)] public bool LoggedOut { get; set; }
    /// <summary>DEV-FIX-034A: vừa bị đăng xuất vì đổi mật khẩu sai quá số lần (tài khoản tạm khóa).</summary>
    [BindProperty(SupportsGet = true)] public bool LockedOut { get; set; }

    [RequirePermission(Permissions.Anonymous)]
    public IActionResult OnGet()
    {
        if (User.IsSignedIn()) return LocalRedirect(SafeReturnUrl());
        return Page();
    }

    [RequirePermission(Permissions.Anonymous)]
    public async Task<IActionResult> OnPostAsync()
    {
        LoggedOut = false;
        LockedOut = false;
        var userName = UserName?.Trim();
        if (string.IsNullOrEmpty(userName) || string.IsNullOrEmpty(Password))
        {
            ModelState.AddModelError("", "Nhập tên đăng nhập và mật khẩu.");
            return Page();
        }
        try
        {
            // TASK-035: trạng thái khóa trước lần thử, để phân biệt lần thử làm khóa tài khoản (Auth.Lockout) với lần thử khi đang khóa.
            // Truy vấn chạy cho cả tên có và không có thật (thời gian đáp không đổi theo BUG-049).
            var account = await users.FindByNameAsync(userName);
            var wasLocked = account is not null && users.IsLockedOutNow(account);
            var result = await signIn.PasswordSignInAsync(userName, Password, isPersistent: false, lockoutOnFailure: true);
            if (result.Succeeded)
            {
                logger.LogInformation("Dang nhap thanh cong: User={User}", RequestLimitLogger.Safe(userName, 50));
                var user = account ?? await users.FindByNameAsync(userName);
                await audit.TryRecordSecurityAsync(AuditActions.AuthLogin, AuditOutcomes.Success, null,
                    overrideUser: true, userId: user?.Id, userName: user?.UserName ?? userName);
                return user?.MustChangePassword == true
                    ? RedirectToPage("/Account/ChangePassword", new { ReturnUrl = SafeReturnUrl() })
                    : LocalRedirect(SafeReturnUrl());
            }
            logger.LogWarning("Dang nhap that bai: User={User} LockedOut={LockedOut} NotAllowed={NotAllowed}",
                RequestLimitLogger.Safe(userName, 50), result.IsLockedOut, result.IsNotAllowed);
            await RecordFailureAsync(userName, account, wasLocked, result);
            ModelState.AddModelError("", result.IsLockedOut ? LockedOutMessage : InvalidCredentialsMessage);
        }
        catch (WriteGateTimeoutException e) { ModelState.AddModelError("", e.Message); }
        Password = null;
        return Page();
    }

    /// <summary>
    /// TASK-035 (ADR-002 §4.6): sự kiện đăng nhập không thành công, ngoài giao dịch, giới hạn tần suất theo IP (lần làm khóa: theo tài khoản).
    /// Tên không tồn tại: <c>UserId</c> null, tên là chuỗi đã nhập (cắt <see cref="ApplicationUser.UserNameMaxLength"/> ký tự). Không ghi mật khẩu.
    /// </summary>
    private Task RecordFailureAsync(string userName, ApplicationUser? account, bool wasLocked,
        Microsoft.AspNetCore.Identity.SignInResult result)
    {
        var ip = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "-";
        var name = account?.UserName ?? (userName.Length > ApplicationUser.UserNameMaxLength ? userName[..ApplicationUser.UserNameMaxLength] : userName);
        var (action, outcome, reason, key) = (account, result) switch
        {
            (null, _) => (AuditActions.AuthLoginFailed, AuditOutcomes.Failed, "UnknownUser", "ip:" + ip),
            (_, { IsLockedOut: true }) when !wasLocked => (AuditActions.AuthLockout, AuditOutcomes.Failed, "PasswordMismatch", "user:" + account.Id),
            (_, { IsLockedOut: true }) => (AuditActions.AuthLoginFailed, AuditOutcomes.Denied, "LockedOut", "ip:" + ip),
            (_, { IsNotAllowed: true }) => (AuditActions.AuthLoginFailed, AuditOutcomes.Denied, "NotAllowed", "ip:" + ip),
            _ => (AuditActions.AuthLoginFailed, AuditOutcomes.Failed, "PasswordMismatch", "ip:" + ip)
        };
        return audit.TryRecordSecurityAsync(action, outcome, key, new Dictionary<string, object?> { ["reason"] = reason },
            overrideUser: true, userId: account?.Id, userName: name);
    }

    private string SafeReturnUrl() =>
        !string.IsNullOrEmpty(ReturnUrl) && Url.IsLocalUrl(ReturnUrl) &&
        !ReturnUrl.StartsWith("/Account/Log", StringComparison.OrdinalIgnoreCase) ? ReturnUrl : "/";
}
