using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Core.Infrastructure;

namespace MSA.Analyzer.Web.Hosting;

public enum RequestFailureReason { None, FormFieldLimit, TooLarge, Antiforgery }

/// <summary>
/// SP-01, SP-13: khi biểu mẫu không đọc được (vượt số trường hoặc vượt dung lượng), kiểm tra antiforgery trả 400 rỗng.
/// Bộ lọc này ghi lại nguyên nhân để trang <c>/StatusCode/{mã}</c> hiển thị thông báo tiếng Việt thay cho trang trắng.
/// Vượt dung lượng được đổi sang 413.
/// </summary>
public sealed class RequestFailureFilter : IAsyncAlwaysRunResultFilter
{
    public const string ItemKey = "MSA.RequestFailureReason";

    public async Task OnResultExecutionAsync(ResultExecutingContext context, ResultExecutionDelegate next)
    {
        if (context.Result is IAntiforgeryValidationFailedResult)
        {
            var reason = await DiagnoseAsync(context.HttpContext);
            context.HttpContext.Items[ItemKey] = reason;
            if (reason == RequestFailureReason.TooLarge)
                context.Result = new StatusCodeResult(StatusCodes.Status413PayloadTooLarge);
        }
        await next();
    }

    public static async Task<RequestFailureReason> DiagnoseAsync(HttpContext http)
    {
        var limit = http.Features.Get<IHttpMaxRequestBodySizeFeature>()?.MaxRequestBodySize;
        if (limit is long max && http.Request.ContentLength > max) return RequestFailureReason.TooLarge;
        if (!http.Request.HasFormContentType) return RequestFailureReason.Antiforgery;
        try
        {
            // Kết quả đọc form được lưu đệm: nếu lần đọc của antiforgery đã lỗi, lời gọi này ném lại cùng lỗi.
            await http.Request.ReadFormAsync(http.RequestAborted);
            return RequestFailureReason.Antiforgery;
        }
        catch (InvalidDataException e) when (e.Message.Contains("body length limit", StringComparison.OrdinalIgnoreCase))
        {
            return RequestFailureReason.TooLarge;
        }
        catch (InvalidDataException)
        {
            return RequestFailureReason.FormFieldLimit;
        }
        catch (BadHttpRequestException e) when (e.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return RequestFailureReason.TooLarge;
        }
        catch (IOException)
        {
            return RequestFailureReason.Antiforgery;
        }
    }
}
