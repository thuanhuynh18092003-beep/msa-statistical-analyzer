using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.RazorPages.Infrastructure;
using MSA.Analyzer.Infrastructure.Qr;
using MSA.Analyzer.Web.Hosting;

namespace MSA.Analyzer.Web.Security;

/// <summary>
/// TASK-044 (SPEC-QR-PRINT v1.1 §8, AC-QR-07): đánh dấu handler ghi của tem QR (đề nghị, rút, phê duyệt, từ chối; TASK-045/046 thêm mở tem,
/// in lại, thu hồi). Khi <c>Qr:Enabled=false</c>, <see cref="QrFeatureFilter"/> trả 404 trước mọi bước khác.
/// </summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class QrFeatureAttribute : Attribute;

/// <summary>
/// TASK-044: authorization filter thứ tự <see cref="FilterOrder"/> (trước kiểm quyền cấp trang 800, giới hạn thân 900, antiforgery 1000).
/// Với <c>Qr:Enabled=false</c>, yêu cầu tới handler có <see cref="QrFeatureAttribute"/> nhận 404 và không chạm CSDL: không có dòng nghiệp vụ,
/// không có <c>Access.Denied</c> (handler coi như không tồn tại). Handler được xác định như <see cref="PagePermissions.For"/>: cùng phương thức,
/// cùng tên (không phân biệt hoa thường; handler không tên như GET của trang tem so với yêu cầu không có tên handler, TASK-045).
/// </summary>
public sealed class QrFeatureFilter(QrOptions options) : IAuthorizationFilter, IOrderedFilter
{
    public const int FilterOrder = 700;
    public int Order => FilterOrder;

    public void OnAuthorization(AuthorizationFilterContext context)
    {
        if (options.Enabled) return;
        if (context.ActionDescriptor is not CompiledPageActionDescriptor page) return;
        var http = context.HttpContext;
        if (RejectUnmatchedHandlerAttribute.IsErrorReExecution(http)) return;
        var name = PageHandlerName.Selected(http);
        var method = HttpMethods.IsHead(http.Request.Method) ? HttpMethods.Get : http.Request.Method;
        var gated = page.HandlerMethods.Any(h =>
            string.Equals(h.HttpMethod, method, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(h.Name ?? "", name ?? "", StringComparison.OrdinalIgnoreCase) &&
            h.MethodInfo.IsDefined(typeof(QrFeatureAttribute), inherit: false));
        if (!gated) return;
        RejectedRequest.CloseIfBodyPending(http);
        context.Result = new NotFoundResult();
    }

    /// <summary>Handler có đánh dấu tính năng QR hay không (test quét).</summary>
    public static bool IsQrHandler(HandlerMethodDescriptor handler) => handler.MethodInfo.IsDefined(typeof(QrFeatureAttribute), inherit: false);
}
