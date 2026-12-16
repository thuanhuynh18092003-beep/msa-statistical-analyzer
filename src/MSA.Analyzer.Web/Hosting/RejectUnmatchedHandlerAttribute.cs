using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace MSA.Analyzer.Web.Hosting;

/// <summary>
/// BUG-027, BUG-028: Razor Pages vẫn dựng view khi yêu cầu POST không khớp handler nào (không có <c>handler</c>, hoặc tên handler
/// không tồn tại). View được viết cho trạng thái do handler chuẩn bị, nên kết quả là 500 (model chưa khởi tạo) hoặc nội dung sai
/// (trang lỗi toàn vẹn của Tải lại hiện cho mọi Id). Bộ lọc này chặn trước khi dựng view:
/// <list type="bullet">
/// <item><b>405</b> (kèm header <c>Allow: GET, HEAD</c>) khi trang không có handler nào cho phương thức này, ví dụ POST tới
/// <c>/Reports</c>, <c>/Dashboard</c> hoặc <c>/Reports/Versions/{id}/Download</c> (chỉ có GET): tài nguyên không hỗ trợ phương thức.</item>
/// <item><b>404</b> khi trang có handler cho phương thức này nhưng tên handler yêu cầu không tồn tại, ví dụ POST tới trang xem trước
/// hoặc <c>/Studies</c> không kèm <c>handler</c> hoặc <c>?handler=Exportx</c>: thao tác được yêu cầu không có (MVC cũng trả 404 khi
/// không khớp action). Cùng mã với kind/run sai (BUG-023), nên POST kind sai + handler lạ cũng là 404.</item>
/// </list>
/// Kết quả không kèm nội dung, nên trang <c>/StatusCode/{mã}</c> tiếng Việt có bố cục hiện ra (cùng quy ước BUG-017/022/023).
/// GET/HEAD không bị ảnh hưởng (handler <c>OnGet</c> không tên khớp mọi tên handler; trang không có <c>OnGet</c> vẫn dựng view cho GET,
/// nên <c>Allow</c> luôn có GET, HEAD). Trang có handler POST không tên (<c>OnPost</c>/<c>OnPostAsync</c>) khớp mọi POST nên không bị ảnh hưởng.
/// Antiforgery vẫn kiểm trước (thiếu/sai token: 400).
/// <para>BUG-033 (DEV-FIX-027C): đăng ký <b>toàn cục</b> cho mọi trang Razor (<c>Program.cs</c>), thay cho gắn từng trang, để trang mới
/// không lặp lại lỗi 500. Yêu cầu được chạy lại để hiển thị lỗi (<c>UseStatusCodePagesWithReExecute</c> tới <c>/StatusCode/{mã}</c>,
/// <c>UseExceptionHandler</c> tới <c>/Error</c>) giữ phương thức gốc (POST) nhưng phải luôn dựng được trang lỗi, nên được bỏ qua.</para>
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class RejectUnmatchedHandlerAttribute : Attribute, IAsyncPageFilter
{
    public Task OnPageHandlerSelectionAsync(PageHandlerSelectedContext context) => Task.CompletedTask;

    public async Task OnPageHandlerExecutionAsync(PageHandlerExecutingContext context, PageHandlerExecutionDelegate next)
    {
        var http = context.HttpContext;
        var method = http.Request.Method;
        if (context.HandlerMethod is null && !HttpMethods.IsGet(method) && !HttpMethods.IsHead(method) && !IsErrorReExecution(http))
        {
            var handlers = context.ActionDescriptor.HandlerMethods;
            if (handlers.Any(h => string.Equals(h.HttpMethod, method, StringComparison.OrdinalIgnoreCase)))
            {
                context.Result = new NotFoundResult();
                return;
            }
            http.Response.Headers.Allow = AllowHeader(handlers.Select(h => h.HttpMethod));
            context.Result = new StatusCodeResult(StatusCodes.Status405MethodNotAllowed);
            return;
        }
        await next();
    }

    /// <summary>Yêu cầu đang được chạy lại để dựng trang lỗi (mã trạng thái hoặc ngoại lệ).</summary>
    public static bool IsErrorReExecution(HttpContext http) =>
        http.Features.Get<IStatusCodeReExecuteFeature>() is not null || http.Features.Get<IExceptionHandlerFeature>() is not null;

    /// <summary>
    /// Phương thức trang hỗ trợ, theo thứ tự GET, HEAD, POST. Mọi trang Razor đều phục vụ GET (và HEAD đi kèm), kể cả trang không có
    /// <c>OnGet</c> (ví dụ <c>/GRR</c>, <c>/ARR</c> không có PageModel), nên GET, HEAD luôn có mặt.
    /// </summary>
    public static string AllowHeader(IEnumerable<string> handlerMethods)
    {
        var methods = new HashSet<string>(handlerMethods, StringComparer.OrdinalIgnoreCase);
        var allow = new List<string> { HttpMethods.Get, HttpMethods.Head };
        if (methods.Contains(HttpMethods.Post)) allow.Add(HttpMethods.Post);
        return string.Join(", ", allow);
    }
}
