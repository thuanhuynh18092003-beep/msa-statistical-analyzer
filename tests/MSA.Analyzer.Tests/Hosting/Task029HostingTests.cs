using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using MSA.Analyzer.Web.Hosting;

namespace MSA.Analyzer.Tests.Hosting;

/// <summary>TASK-029: BUG-018 (phân loại lỗi đọc biểu mẫu) và M36 (giới hạn 8 MiB cho yêu cầu chunked/nhỏ).</summary>
public sealed class Task029HostingTests
{
    /// <summary>Thông điệp thật của FormReader/FormPipeReader/MultipartReader (.NET 10).</summary>
    [Theory]
    [InlineData("Form value count limit 10032 exceeded.", RequestFailureReason.FormFieldLimit, RequestLimitKind.FormValueCount, 10032L)]
    [InlineData("Form value length limit 4194304 exceeded.", RequestFailureReason.FormValueLength, RequestLimitKind.FormValueLength, 4194304L)]
    [InlineData("Form key length limit 2048 or value length limit 4194304 exceeded.", RequestFailureReason.FormValueLength, RequestLimitKind.FormValueLength, 4194304L)]
    [InlineData("Form key length limit 2048 exceeded.", RequestFailureReason.FormValueLength, RequestLimitKind.FormKeyLength, 2048L)]
    [InlineData("Multipart header length limit 16384 exceeded.", RequestFailureReason.FormValueLength, RequestLimitKind.FormValueLength, 16384L)]
    [InlineData("Multipart headers count limit 16 exceeded.", RequestFailureReason.FormValueLength, RequestLimitKind.FormValueLength, 16L)]
    [InlineData("Unexpected end of Stream, the content may have already been read by another component.", RequestFailureReason.FormValueLength, RequestLimitKind.FormValueLength, null)]
    // TASK-039 mục 4 (IM-D5): NUL trong tên/giá trị (FormPipeReader) là nguyên nhân riêng, không còn là FormValueLength.
    [InlineData("The form value contains invalid characters.", RequestFailureReason.FormMalformed, RequestLimitKind.FormMalformed, null)]
    // DEV-FIX-039A (QS-7, đột biến QM28 của QC): chỉ đúng thông điệp NUL là FormMalformed; thông điệp khác có chữ "invalid"/"characters" giữ FormValueLength.
    [InlineData("Form section has invalid Content-Disposition value: x", RequestFailureReason.FormValueLength, RequestLimitKind.FormValueLength, null)]
    [InlineData("The form value contains invalid data.", RequestFailureReason.FormValueLength, RequestLimitKind.FormValueLength, null)]
    [InlineData("Invalid header line: 2", RequestFailureReason.FormValueLength, RequestLimitKind.FormValueLength, 2L)]
    [InlineData("The form key contains invalid characters.", RequestFailureReason.FormValueLength, RequestLimitKind.FormValueLength, null)]
    public void ClassifyFormError_SeparatesFieldCountFromFieldLength_AndUsesLimitOfThatKind(
        string message, RequestFailureReason reason, RequestLimitKind kind, long? limit)
    {
        var diagnosis = RequestFailureFilter.ClassifyFormError(message);
        Assert.Equal(new RequestFailureDiagnosis(reason, kind, limit), diagnosis);
    }

    private sealed class BodySizeFeature : IHttpMaxRequestBodySizeFeature
    {
        public bool IsReadOnly => false;
        public long? MaxRequestBodySize { get; set; } = 30_000_000;
    }

    private static (AuthorizationFilterContext Context, BodySizeFeature Feature) Request(long? contentLength)
    {
        var http = new DefaultHttpContext();
        http.Request.Method = "POST";
        http.Request.ContentLength = contentLength;
        var feature = new BodySizeFeature();
        http.Features.Set<IHttpMaxRequestBodySizeFeature>(feature);
        var context = new AuthorizationFilterContext(new ActionContext(http, new RouteData(), new ActionDescriptor()), []);
        return (context, feature);
    }

    private static UploadRequestGuard Guard() => new(new RequestLimitLogger(
        new ListLogger<RequestLimitLogger>(), new ManualTimeProvider(DateTimeOffset.UnixEpoch)), new UploadDrainSlots(4));

    /// <summary>
    /// Mutant M36: yêu cầu không khai báo Content-Length (chunked) hoặc khai báo ≤ 8 MiB phải bị đặt giới hạn thân 8 MiB
    /// (thay cho 30 MB mặc định của Kestrel), và đi tiếp tới handler (không đặt Result).
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData(0L)]
    [InlineData(1024L)]
    [InlineData((long)UploadLimits.MaxRequestBytes)]
    public async Task Guard_ChunkedOrWithinLimit_SetsEightMebibyteBodyLimit_AndContinues(long? contentLength)
    {
        var (context, feature) = Request(contentLength);
        await Guard().OnAuthorizationAsync(context);
        Assert.Equal(UploadLimits.MaxRequestBytes, feature.MaxRequestBodySize);
        Assert.Null(context.Result);
        Assert.False(context.HttpContext.Items.ContainsKey(RequestFailureFilter.ItemKey));
    }

    /// <summary>Vượt trần cứng: trả 413 ngay, không nâng giới hạn để đọc bỏ.</summary>
    [Fact]
    public async Task Guard_OverHardCap_Returns413WithoutDraining()
    {
        var (context, feature) = Request(UploadLimits.MaxDrainBytes + 1);
        await Guard().OnAuthorizationAsync(context);
        Assert.Equal(StatusCodes.Status413PayloadTooLarge, Assert.IsType<StatusCodeResult>(context.Result).StatusCode);
        Assert.Equal(30_000_000L, feature.MaxRequestBodySize);
        Assert.Equal(RequestFailureReason.TooLarge, context.HttpContext.Items[RequestFailureFilter.ItemKey]);
    }
}
