using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Caching.Memory;
using MSA.Analyzer.Core.GRR;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Services;

namespace MSA.Analyzer.Web.Pages.GRR;

// SP-01: mỗi ô đo là một trường form; giới hạn mặc định 1.024 trường không đủ cho Worksheet tới 10.000 ô.
// SP-13: giới hạn kích thước yêu cầu có chủ đích (UploadLimits), tệp nhập vẫn tối đa 2 MB và được báo lỗi trên trang.
[RequestSizeLimit(WorksheetModel.MaxRequestBytes)]
[RequestFormLimits(ValueCountLimit = WorksheetModel.MaxFormFields, MultipartBodyLengthLimit = WorksheetModel.MaxRequestBytes)]
public sealed class WorksheetModel(GrrWorksheetService service, GrrFileService files, IMemoryCache cache, ILogger<WorksheetModel> logger) : PageModel
{
    /// <summary>Số trường form tối đa: 10.000 ô đo cộng các trường phụ (Token, WorksheetMarker, antiforgery).</summary>
    public const int MaxFormFields = GrrFileService.MaxRows + 32;
    public const int MaxRequestBytes = MSA.Analyzer.Web.Hosting.UploadLimits.MaxRequestBytes;
    private sealed record PendingImport(Guid StudyId, Guid Token, string FileName, byte[] Bytes);
    public string Code { get; private set; } = "";
    public string Name { get; private set; } = "";
    public string Unit { get; private set; } = "";
    public int Parts { get; private set; }
    public int Operators { get; private set; }
    public int Trials { get; private set; }
    public Guid StudyId { get; private set; }
    [BindProperty] public Guid Token { get; set; }
    [BindProperty] public long DatasetVersion { get; set; }
    [BindProperty] public List<string?> Measurements { get; set; } = [];
    [BindProperty] public string? WorksheetMarker { get; set; }
    public List<GrrWorksheetRow> Rows { get; private set; } = [];
    public GrrReadinessResult? Readiness { get; private set; }
    public bool IsEngineAvailable => true;
    public bool HasUnsavedDraft { get; private set; }
    public bool CanAnalyze => !HasUnsavedDraft && Readiness?.IsReady == true && IsEngineAvailable;
    public string? AnalysisMessage { get; private set; }
    public GrrImportPreview? ImportPreview { get; private set; }
    public string? ImportFileName { get; private set; }
    public string? ImportKey { get; private set; }
    [BindProperty] public IFormFile? ImportFile { get; set; }

    public async Task<IActionResult> OnGetAsync(Guid studyId, CancellationToken ct, Guid? resultId = null)
    {
        if (!ModelState.IsValid) return NotFound();
        if (resultId.HasValue) return RedirectToPage("./Results", new { studyId, resultId });
        try
        {
            await LoadAsync(studyId, ct);
            return Page();
        }
        catch (StudyOperationException e) { return NotFound(e.Message); }
    }

    public async Task<IActionResult> OnPostSaveAsync(Guid studyId, CancellationToken ct)
    {
        HasUnsavedDraft = true;
        try
        {
            await LoadAsync(studyId, ct);
            if (WorksheetMarker != "complete" || Measurements.Count != Rows.Count ||
                Enumerable.Range(0, Rows.Count).Any(i => !Request.Form.TryGetValue($"Measurements[{i}]", out var values) || values.Count != 1) ||
                Request.Form.Keys.Count(key => key.StartsWith("Measurements[", StringComparison.Ordinal)) != Rows.Count)
                ModelState.AddModelError("", "Dữ liệu bảng đo thiếu hoặc sai cấu trúc. Hãy tải lại trang trước khi lưu.");
            else
            {
                var rows = new List<GrrWorksheetRow>();
                for (var i = 0; i < Rows.Count; i++)
                {
                    decimal? value = null;
                    var raw = Measurements[i]?.Trim();
                    if (!string.IsNullOrEmpty(raw))
                    {
                        if (!decimal.TryParse(raw, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed))
                            ModelState.AddModelError($"Measurements[{i}]", $"Dòng {i + 1}: số đo không hợp lệ. Dùng dấu chấm cho phần thập phân, không dùng dấu phân nhóm.");
                        else value = parsed;
                    }
                    rows.Add(Rows[i] with { Measurement = value });
                }
                Rows = rows;
                if (ModelState.IsValid)
                {
                    Token = await service.SaveAsync(studyId, Token, rows, ct);
                    HasUnsavedDraft = false;
                    TempData["Success"] = "Đã lưu bản nháp vào cơ sở dữ liệu.";
                    return RedirectToPage(new { studyId });
                }
            }
            return Page();
        }
        catch (StudyOperationException e)
        {
            ModelState.AddModelError("", e.Message);
            return Page();
        }
        catch (Exception e)
        {
            logger.LogError(e, "Lỗi lưu worksheet GR&R của {StudyId}", studyId);
            ModelState.AddModelError("", "Không thể lưu dữ liệu. Vui lòng thử lại.");
            return Page();
        }
    }

    public async Task<IActionResult> OnPostValidateAsync(Guid studyId, CancellationToken ct)
    {
        await LoadAsync(studyId, ct);
        if (Measurements.Count != Rows.Count) RestoreWorksheetMeasurements();
        return Page();
    }

