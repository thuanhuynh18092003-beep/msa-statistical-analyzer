using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages.Infrastructure;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Routing;
using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Web.Hosting;

namespace MSA.Analyzer.Web.Security;

/// <summary>TASK-034: tra quyền khai báo (<see cref="RequirePermissionAttribute"/>) của trang và handler, có bộ đệm theo trang.</summary>
public static class PagePermissions
{
    /// <summary>Trang người dùng còn mật khẩu tạm vẫn được vào (đổi mật khẩu, đăng xuất); trang ẩn danh cũng vậy.</summary>
    public static readonly IReadOnlySet<string> AllowedWhilePasswordChangePending =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "/Account/ChangePassword", "/Account/Logout" };

    private static readonly ConcurrentDictionary<(CompiledPageActionDescriptor Page, string Method), Requirement> Cache = new();

    /// <summary>
    /// Yêu cầu quyền cấp trang cho một phương thức HTTP: hợp các quyền của mọi handler cùng phương thức (<see cref="Permissions"/>),
    /// <see cref="Deny"/> khi có handler nhưng không handler nào khai báo, <see cref="Defer"/> khi trang không có handler cho phương thức
    /// này và không phải GET (bộ lọc handler không khớp trả 404/405 sau đó).
    /// </summary>
    public sealed record Requirement(IReadOnlyList<string> Permissions, bool Deny, bool Defer);

    public static IReadOnlyList<string>? OfHandler(HandlerMethodDescriptor handler) =>
        handler.MethodInfo.GetCustomAttribute<RequirePermissionAttribute>()?.Permissions;

    /// <summary>Khai báo cấp lớp (PageModel, hoặc lớp trang khi không có PageModel).</summary>
    public static IReadOnlyList<string>? OfPage(CompiledPageActionDescriptor page) =>
        page.HandlerTypeInfo.GetCustomAttribute<RequirePermissionAttribute>()?.Permissions ??
        page.PageTypeInfo.GetCustomAttribute<RequirePermissionAttribute>()?.Permissions;

    public static Requirement ForMethod(CompiledPageActionDescriptor page, string method) =>
        Cache.GetOrAdd((page, HttpMethods.IsHead(method) ? HttpMethods.Get : method.ToUpperInvariant()), static key =>
        {
            var handlers = key.Page.HandlerMethods.Where(h => string.Equals(h.HttpMethod, key.Method, StringComparison.OrdinalIgnoreCase)).ToList();
            if (handlers.Count == 0)
            {
                if (key.Method != HttpMethods.Get) return new([], Deny: false, Defer: true);
                return OfPage(key.Page) is { } declared ? new(declared, false, false) : new([], Deny: true, Defer: false);
            }
            var union = handlers.Select(OfHandler).Where(p => p is not null).SelectMany(p => p!).Distinct(StringComparer.Ordinal).ToList();
            return union.Count == 0 ? new([], Deny: true, Defer: false) : new(union, false, false);
        });

    private static readonly ConcurrentDictionary<(CompiledPageActionDescriptor Page, string Method, string Handler), Requirement> HandlerCache = new();

    /// <summary>
    /// Yêu cầu quyền cho handler mà Razor Pages sẽ chọn, đoán từ tên handler trong route/query (<c>handler</c>) trước khi đọc thân yêu cầu.
    /// Có handler khớp tên (không có tên: handler không tên) thì dùng đúng khai báo của handler đó; không khớp thì dùng <see cref="ForMethod"/>.
    /// Nhờ vậy người có quyền một số handler POST của trang (ví dụ Nhập liệu) vẫn bị từ chối ngay ở handler mình không có quyền (ví dụ Analyze),
    /// trước khi thân lớn bị đọc bỏ.
    /// </summary>
    public static Requirement For(CompiledPageActionDescriptor page, string method, string? handlerName)
    {
        var normalized = HttpMethods.IsHead(method) ? HttpMethods.Get : method.ToUpperInvariant();
        return HandlerCache.GetOrAdd((page, normalized, handlerName?.ToUpperInvariant() ?? ""), static key =>
        {
            var named = key.Page.HandlerMethods.Where(h => string.Equals(h.HttpMethod, key.Method, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(h.Name ?? "", key.Handler, StringComparison.OrdinalIgnoreCase)).ToList();
            if (named.Count == 0) return ForMethod(key.Page, key.Method);
            var declared = named.Select(OfHandler).ToList();
            if (declared.Any(p => p is null)) return new([], Deny: true, Defer: false);
            return new(declared.SelectMany(p => p!).Distinct(StringComparer.Ordinal).ToList(), false, false);
        });
    }
}

