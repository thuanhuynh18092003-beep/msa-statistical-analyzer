using System.Buffers;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace MSA.Analyzer.Web.Hosting;

/// <summary>
/// BUG-016 (thay cho <c>[RequestSizeLimit]</c> trên trang nhập tệp): đặt giới hạn thân yêu cầu của trang và xử lý yêu cầu vượt giới hạn
/// sao cho trình duyệt luôn nhận được trang 413 tiếng Việt.
/// <para>Nguyên nhân lỗi cũ: với <c>[RequestSizeLimit(8 MiB)]</c>, Kestrel từ chối ngay khi <c>Content-Length</c> lớn hơn giới hạn,
/// ứng dụng trả 413 rồi Kestrel đóng kết nối trong khi máy khách vẫn đang gửi thân. Dữ liệu chưa đọc trong socket khiến hệ điều hành
/// gửi TCP RST, nên trình duyệt báo ERR_CONNECTION_RESET thay vì hiển thị phản hồi (request thô chỉ đôi khi đọc kịp).</para>
/// <para>Cách làm: bộ lọc chạy trước kiểm tra antiforgery (thứ tự 950 &lt; 1000), trước khi bất kỳ ai đọc thân.
/// Nếu <c>Content-Length</c> ≤ <see cref="UploadLimits.MaxRequestBytes"/> hoặc không khai báo (chunked): đặt giới hạn 8 MiB như cũ.
/// Nếu trong (8 MiB, <see cref="UploadLimits.MaxDrainBytes"/>]: đọc bỏ toàn bộ thân với bộ đệm cố định (không lưu, không phân tích,
/// tối đa <see cref="UploadLimits.DrainTimeout"/>), ghi log (BUG-014) rồi trả 413 — kết nối còn nguyên nên trang lỗi đến được trình duyệt.
/// Lớn hơn nữa: trả 413 ngay (trần cứng).</para>
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class UploadRequestGuardAttribute : Attribute, IFilterFactory, IOrderedFilter
{
    /// <summary>Sau <c>RequestFormLimits</c> (900), trước antiforgery (1000).</summary>
    public int Order => 950;
    public bool IsReusable => true;

    public IFilterMetadata CreateInstance(IServiceProvider serviceProvider) =>
        new UploadRequestGuard(serviceProvider.GetRequiredService<RequestLimitLogger>(), serviceProvider.GetRequiredService<UploadDrainSlots>());
}

/// <remarks>
/// TASK-034 (ADR-002 §4.4 mục 3, §4.7): bộ lọc này chạy sau kiểm quyền cấp trang (<c>PagePermissionAuthorizationFilter</c>, thứ tự 800),
/// nên chỉ người đã đăng nhập và có quyền POST của trang mới được đọc bỏ. Tối đa <see cref="UploadDrainSlots.Capacity"/> (mặc định 4)
/// yêu cầu được đọc bỏ cùng lúc trên toàn máy chủ; hết chỗ thì trả 413 ngay, không đọc bỏ, đóng kết nối (máy khách có thể thấy lỗi kết nối).
/// </remarks>
public sealed class UploadRequestGuard(RequestLimitLogger limitLogger, UploadDrainSlots drainSlots) : IAsyncAuthorizationFilter
{
    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        var http = context.HttpContext;
        var feature = http.Features.Get<IHttpMaxRequestBodySizeFeature>();
        var length = http.Request.ContentLength;
        if (length is null || length <= UploadLimits.MaxRequestBytes)
        {
            if (feature is { IsReadOnly: false }) feature.MaxRequestBodySize = UploadLimits.MaxRequestBytes;
            return;
        }

        http.Items[RequestFailureFilter.ItemKey] = RequestFailureReason.TooLarge;
        limitLogger.Rejected(http, RequestLimitKind.BodySize, UploadLimits.MaxRequestBytes, StatusCodes.Status413PayloadTooLarge);
        if (length <= UploadLimits.MaxDrainBytes && feature is { IsReadOnly: false })
        {
            if (!drainSlots.TryEnter())
            {
                // TASK-034: đã đủ số lượt đọc bỏ đồng thời. Không đọc thân; Kestrel không cố đọc phần còn lại mà đóng kết nối.
                feature.MaxRequestBodySize = UploadLimits.MaxRequestBytes;
                http.Response.Headers.Connection = "close";
                context.Result = new StatusCodeResult(StatusCodes.Status413PayloadTooLarge);
                return;
            }
            try
            {
                feature.MaxRequestBodySize = UploadLimits.MaxDrainBytes;
                if (!await DrainAsync(http))
                {
                    // Máy khách gửi quá chậm, ngắt giữa chừng hoặc gửi nhiều hơn khai báo: không giữ kết nối thêm.
                    http.Abort();
                    context.Result = new EmptyResult();
                    return;
                }
            }
            finally
            {
                drainSlots.Exit();
            }
        }
        context.Result = new StatusCodeResult(StatusCodes.Status413PayloadTooLarge);
    }

    /// <summary>Đọc bỏ thân yêu cầu (đã giới hạn bởi MaxRequestBodySize = <see cref="UploadLimits.MaxDrainBytes"/>).</summary>
    internal static async Task<bool> DrainAsync(HttpContext http)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted);
        timeout.CancelAfter(UploadLimits.DrainTimeout);
        var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            while (await http.Request.Body.ReadAsync(buffer, timeout.Token) > 0) { }
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (BadHttpRequestException) { return false; }
        catch (IOException) { return false; }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
