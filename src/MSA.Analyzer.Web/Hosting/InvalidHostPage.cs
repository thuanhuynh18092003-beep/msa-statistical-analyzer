using Microsoft.AspNetCore.HostFiltering;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MSA.Analyzer.Web.Hosting;

/// <summary>
/// TASK-039 mục 3 (R3-1..R3-8, <c>TASK-039-quan-sat-con-mo.md</c> §3): Host không nằm trong <c>AllowedHosts</c> → HTTP 400 với trang tĩnh tiếng Việt
/// và đủ header bảo mật (<see cref="SecurityHeaders.Apply"/>). Middleware Host Filtering chuẩn vẫn là nơi quyết định (không nới, không viết lại
/// logic so khớp); chỉ tắt thân tiếng Anh của nó (<see cref="HostFilteringOptions.IncludeFailureMessage"/> = false).
/// <para>Hai startup filter: <see cref="OuterFilter"/> đăng ký <b>trước</b> startup filter Host Filtering (đứng ngoài nó trong pipeline) và
/// <see cref="MarkFilter"/> đăng ký sau (đứng trong). Yêu cầu đi qua được Host Filtering thì được đánh dấu; khi phản hồi là 400, chưa bắt đầu gửi
/// và không có dấu, nghĩa là Host Filtering đã từ chối, thì ghi trang tĩnh. Các 400 khác (antiforgery, giới hạn form) có dấu nên vẫn qua
/// <c>/StatusCode/400</c> như cũ.</para>
/// <para>Không log thêm (R3-8): Host Filtering đã có log riêng; tránh đầy log khi bị quét.</para>
/// </summary>
public static class InvalidHostPage
{
    private static readonly object PassedHostFiltering = new();

    /// <summary>
    /// Trang tĩnh (R3-2, R3-3): không hiển thị lại Host hay đường dẫn, không script, không <c>style</c>, không tải CSS/JS
    /// (trình duyệt sẽ xin với cùng Host sai và lại bị 400). Hợp CSP ADR-005.
    /// </summary>
    public const string Html =
        "<!DOCTYPE html>\n" +
        "<html lang=\"vi\">\n" +
        "<head>\n" +
        "<meta charset=\"utf-8\">\n" +
        "<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n" +
        "<title>Địa chỉ truy cập không hợp lệ</title>\n" +
        "</head>\n" +
        "<body>\n" +
        "<h1>Địa chỉ truy cập không hợp lệ</h1>\n" +
        "<p>Máy chủ không phục vụ tên miền hoặc địa chỉ này. Hãy mở ứng dụng bằng địa chỉ do bộ phận IT cung cấp.</p>\n" +
        "</body>\n" +
        "</html>\n";

    private static readonly byte[] Body = System.Text.Encoding.UTF8.GetBytes(Html);

    /// <summary>Gọi trong Program.cs trước <c>builder.Build()</c>.</summary>
    public static IServiceCollection AddInvalidHostPage(this IServiceCollection services)
    {
        services.Configure<HostFilteringOptions>(options =>
        {
            options.IncludeFailureMessage = false;
            // DEV-FIX-067 (BUG-068, F-033-03): mặc định của framework cho qua Host rỗng (HTTP/1.1 "Host:" rỗng hoặc toàn khoảng trắng — Kestrel cắt
            // khoảng trắng — và HTTP/1.0 không có Host), bỏ qua AllowedHosts khi chạy Kestrel trực tiếp. Nay Host rỗng bị Host Filtering từ chối
            // như Host lạ: 400 với trang tĩnh tiếng Việt bên dưới. Host đúng và HTTP/2 (:authority) không đổi.
            options.AllowEmptyHosts = false;
        });
        // Startup filter đăng ký trước thì bọc ngoài (WebHost áp theo thứ tự ngược). Host Filtering được WebApplicationBuilder đăng ký
        // khi dựng builder, nên chèn ở đầu danh sách để đứng ngoài nó; dấu đăng ký ở cuối để đứng trong nó.
        services.Insert(0, ServiceDescriptor.Transient<IStartupFilter, OuterFilter>());
        services.TryAddEnumerable(ServiceDescriptor.Transient<IStartupFilter, MarkFilter>());
        return services;
    }

    internal sealed class OuterFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, inner) =>
            {
                await inner(context);
                if (context.Response.StatusCode != StatusCodes.Status400BadRequest || context.Response.HasStarted ||
                    context.Items.ContainsKey(PassedHostFiltering))
                    return;
                var response = context.Response;
                response.Headers.Clear();
                response.ContentType = "text/html; charset=utf-8";
                response.Headers.CacheControl = "no-store";
                SecurityHeaders.Apply(response.Headers);
                if (HttpMethods.IsHead(context.Request.Method)) return;
                response.ContentLength = Body.Length;
                await response.Body.WriteAsync(Body, context.RequestAborted);
            });
            next(app);
        };
    }

    internal sealed class MarkFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, inner) =>
            {
                context.Items[PassedHostFiltering] = true;
                return inner(context);
            });
            next(app);
        };
    }
}