/// <summary>
/// TASK-034 (ADR-002 §4.4 mục 3): kiểm quyền <b>cấp trang</b> ở authorization filter thứ tự <see cref="FilterOrder"/> (trước
/// <c>RequestFormLimits</c> 900, <c>UploadRequestGuard</c> 950 và antiforgery 1000), nên người đã đăng nhập nhưng thiếu quyền gửi thân lớn
/// bị từ chối 403 <b>ngay</b>, không bị đọc bỏ. Yêu cầu là hợp quyền của mọi handler cùng phương thức HTTP của trang; kiểm chính xác theo
/// handler do <see cref="HandlerPermissionPageFilter"/> làm sau khi chọn handler. Người dùng còn mật khẩu tạm chỉ được vào trang đổi mật khẩu
/// và đăng xuất. Người chưa đăng nhập đã bị fallback policy chặn ở middleware (trước MVC).
/// </summary>
public sealed class PagePermissionAuthorizationFilter(ILogger<PagePermissionAuthorizationFilter> logger) : IAsyncAuthorizationFilter, IOrderedFilter
{
    public const int FilterOrder = 800;
    public int Order => FilterOrder;

    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        var http = context.HttpContext;
        if (RejectUnmatchedHandlerAttribute.IsErrorReExecution(http)) return;
        if (context.ActionDescriptor is not CompiledPageActionDescriptor page) return;
        var handlerName = http.GetRouteValue("handler")?.ToString() is { Length: > 0 } routed ? routed : http.Request.Query["handler"].ToString();
        var requirement = PagePermissions.For(page, http.Request.Method, handlerName);
        if (requirement.Permissions.Contains(Permissions.Anonymous)) return;
        var user = http.User;
        if (!user.IsSignedIn())
        {
            // Chỉ xảy ra khi trang có [AllowAnonymous] nhưng handler không khai báo ẩn danh (test quét chặn trường hợp này).
            RejectedRequest.CloseIfBodyPending(http);
            context.Result = new ChallengeResult();
            return;
        }
        if (user.MustChangePassword() && !PagePermissions.AllowedWhilePasswordChangePending.Contains(page.ViewEnginePath))
        {
            RejectedRequest.CloseIfBodyPending(http);
            context.Result = HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method)
                ? new RedirectToPageResult("/Account/ChangePassword")
                : new StatusCodeResult(StatusCodes.Status403Forbidden);
            return;
        }
        if (requirement.Defer) return;
        if (requirement.Deny || !user.HasAnyPermission(requirement.Permissions))
        {
            AccessDeniedLog.Denied(logger, http, page.ViewEnginePath, requirement.Permissions, "page");
            RejectedRequest.CloseIfBodyPending(http);
            context.Result = new StatusCodeResult(StatusCodes.Status403Forbidden);
        }
        await Task.CompletedTask;
    }
}

/// <summary>
/// TASK-034 (ADR-002 §4.4 mục 2): kiểm quyền <b>theo handler</b> sau khi Razor Pages chọn handler. Handler không khai báo quyền bị từ chối
/// (mặc định từ chối). Trang không có handler cho GET dùng khai báo cấp lớp. POST không khớp handler được để cho
/// <see cref="RejectUnmatchedHandlerAttribute"/> trả 404/405. Yêu cầu chạy lại để dựng trang lỗi được bỏ qua.
/// </summary>
public sealed class HandlerPermissionPageFilter(ILogger<HandlerPermissionPageFilter> logger) : IAsyncPageFilter, IOrderedFilter
{
    /// <summary>Chạy trước các bộ lọc trang khác (kể cả bộ lọc handler không khớp).</summary>
    public int Order => -1000;

