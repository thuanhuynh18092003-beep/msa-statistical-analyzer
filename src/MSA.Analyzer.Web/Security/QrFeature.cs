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
/// không có <c>Access.Denied</c> (handler coi như không tồn tại). Handler được xác định như Razor Pages: cùng phương thức (HEAD như GET), cùng tên
/// (không phân biệt hoa thường); không có tên khớp thì handler không tên.
/// <para>BUG-083: tên không khớp và cũng không có handler không tên (<c>POST /Labels/{id}</c> thiếu tên) thì chặn khi mọi handler cùng phương thức của
/// trang đều là tem QR. Trước đây <c>GET /Labels/{id}?handler=Open</c> không khớp tên nên lọt tới kiểm quyền và ghi <c>Access.Denied</c>.</para>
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
        var candidates = page.HandlerMethods.Where(h => string.Equals(h.HttpMethod, method, StringComparison.OrdinalIgnoreCase)).ToList();
        var selected = candidates.FirstOrDefault(h => string.Equals(h.Name ?? "", name ?? "", StringComparison.OrdinalIgnoreCase))
            ?? candidates.FirstOrDefault(h => string.IsNullOrEmpty(h.Name));
        if (selected is not null ? !IsQrHandler(selected) : candidates.Count == 0 || !candidates.All(IsQrHandler)) return;
        RejectedRequest.CloseIfBodyPending(http);
        context.Result = new NotFoundResult();
    }

    /// <summary>Handler có đánh dấu tính năng QR hay không (test quét).</summary>
    public static bool IsQrHandler(HandlerMethodDescriptor handler) => handler.MethodInfo.IsDefined(typeof(QrFeatureAttribute), inherit: false);
}
