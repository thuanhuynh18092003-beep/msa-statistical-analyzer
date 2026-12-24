using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using MSA.Analyzer.Core.GRR;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Data.WriteGate;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Web.Hosting;
using MSA.Analyzer.Web.Security;

namespace MSA.Analyzer.Web.Pages.GRR;

// SP-01: mỗi ô đo là một trường form; giới hạn mặc định 1.024 trường không đủ cho Worksheet tới 10.000 ô.
// SP-13/BUG-016: giới hạn kích thước yêu cầu 8 MiB do UploadRequestGuard đặt (thay [RequestSizeLimit]); tệp nhập vẫn tối đa 2 MB
// và được báo lỗi trên trang; yêu cầu vượt 8 MiB được đọc bỏ rồi nhận trang 413 tiếng Việt (không còn lỗi kết nối).
[UploadRequestGuard]
[RequestFormLimits(ValueCountLimit = WorksheetModel.MaxFormFields, MultipartBodyLengthLimit = WorksheetModel.MaxRequestBytes)]
public sealed class WorksheetModel(GrrWorksheetService service, GrrFileService files, GrrImportStore imports, ICurrentUser currentUser,
    MSA.Analyzer.Infrastructure.Auditing.AuditLog audit,
    ILogger<WorksheetModel> logger) : PageModel
{
    /// <summary>Số trường form tối đa: 10.000 ô đo (SPEC-GRR-LIMITS LIM-004) cộng các trường phụ (Token, WorksheetMarker, antiforgery).</summary>
    public const int MaxFormFields = GrrConfigurationLimits.MaxTotalRows + 32;
    public const int MaxRequestBytes = UploadLimits.MaxRequestBytes;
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
    /// <summary>LIM-022: cấu hình đã lưu nằm ngoài giới hạn GR&amp;R; trang không sinh lưới và khóa Lưu/Nhập/Phân tích/Xuất.</summary>
    public bool IsOutsideLimits { get; private set; }
    /// <summary>E-LIM-LEGACY cho Study ngoài giới hạn.</summary>
    public string? LimitsMessage { get; private set; }
    /// <summary>Thao tác (POST hoặc tải tệp) vừa bị từ chối vì Study ngoài giới hạn (LIM-023/LIM-024).</summary>
    public bool LimitsRejected { get; private set; }
    public Int128 ExpectedRows { get; private set; }
    public int SavedCount { get; private set; }
    public bool IsArchived { get; private set; }
    /// <summary>Q4: cảnh báo không chặn khi thiết kế nhỏ hơn mức khuyến nghị.</summary>
    public bool IsBelowRecommended { get; private set; }

    [RequirePermission(Permissions.StudyRead)]
    public async Task<IActionResult> OnGetAsync(Guid studyId, CancellationToken ct, Guid? resultId = null)
    {
        if (!ModelState.IsValid) return NotFound();
        if (resultId.HasValue) return RedirectToPage("./Results", new { studyId, resultId });
        try
        {
            await LoadAsync(studyId, ct);
            return Page();
        }
        // BUG-017: 404 không kèm nội dung để hiện trang "Không tìm thấy" tiếng Việt có bố cục.
        catch (StudyOperationException) { return NotFound(); }
    }

    [RequirePermission(Permissions.WorksheetEdit)]
    public async Task<IActionResult> OnPostSaveAsync(Guid studyId, CancellationToken ct)
    {
        HasUnsavedDraft = true;
        if (!await TryLoadAsync(studyId, ct)) return NotFound();
        if (IsOutsideLimits) return RejectOutsideLimits();
        try
        {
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
        catch (WriteGateTimeoutException e)
        {
            // ADR-003 §4.5.4: chưa ghi gì; số đo người dùng vừa nhập vẫn hiện trên form để lưu lại.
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

    [RequirePermission(Permissions.WorksheetEdit)]
    public async Task<IActionResult> OnPostValidateAsync(Guid studyId, CancellationToken ct)
    {
        if (!await TryLoadAsync(studyId, ct)) return NotFound();
        if (IsOutsideLimits) return RejectOutsideLimits();
        if (Measurements.Count != Rows.Count) RestoreWorksheetMeasurements();
        return Page();
    }

    [RequirePermission(Permissions.AnalysisRun)]
    public async Task<IActionResult> OnPostAnalyzeAsync(Guid studyId, CancellationToken ct)
    {
        if (!await TryLoadAsync(studyId, ct)) return NotFound();
        if (IsOutsideLimits) return RejectOutsideLimits();
        try
        {
            RestoreWorksheetMeasurements();
            if (!ModelState.IsValid) return Page();
            var resultId = await service.AnalyzeAsync(studyId, Token, DatasetVersion, ct);
            return RedirectToPage("./Results", new { studyId, resultId });
        }
        catch (StudyOperationException e) { ModelState.AddModelError("", e.Message); }
        catch (WriteGateTimeoutException e) { ModelState.AddModelError("", e.Message); }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogError(e, "Lỗi phân tích GR&R của {StudyId}, phiên bản {DatasetVersion}", studyId, DatasetVersion);
            ModelState.AddModelError("", "Không thể hoàn tất phân tích GR&R. Hãy kiểm tra dữ liệu và thử lại.");
        }
        return Page();
    }

    [RequirePermission(Permissions.WorksheetImport)]
    public async Task<IActionResult> OnPostPreviewAsync(Guid studyId, CancellationToken ct)
    {
        if (!await TryLoadAsync(studyId, ct)) return NotFound();
        if (IsOutsideLimits) return RejectOutsideLimits();
        RestoreWorksheetMeasurements();
        if (ImportFile is null || ImportFile.Length == 0 || ImportFile.Length > GrrFileService.MaxBytes)
        { ModelState.AddModelError("", "Chọn tệp CSV/XLSX không rỗng và tối đa 2 MB."); return Page(); }
        // SP-12: đọc thẳng vào mảng đúng kích thước (không qua MemoryStream + ToArray), mảng này được giữ trong bộ đệm có giới hạn.
        var bytes = new byte[ImportFile.Length];
        await using (var stream = ImportFile.OpenReadStream()) await stream.ReadExactlyAsync(bytes, ct);
        ImportFileName = Path.GetFileName(ImportFile.FileName);
        ImportPreview = files.Parse(ImportFileName, bytes, Rows);
        if (ImportPreview.Errors.Count == 0)
            ImportKey = imports.Add(new GrrPendingImport(studyId, Token, ImportFileName, bytes, currentUser.UserId!));
        return Page();
    }

    [RequirePermission(Permissions.WorksheetImport)]
    public async Task<IActionResult> OnPostConfirmAsync(Guid studyId, string importKey, bool replaceExisting, CancellationToken ct)
    {
        if (!await TryLoadAsync(studyId, ct)) return NotFound();
        if (IsOutsideLimits) return RejectOutsideLimits();
        RestoreWorksheetMeasurements();
        var pending = imports.Get(importKey, studyId, currentUser.UserId);
        if (pending is null)
        { ModelState.AddModelError("", "Bản xem trước đã hết hạn. Hãy tải tệp lên lại."); return Page(); }
        var preview = files.Parse(pending.FileName, pending.Bytes, Rows);
        if (preview.Errors.Count > 0)
        {
            // Bản xem trước không còn dùng được với dữ liệu hiện tại: loại khỏi bộ đệm (SP-12).
            imports.Remove(importKey);
            foreach (var error in preview.Errors.Take(20)) ModelState.AddModelError("", error);
            return Page();
        }
        // Giữ bản xem trước để người dùng quay lại, đánh dấu cho phép ghi đè rồi xác nhận lại.
        if (preview.Conflicts > 0 && !replaceExisting)
        { ModelState.AddModelError("", "Có số đo đã lưu bị thay đổi. Hãy xác nhận ghi đè sau khi kiểm tra lại."); return Page(); }
        try
        {
            var map = preview.Rows.ToDictionary(x => (x.Part, x.Operator, x.Trial));
            var merged = Rows.Select(x => map.TryGetValue((x.PartId, x.OperatorId, x.Trial), out var value) ? x with { Measurement = value.Measurement } : x).ToList();
            // TASK-035: sự kiện Worksheet.ImportConfirm (định dạng tệp, số dòng hợp lệ; không ghi tên/nội dung tệp).
            await service.ImportAsync(studyId, pending.Token, merged, ImportFormat(pending.FileName), preview.ValidRows, replaceExisting, ct);
            imports.Remove(importKey);
            TempData["Success"] = $"Đã nhập {preview.ValidRows} dòng vào cơ sở dữ liệu.";
            return RedirectToPage(new { studyId });
        }
        catch (StudyOperationException e) { ModelState.AddModelError("", e.Message); return Page(); }
        // Bản xem trước vẫn còn trong bộ đệm: người dùng xác nhận lại được mà không phải tải tệp lên.
        catch (WriteGateTimeoutException e)
        {
            ImportPreview = preview;
            ImportFileName = pending.FileName;
            ImportKey = importKey;
            ModelState.AddModelError("", e.Message);
            return Page();
        }
    }

    [RequirePermission(Permissions.WorksheetExport)]
    public async Task<IActionResult> OnGetExportAsync(Guid studyId, string? format, CancellationToken ct)
    {
        if (!ModelState.IsValid || format is not ("csv" or "xlsx")) return BadRequest();
        List<GrrWorksheetRow> rows;
        bool outside;
        try { (outside, rows) = await LoadForDownloadAsync(studyId, ct); }
        catch (StudyOperationException) { return NotFound(); } // BUG-017: trang 404 HTML (tải tệp cũng vậy)
        if (outside) return await RejectDownloadAsync(studyId, ct);
        var content = format == "csv" ? files.ExportCsv(rows) : files.ExportXlsx(rows, false);
        // TASK-035: sự kiện Worksheet.Export (giao dịch riêng) trước khi trả tệp.
        await audit.RecordAsync(MSA.Analyzer.Core.Auditing.AuditActions.WorksheetExport, studyId, details: new { kind = "GRR", format, template = false }, ct: ct);
        return format == "csv" ? File(content, "text/csv; charset=utf-8", "GRR.csv") :
            File(content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "GRR.xlsx");
    }

    [RequirePermission(Permissions.WorksheetExport)]
    public async Task<IActionResult> OnGetTemplateAsync(Guid studyId, CancellationToken ct)
    {
        if (!ModelState.IsValid) return NotFound();
        List<GrrWorksheetRow> rows;
        bool outside;
        try { (outside, rows) = await LoadForDownloadAsync(studyId, ct); }
        catch (StudyOperationException) { return NotFound(); } // BUG-017: trang 404 HTML (tải tệp cũng vậy)
        if (outside) return await RejectDownloadAsync(studyId, ct);
        var template = files.ExportXlsx(rows, true);
        await audit.RecordAsync(MSA.Analyzer.Core.Auditing.AuditActions.WorksheetExport, studyId, details: new { kind = "GRR", format = "xlsx", template = true }, ct: ct);
        return File(template, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "GRR_Template.xlsx");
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
        DatasetVersion = Request.Method == "POST" ? DatasetVersion : study.DatasetVersion;
        IsArchived = study.IsArchived;
        ExpectedRows = GrrConfigurationLimits.TotalRows(Parts, Operators, Trials);
        IsOutsideLimits = !GrrConfigurationLimits.IsWithinLimits(Parts, Operators, Trials);
        Rows = rows;
        if (IsOutsideLimits)
        {
            // LIM-022: không sinh lưới, không tính "0/0 tổ hợp hợp lệ"; chỉ đếm số đo đã lưu. Không ghi gì (LIM-020).
            LimitsMessage = GrrConfigurationLimits.LegacyMessage(Parts, Operators, Trials);
            SavedCount = await service.CountObservationsAsync(studyId, ct);
            Readiness = null;
            Measurements = [];
            return;
        }
        IsBelowRecommended = GrrConfigurationLimits.IsBelowRecommended(StudyType.Grr, Parts, Operators, Trials);
        Readiness = await service.GetReadinessAsync(studyId, ct);
        if (Request.Method != "POST") RestoreWorksheetMeasurements();
    }

    /// <summary>
    /// TASK-030 (N2): lỗi của ô đo thứ <paramref name="index"/>, cho ra cùng HTML với <c>asp-validation-for="Measurements[i]"</c>
    /// nhưng không tạo biểu thức mô hình cho từng dòng (10.000 lần ở cấu hình tối đa).
    /// </summary>
    public string? MeasurementError(int index) =>
        ModelState.TryGetValue($"Measurements[{index}]", out var entry) && entry.Errors.Count > 0
            ? (entry.Errors.FirstOrDefault(error => !string.IsNullOrEmpty(error.ErrorMessage)) ?? entry.Errors[0]).ErrorMessage
            : null;

    /// <summary>LIM-023: từ chối POST Lưu/Kiểm tra/Xem trước/Xác nhận nhập/Phân tích của Study ngoài giới hạn; trả 200 kèm E-LIM-LEGACY, không ghi gì.</summary>
    private PageResult RejectOutsideLimits()
    {
        LimitsRejected = true;
        HasUnsavedDraft = false;
        logger.LogInformation("Từ chối thao tác {Handler} trên Worksheet GR&R ngoài giới hạn cấu hình {StudyId}",
            LogText.Safe(PageHandlerName.Selected(HttpContext), 32), StudyId);
        return Page();
    }

    /// <summary>Nạp lưới cho Xuất CSV/XLSX và Tải mẫu; <c>true</c> nếu Study nằm ngoài giới hạn (lưới không được sinh).</summary>
    private async Task<(bool OutsideLimits, List<GrrWorksheetRow> Rows)> LoadForDownloadAsync(Guid studyId, CancellationToken ct)
    {
        var (study, rows) = await service.LoadAsync(studyId, ct);
        var c = study.Configuration;
        return (!GrrConfigurationLimits.IsWithinLimits(c.NumberOfParts, c.NumberOfAppraisers, c.NumberOfTrials), rows);
    }

    /// <summary>LIM-024 (Q6): Xuất/Tải mẫu của Study ngoài giới hạn bị từ chối: 409 kèm trang Worksheet có E-LIM-LEGACY, không sinh tệp.</summary>
    private async Task<IActionResult> RejectDownloadAsync(Guid studyId, CancellationToken ct)
    {
        await LoadAsync(studyId, ct);
        var page = RejectOutsideLimits();
        page.StatusCode = StatusCodes.Status409Conflict;
        return page;
    }

    /// <summary>
    /// BUG-015: nạp Study cho handler POST. <see cref="GrrWorksheetService.LoadAsync"/> và
    /// <see cref="GrrWorksheetService.GetReadinessAsync"/> chỉ ném <see cref="StudyOperationException"/> khi Study không tồn tại
    /// hoặc không phải GR&amp;R; khi đó handler trả 404 (như GET, Export, Template) thay vì để lỗi thành 500.
    /// </summary>
    private async Task<bool> TryLoadAsync(Guid studyId, CancellationToken ct)
    {
        try
        {
            await LoadAsync(studyId, ct);
            return true;
        }
        catch (StudyOperationException) { return false; }
    }

    private static string ImportFormat(string fileName) =>
        Path.GetExtension(fileName).Equals(".xlsx", StringComparison.OrdinalIgnoreCase) ? "xlsx" : "csv";

    private void RestoreWorksheetMeasurements() => Measurements = Rows.Select(x => x.Measurement?.ToString(CultureInfo.InvariantCulture)).ToList();
}
