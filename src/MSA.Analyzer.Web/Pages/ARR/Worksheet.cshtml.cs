using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Data.Sqlite;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Data.WriteGate;
using MSA.Analyzer.Infrastructure.Services;

using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Web.Security;

namespace MSA.Analyzer.Web.Pages.ARR;

[RequestFormLimits(ValueCountLimit = 2010)]
public sealed class WorksheetModel(ArrWorksheetService service, ArrFileService files, ArrAnalysisService analysis,
    MSA.Analyzer.Infrastructure.Auditing.AuditLog audit, ILogger<WorksheetModel> logger) : PageModel
{
    public ArrWorksheet Worksheet { get; private set; } = null!;
    public IReadOnlyDictionary<string, string[]>? Draft { get; private set; }
    public Guid? RecoveryStudyId { get; private set; }
    public int RecoveryPageNumber { get; private set; } = 1;
    public ArrDatasetSummary Summary { get; private set; } = null!;
    public Guid? LatestResultId { get; private set; }
    [BindProperty] public Guid Token { get; set; }

    [RequirePermission(Permissions.StudyRead)]
    public async Task<IActionResult> OnGetAsync(Guid studyId, int pageNumber = 1, CancellationToken ct = default)
    {
        if (!ModelState.IsValid) return NotFound();
        try
        {
            Worksheet = await service.LoadAsync(studyId, pageNumber, ct);
            Summary = await service.GetSummaryAsync(studyId, ct);
            LatestResultId = await analysis.LatestIdAsync(studyId, ct);
            Token = Worksheet.Study.ConcurrencyToken;
            return Page();
        }
        catch (StudyOperationException) { return NotFound(); } // BUG-017: trang 404 tiếng Việt có bố cục
    }

    [RequirePermission(Permissions.AnalysisRun)]
    public async Task<IActionResult> OnPostAnalyzeAsync(Guid studyId, int pageNumber, int datasetVersion, CancellationToken ct)
    {
        // BUG-015: Study không tồn tại hoặc không phải AR&R trả 404 (trước đây 302 về trang Worksheet rồi mới 404).
        if (!await service.ExistsAsync(studyId, ct)) return NotFound();
        try
        {
            if (!ModelState.IsValid || Request.Form[nameof(Token)].Count != 1 ||
                Request.Form[nameof(datasetVersion)].Count != 1)
                throw new StudyOperationException("Thông tin phiên bản bảng dữ liệu không hợp lệ.");
            var resultId = await analysis.AnalyzeAsync(studyId, Token, datasetVersion, ct);
            return RedirectToPage("./Results", new { studyId, resultId, pageNumber });
        }
        catch (StudyOperationException ex) { TempData["ArrAnalysisError"] = ex.Message; }
        catch (WriteGateTimeoutException ex) { TempData["ArrAnalysisError"] = ex.Message; }
        catch (Exception ex) when (ex is SqliteException or Microsoft.EntityFrameworkCore.DbUpdateException)
        {
            logger.LogWarning(ex, "Không thể lưu kết quả AR&R cho Study {StudyId}", studyId);
            TempData["ArrAnalysisError"] = "Không thể lưu kết quả phân tích. Hãy thử lại.";
        }
        return RedirectToPage(new { studyId, pageNumber });
    }

    [RequirePermission(Permissions.WorksheetEdit)]
    public async Task<IActionResult> OnPostAsync(Guid studyId, int pageNumber = 1, CancellationToken ct = default)
    {
        // BUG-015: Study không tồn tại hoặc không phải AR&R trả 404 (trước đây 409 kèm trang khôi phục bản nháp).
        // 409 vẫn dùng cho xung đột phiên bản và trang không còn tồn tại sau khi cấu hình đổi (khôi phục bản nháp).
        if (!await service.ExistsAsync(studyId, ct)) return NotFound();
        var form = await Request.ReadFormAsync(ct);
        Draft = form.Where(pair => pair.Key != nameof(Token) && pair.Key != "__RequestVerificationToken")
            .ToDictionary(pair => pair.Key, pair => pair.Value.Select(x => x ?? "").ToArray(), StringComparer.Ordinal);
        try
        {
            if (!ModelState.IsValid || form[nameof(Token)].Count != 1)
                throw new StudyOperationException("Thông tin phiên bản bảng dữ liệu không hợp lệ.");
            await service.SaveAsync(studyId, pageNumber, Token, Draft, ct);
            TempData["ArrSaved"] = "Đã lưu đánh giá và chuẩn tham chiếu.";
            return RedirectToPage(new { studyId, pageNumber });
        }
        catch (StudyOperationException ex) { ModelState.AddModelError("", ex.Message); }
        // ADR-003 §4.5.4: chưa ghi gì; bản nháp (Draft) được hiện lại trên form.
        catch (WriteGateTimeoutException ex) { ModelState.AddModelError("", ex.Message); }
        catch (SqliteException ex)
        {
            logger.LogWarning(ex, "Không thể lưu Worksheet AR&R cho Study {StudyId}", studyId);
            ModelState.AddModelError("", "Không thể lưu bảng dữ liệu. Hãy thử lại.");
        }
        try { Worksheet = await service.LoadAsync(studyId, pageNumber, ct); }
        catch (StudyOperationException ex)
        {
            ModelState.AddModelError("", ex.Message);
            return RecoverDraft(studyId, 1);
        }
        if (Worksheet.Study.ConcurrencyToken != Token)
            return RecoverDraft(studyId, Worksheet.PageNumber);
        Summary = await service.GetSummaryAsync(studyId, ct);
        return Page();
    }

    [RequirePermission(Permissions.WorksheetExport)]
    public async Task<IActionResult> OnGetDownloadAsync(Guid studyId, string format, bool template, CancellationToken ct)
    {
        if (!ModelState.IsValid || format is not ("csv" or "xlsx")) return BadRequest();
        var stream = new FileStream(Path.Combine(Path.GetTempPath(), $"msa-arr-{Guid.NewGuid():N}.tmp"),
            FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        try
        {
            if (template) await service.LoadAsync(studyId, 1, ct);
            var xlsx = format == "xlsx";
            await files.WriteAsync(stream, xlsx,
                template ? ArrFileService.TemplateAsync() : service.ExportAsync(studyId, ct), ct);
            // TASK-035: sự kiện Worksheet.Export (giao dịch riêng, sau khi đọc xong dữ liệu) trước khi trả tệp.
            await audit.RecordAsync(MSA.Analyzer.Core.Auditing.AuditActions.WorksheetExport, studyId,
                details: new { kind = "ARR", format, template }, ct: ct);
            stream.Position = 0;
            var mime = xlsx ? "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" : "text/csv; charset=utf-8";
            return File(stream, mime, $"ARR-{(template ? "mau" : studyId.ToString("N"))}.{format}");
        }
        catch (StudyOperationException)
        {
            await stream.DisposeAsync();
            return NotFound(); // BUG-022: trang 404 tiếng Việt có bố cục, thống nhất với GR&R (BUG-017)
        }
        catch
        {
            await stream.DisposeAsync();
            throw;
        }
    }

    public string CompareSaved(ArrAssessmentCell cell)
    {
        if (!Worksheet.Values.TryGetValue(cell.FormKey, out var assessment))
            return "Chưa đối chiếu · Thiếu đánh giá";
        if (!Worksheet.Values.TryGetValue(ArrWorksheet.ReferenceKey(cell.PartId), out var reference))
            return "Chưa đối chiếu · Thiếu chuẩn";
        return assessment == reference ? "Khớp chuẩn" : "Không khớp chuẩn";
    }

    private IActionResult RecoverDraft(Guid studyId, int pageNumber)
    {
        Response.StatusCode = StatusCodes.Status409Conflict;
        RecoveryStudyId = studyId;
        RecoveryPageNumber = pageNumber;
        return Page();
    }

    public string DisplayValue(string key) => Draft is not null
        ? (Draft.TryGetValue(key, out var input) ? input.FirstOrDefault() ?? "" : "")
        : Worksheet.Values.TryGetValue(key, out var accepted) ? (accepted ? "OK" : "NG") : "";
}