    public Task OnPageHandlerSelectionAsync(PageHandlerSelectedContext context) => Task.CompletedTask;

    public async Task OnPageHandlerExecutionAsync(PageHandlerExecutingContext context, PageHandlerExecutionDelegate next)
    {
        var http = context.HttpContext;
        if (RejectUnmatchedHandlerAttribute.IsErrorReExecution(http))
        {
            await next();
            return;
        }
        IReadOnlyList<string>? permissions;
        if (context.HandlerMethod is { } handler) permissions = PagePermissions.OfHandler(handler);
        else if (HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method)) permissions = PagePermissions.OfPage(context.ActionDescriptor);
        else
        {
            await next();
            return;
        }

        if (permissions is null)
        {
            logger.LogError("Handler {Handler} cua trang {Page} khong khai bao quyen (RequirePermission): tu choi (ADR-002 4.4).",
                context.HandlerMethod?.MethodInfo.Name ?? "-", context.ActionDescriptor.ViewEnginePath);
            context.Result = new StatusCodeResult(StatusCodes.Status403Forbidden);
            return;
        }
        if (permissions.Contains(Permissions.Anonymous))
        {
            await next();
            return;
        }
        if (!http.User.IsSignedIn())
        {
            context.Result = new ChallengeResult();
            return;
        }
        if (!http.User.HasAnyPermission(permissions))
        {
            AccessDeniedLog.Denied(logger, http, context.ActionDescriptor.ViewEnginePath, permissions, context.HandlerMethod?.Name ?? "page");
            context.Result = new StatusCodeResult(StatusCodes.Status403Forbidden);
            return;
        }
        await next();
    }
}

internal static class AccessDeniedLog
{
    public static readonly EventId DeniedEvent = new(2702, "AccessDenied");

    public static void Denied(ILogger logger, HttpContext http, string page, IReadOnlyList<string> required, string scope) =>
        logger.LogWarning(DeniedEvent,
            "Tu choi truy cap (403): User={User} Method={Method} Path={Path} Handler={Handler} Page={Page} Scope={Scope} Required={Required}",
            RequestLimitLogger.Safe(http.User.Identity?.Name, 50), RequestLimitLogger.Safe(http.Request.Method, 16),
            RequestLimitLogger.Safe(http.Request.Path.Value, 200), RequestLimitLogger.Safe(http.Request.Query["handler"].ToString(), 32),
            RequestLimitLogger.Safe(page, 100), scope, string.Join("|", required));
}

/// <summary>
/// TASK-034 (ADR-002 §9 mục 4): yêu cầu bị từ chối (302 về đăng nhập, 403) khi thân chưa được đọc thì trả kèm <c>Connection: close</c>,
/// để Kestrel đóng kết nối ngay sau phản hồi thay vì cố đọc hết phần thân còn lại (người chưa đăng nhập hoặc thiếu quyền không giữ được
/// kết nối bằng thân lớn, và nhận phản hồi trong &lt; 1 s).
/// </summary>
public static class RejectedRequest
{
    /// <summary>Thân lớn hơn mức này (hoặc không khai báo độ dài) thì Kestrel không cố đọc phần còn lại.</summary>
    public const long NoDrainAboveBytes = 64 * 1024;

    public static void CloseIfBodyPending(HttpContext http)
    {
        if (http.Response.HasStarted) return;
        var length = http.Request.ContentLength;
        if (length is not > 0 && http.Request.Headers.TransferEncoding.Count == 0) return;
        http.Response.Headers.Connection = "close";
        // Giống UploadRequestGuard khi hết chỗ đọc bỏ: giới hạn thân nhỏ hơn độ dài khai báo thì Kestrel đóng kết nối ngay sau phản hồi,
        // không chờ máy khách gửi nốt (nếu không, kết nối còn bị giữ tới khi hết thời gian chờ tốc độ gửi tối thiểu, khoảng 5 s).
        if ((length is null || length > NoDrainAboveBytes) && http.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            limit.MaxRequestBodySize = 0;
    }
}
