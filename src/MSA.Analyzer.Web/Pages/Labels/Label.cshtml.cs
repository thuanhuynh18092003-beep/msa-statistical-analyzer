using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Infrastructure.Entities;
using MSA.Analyzer.Infrastructure.Qr;
using MSA.Analyzer.Web.Hosting;
using MSA.Analyzer.Web.Reporting;
using MSA.Analyzer.Web.Security;
using MSA.Analyzer.Web.ViewModels;

namespace MSA.Analyzer.Web.Pages.Labels;

/// <summary>
/// TASK-045 (SPEC-QR-PRINT v1.1 §3.4, §4.3; ADR-007 §30.3): trang tem và PDF tem. Mở/tải là POST có antiforgery vì mỗi lần là một dòng ghi và có
/// giới hạn; GET không trả nội dung tem mà quay về trang Kết quả của run. Điều kiện, ghi nhật ký và giới hạn nằm ở <see cref="LabelRenderService"/>.
/// </summary>
public sealed class LabelModel(LabelRenderService labels, QrOptions options, IConfiguration configuration) : PageModel
{
    public const string MissingFontMessage = "Chưa có phông TrueType để tạo PDF. Liên hệ quản trị hoặc dùng In tem trên trang tem.";

    /// <summary>Có khi mở được tem.</summary>
    public LabelRenderSource? Source { get; private set; }
    /// <summary>SVG do máy chủ sinh; chữ đã mã hóa HTML (<see cref="LabelSvg"/>).</summary>
    public string? Svg { get; private set; }
    public QrFailureBlock? Failure { get; private set; }
    public Guid? StudyId { get; private set; }
    public Guid? RunId { get; private set; }
    public int RenderLimit => options.Label.RenderMaxPerUserPerHour;

    [QrFeature]
    [RequirePermission(Permissions.QrPrint)]
    public async Task<IActionResult> OnGetAsync(Guid labelId, CancellationToken ct) =>
        await labels.LocateAsync(labelId, ct) is { } run
            ? RedirectToPage("/GRR/Results", new { studyId = run.StudyId, resultId = run.RunId })
            : NotFound();

    [QrFeature]
    [RequirePermission(Permissions.QrPrint)]
    public async Task<IActionResult> OnPostOpenAsync(Guid labelId, CancellationToken ct)
    {
        var result = await labels.RenderAsync(labelId, LabelRenderEvent.PageFormat, LabelSvg.Render, ct);
        if (!result.Succeeded) return Refuse(result);
        NoCacheHeaders.Apply(Response);
        (Source, Svg, StudyId, RunId) = (result.Source, result.Content, result.StudyId, result.RunId);
        return Page();
    }

    [QrFeature]
    [RequirePermission(Permissions.QrPrint)]
    public Task<IActionResult> OnPostPdfLabelAsync(Guid labelId, CancellationToken ct) => PdfAsync(labelId, LabelRenderEvent.PdfLabelFormat, a4: false, ct);

    [QrFeature]
    [RequirePermission(Permissions.QrPrint)]
    public Task<IActionResult> OnPostPdfA4Async(Guid labelId, CancellationToken ct) => PdfAsync(labelId, LabelRenderEvent.PdfA4Format, a4: true, ct);

    private async Task<IActionResult> PdfAsync(Guid labelId, string format, bool a4, CancellationToken ct)
    {
        // Thiếu phông thì dừng trước khi ghi nhật ký: không có tệp nào được trả.
        if (ReportFontResolver.FindFont(configuration["Reports:FontPath"]) is null)
        {
            if (await labels.LocateAsync(labelId, ct) is { } run) (StudyId, RunId) = (run.StudyId, run.RunId);
            return Fail(StatusCodes.Status503ServiceUnavailable, new(MissingFontMessage, [], []));
        }
        var result = await labels.RenderAsync<byte[]>(labelId, format, a4 ? LabelPdfRenderer.RenderA4 : LabelPdfRenderer.RenderLabel, ct);
        if (!result.Succeeded) return Refuse(result);
        NoCacheHeaders.Apply(Response);
        return File(result.Content!, "application/pdf", LabelPdfRenderer.FileName(result.Source!, a4));
    }

    private PageResult Refuse<T>(LabelRenderResult<T> result) where T : class
    {
        (StudyId, RunId) = (result.StudyId, result.RunId);
        if (result.RetryAfter is { } wait)
            Response.Headers.RetryAfter = Math.Max(1, (long)Math.Ceiling(wait.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        return Fail(result.Status switch
        {
            QrActionStatus.Forbidden => StatusCodes.Status403Forbidden,
            QrActionStatus.NotFound => StatusCodes.Status404NotFound,
            QrActionStatus.RateLimited => StatusCodes.Status429TooManyRequests,
            _ => StatusCodes.Status409Conflict
        }, new(result.Message, result.RuleCodes, result.Reasons));
    }

    private PageResult Fail(int status, QrFailureBlock failure)
    {
        NoCacheHeaders.Apply(Response);
        Response.StatusCode = status;
        Failure = failure;
        return Page();
    }
}
