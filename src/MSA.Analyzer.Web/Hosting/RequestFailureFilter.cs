using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Core.Infrastructure;

namespace MSA.Analyzer.Web.Hosting;

public enum RequestFailureReason { None, FormFieldLimit, TooLarge, Antiforgery }

/// <summary>Kết quả chẩn đoán: nguyên nhân, và (nếu là vượt giới hạn) loại giới hạn cùng giá trị giới hạn.</summary>
public sealed record RequestFailureDiagnosis(RequestFailureReason Reason, RequestLimitKind? Kind = null, long? Limit = null);

/// <summary>
/// SP-01, SP-13: khi biểu mẫu không đọc được (vượt số trường hoặc vượt dung lượng), kiểm tra antiforgery trả 400 rỗng.
/// Bộ lọc này ghi lại nguyên nhân để trang <c>/StatusCode/{mã}</c> hiển thị thông báo tiếng Việt thay cho trang trắng.
/// Vượt dung lượng được đổi sang 413. BUG-014: mỗi lần từ chối vì vượt giới hạn được ghi log Warning
/// (<see cref="RequestLimitLogger"/>), không ghi nội dung form.
/// </summary>
public sealed partial class RequestFailureFilter(RequestLimitLogger limitLogger) : IAsyncAlwaysRunResultFilter
{
    public const string ItemKey = "MSA.RequestFailureReason";

    public async Task OnResultExecutionAsync(ResultExecutingContext context, ResultExecutionDelegate next)
    {
        if (context.Result is IAntiforgeryValidationFailedResult)
        {
            var diagnosis = await DiagnoseAsync(context.HttpContext);
            context.HttpContext.Items[ItemKey] = diagnosis.Reason;
            var status = StatusCodes.Status400BadRequest;
            if (diagnosis.Reason == RequestFailureReason.TooLarge)
            {
                status = StatusCodes.Status413PayloadTooLarge;
                context.Result = new StatusCodeResult(status);
            }
            if (diagnosis.Kind is RequestLimitKind kind)
                limitLogger.Rejected(context.HttpContext, kind, diagnosis.Limit, status);
        }
        await next();
    }

    [GeneratedRegex(@"\d+")]
    private static partial Regex Number();

    private static long? LimitFrom(string message) =>
        Number().Match(message) is { Success: true } m && long.TryParse(m.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            ? value : null;

    public static async Task<RequestFailureDiagnosis> DiagnoseAsync(HttpContext http)
    {
        var limit = http.Features.Get<IHttpMaxRequestBodySizeFeature>()?.MaxRequestBodySize;
        if (limit is long max && http.Request.ContentLength > max)
            return new(RequestFailureReason.TooLarge, RequestLimitKind.BodySize, max);
        if (!http.Request.HasFormContentType) return new(RequestFailureReason.Antiforgery);
        try
        {
            // Kết quả đọc form được lưu đệm: nếu lần đọc của antiforgery đã lỗi, lời gọi này ném lại cùng lỗi.
            await http.Request.ReadFormAsync(http.RequestAborted);
            return new(RequestFailureReason.Antiforgery);
        }
        catch (InvalidDataException e) when (e.Message.Contains("body length limit", StringComparison.OrdinalIgnoreCase))
        {
            // "Multipart body length limit {n} exceeded."
            return new(RequestFailureReason.TooLarge, RequestLimitKind.BodySize, LimitFrom(e.Message));
        }
        catch (InvalidDataException e)
        {
            // "Form value count limit {n} exceeded." hoặc giới hạn độ dài khóa/giá trị/phần đầu multipart.
            var kind = e.Message.Contains("count limit", StringComparison.OrdinalIgnoreCase)
                ? RequestLimitKind.FormValueCount : RequestLimitKind.FormValueLength;
            return new(RequestFailureReason.FormFieldLimit, kind, LimitFrom(e.Message));
        }
        catch (BadHttpRequestException e) when (e.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return new(RequestFailureReason.TooLarge, RequestLimitKind.BodySize, limit ?? LimitFrom(e.Message));
        }
        catch (IOException)
        {
            return new(RequestFailureReason.Antiforgery);
        }
    }
}
