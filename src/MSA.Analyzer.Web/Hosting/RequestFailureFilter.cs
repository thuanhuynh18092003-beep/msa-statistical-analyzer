using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Core.Infrastructure;

namespace MSA.Analyzer.Web.Hosting;

/// <summary>Nguyên nhân yêu cầu bị từ chối trước khi tới handler.</summary>
public enum RequestFailureReason
{
    None,
    /// <summary>Vượt số trường của biểu mẫu (<c>FormOptions.ValueCountLimit</c>).</summary>
    FormFieldLimit,
    TooLarge,
    Antiforgery,
    /// <summary>BUG-018: tên/giá trị của một trường (hoặc phần đầu multipart) dài vượt giới hạn; không liên quan số trường.</summary>
    FormValueLength,
    /// <summary>
    /// TASK-039 mục 4 (IM-D5): biểu mẫu chứa ký tự không hợp lệ (NUL <c>%00</c> trong tên/giá trị), máy chủ không đọc được;
    /// không liên quan độ dài hay số trường.
    /// </summary>
    FormMalformed
}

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

    [GeneratedRegex(@"Form value count limit (\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex ValueCountLimit();

    [GeneratedRegex(@"value length limit (\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex ValueLengthLimit();

    [GeneratedRegex(@"key length limit (\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex KeyLengthLimit();

    /// <summary>
    /// TASK-039 mục 4 (R4-1): <c>Microsoft.AspNetCore.WebUtilities.FormPipeReader</c> (FormFeature đọc biểu mẫu
    /// <c>application/x-www-form-urlencoded</c>) ném <see cref="InvalidDataException"/> "The form value contains invalid characters."
    /// khi tên hoặc giá trị sau giải mã phần trăm chứa NUL (<c>%00</c>).
    /// </summary>
    public const string InvalidCharactersMessage = "The form value contains invalid characters.";

    private static long? GroupValue(Match match) =>
        long.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;

    /// <summary>
    /// BUG-018: phân loại lỗi đọc biểu mẫu (<see cref="InvalidDataException"/> của FormReader/MultipartReader) theo thông điệp
    /// và lấy đúng giá trị giới hạn của loại đó. Trước đây mọi lỗi được gộp vào "số trường" và Limit là số đầu tiên trong thông điệp.
    /// <list type="bullet">
    /// <item>"Form value count limit {n} exceeded." → <see cref="RequestFailureReason.FormFieldLimit"/>, <see cref="RequestLimitKind.FormValueCount"/>, Limit = n.</item>
    /// <item>"Form value length limit {v} exceeded." và "Form key length limit {k} or value length limit {v} exceeded."
    /// (một đoạn dài hơn bộ đệm đọc, FormReader không phân biệt khóa hay giá trị) → <see cref="RequestLimitKind.FormValueLength"/>, Limit = v.</item>
    /// <item>"Form key length limit {k} exceeded." → <see cref="RequestLimitKind.FormKeyLength"/>, Limit = k.</item>
    /// <item>TASK-039 mục 4: "The form value contains invalid characters." (<see cref="InvalidCharactersMessage"/>, NUL trong tên/giá trị)
    /// → <see cref="RequestFailureReason.FormMalformed"/>, <see cref="RequestLimitKind.FormMalformed"/>, không có Limit. So khớp đúng thông điệp
    /// đã xác định (R4-4), không đoán theo "mọi lỗi khác".</item>
    /// <item>Lỗi khác (giới hạn phần đầu multipart…) → <see cref="RequestLimitKind.FormValueLength"/>, Limit = số đầu tiên trong thông điệp.</item>
    /// </list>
    /// Ba trường hợp sau dùng <see cref="RequestFailureReason.FormValueLength"/>: trang 400 nói về độ dài trường, không nói về số ô dữ liệu.
    /// </summary>
    public static RequestFailureDiagnosis ClassifyFormError(string message)
    {
        if (ValueCountLimit().Match(message) is { Success: true } count)
            return new(RequestFailureReason.FormFieldLimit, RequestLimitKind.FormValueCount, GroupValue(count));
        if (ValueLengthLimit().Match(message) is { Success: true } value)
            return new(RequestFailureReason.FormValueLength, RequestLimitKind.FormValueLength, GroupValue(value));
        if (KeyLengthLimit().Match(message) is { Success: true } key)
            return new(RequestFailureReason.FormValueLength, RequestLimitKind.FormKeyLength, GroupValue(key));
        if (message.Contains(InvalidCharactersMessage, StringComparison.OrdinalIgnoreCase))
            return new(RequestFailureReason.FormMalformed, RequestLimitKind.FormMalformed);
        return new(RequestFailureReason.FormValueLength, RequestLimitKind.FormValueLength, LimitFrom(message));
    }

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
            return ClassifyFormError(e.Message);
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