    public async Task<IActionResult> OnPostAnalyzeAsync(Guid studyId, CancellationToken ct)
    {
        try
        {
            await LoadAsync(studyId, ct);
            RestoreWorksheetMeasurements();
            if (!ModelState.IsValid) return Page();
            var resultId = await service.AnalyzeAsync(studyId, Token, DatasetVersion, ct);
            return RedirectToPage("./Results", new { studyId, resultId });
        }
        catch (StudyOperationException e) { ModelState.AddModelError("", e.Message); }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogError(e, "Lỗi phân tích GR&R của {StudyId}, phiên bản {DatasetVersion}", studyId, DatasetVersion);
            ModelState.AddModelError("", "Không thể hoàn tất phân tích GR&R. Hãy kiểm tra dữ liệu và thử lại.");
        }
        return Page();
    }

    public async Task<IActionResult> OnPostPreviewAsync(Guid studyId, CancellationToken ct)
    {
        await LoadAsync(studyId, ct);
        RestoreWorksheetMeasurements();
        if (ImportFile is null || ImportFile.Length == 0 || ImportFile.Length > GrrFileService.MaxBytes)
        { ModelState.AddModelError("", "Chọn tệp CSV/XLSX không rỗng và tối đa 2 MB."); return Page(); }
        await using var stream = new MemoryStream(); await ImportFile.CopyToAsync(stream, ct);
        var bytes = stream.ToArray(); ImportFileName = Path.GetFileName(ImportFile.FileName);
        ImportPreview = files.Parse(ImportFileName, bytes, Rows);
        if (ImportPreview.Errors.Count == 0)
        {
            ImportKey = Guid.NewGuid().ToString("N");
            cache.Set(ImportKey, new PendingImport(studyId, Token, ImportFileName, bytes), TimeSpan.FromMinutes(10));
        }
        return Page();
    }

    public async Task<IActionResult> OnPostConfirmAsync(Guid studyId, string importKey, bool replaceExisting, CancellationToken ct)
    {
        await LoadAsync(studyId, ct);
        RestoreWorksheetMeasurements();
        if (!cache.TryGetValue(importKey, out PendingImport? pending) || pending is null || pending.StudyId != studyId)
        { ModelState.AddModelError("", "Bản xem trước đã hết hạn. Hãy tải tệp lên lại."); return Page(); }
        var preview = files.Parse(pending.FileName, pending.Bytes, Rows);
        if (preview.Errors.Count > 0)
        { foreach (var error in preview.Errors.Take(20)) ModelState.AddModelError("", error); return Page(); }
        if (preview.Conflicts > 0 && !replaceExisting)
        { ModelState.AddModelError("", "Có số đo đã lưu bị thay đổi. Hãy xác nhận ghi đè sau khi kiểm tra lại."); return Page(); }
        try
        {
            var map = preview.Rows.ToDictionary(x => (x.Part, x.Operator, x.Trial));
            var merged = Rows.Select(x => map.TryGetValue((x.PartId, x.OperatorId, x.Trial), out var value) ? x with { Measurement = value.Measurement } : x).ToList();
            await service.SaveAsync(studyId, pending.Token, merged, ct);
            cache.Remove(importKey);
            TempData["Success"] = $"Đã nhập {preview.ValidRows} dòng vào cơ sở dữ liệu.";
            return RedirectToPage(new { studyId });
        }
        catch (StudyOperationException e) { ModelState.AddModelError("", e.Message); return Page(); }
    }

    public async Task<IActionResult> OnGetExportAsync(Guid studyId, string? format, CancellationToken ct)
    {
        if (!ModelState.IsValid || format is not ("csv" or "xlsx")) return BadRequest();
        List<GrrWorksheetRow> rows;
        try { (_, rows) = await service.LoadAsync(studyId, ct); }
        catch (StudyOperationException e) { return NotFound(e.Message); }
        return format == "csv" ? File(files.ExportCsv(rows), "text/csv; charset=utf-8", "GRR.csv") :
            File(files.ExportXlsx(rows, false), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "GRR.xlsx");
    }

    public async Task<IActionResult> OnGetTemplateAsync(Guid studyId, CancellationToken ct)
    {
        if (!ModelState.IsValid) return NotFound();
        List<GrrWorksheetRow> rows;
        try { (_, rows) = await service.LoadAsync(studyId, ct); }
        catch (StudyOperationException e) { return NotFound(e.Message); }
        return File(files.ExportXlsx(rows, true), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "GRR_Template.xlsx");
    }

    private async Task LoadAsync(Guid studyId, CancellationToken ct)
    {
        var (study, rows) = await service.LoadAsync(studyId, ct);
        StudyId = studyId;
        Code = $"{study.ModelCode ?? study.Code} · {study.ProcessCode ?? "Chưa cập nhật"}";
        Name = study.ProcessName ?? study.Name;
        Unit = study.Configuration.MeasurementUnit ?? "";
        Parts = study.Configuration.NumberOfParts;
        Operators = study.Configuration.NumberOfAppraisers;
        Trials = study.Configuration.NumberOfTrials;
        Token = Request.Method == "POST" ? Token : study.ConcurrencyToken;
        Rows = rows;
        Readiness = await service.GetReadinessAsync(studyId, ct);
        DatasetVersion = Request.Method == "POST" ? DatasetVersion : study.DatasetVersion;
        if (Request.Method != "POST") RestoreWorksheetMeasurements();
    }

    private void RestoreWorksheetMeasurements() => Measurements = Rows.Select(x => x.Measurement?.ToString(CultureInfo.InvariantCulture)).ToList();
}
