using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Caching.Memory;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Data.WriteGate;
using MSA.Analyzer.Infrastructure.Services;

using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Web.Security;

namespace MSA.Analyzer.Web.Pages.ARR;

/// <param name="UserId">TASK-034 (ADR-002 §4.7): người tải tệp lên; chỉ chính người đó xác nhận được bản xem trước.</param>
public sealed record PendingArrImport(Guid StudyId, bool Overwrite, ArrFileData Data, ArrImportPreview Preview, string UserId);

public sealed class ArrImportStore : IDisposable
{
    private readonly MemoryCache cache = new(new MemoryCacheOptions { SizeLimit = 100_000 });

    public Guid Add(PendingArrImport import)
    {
        if (string.IsNullOrEmpty(import.UserId)) throw new ArgumentException("Bản xem trước phải gắn với người dùng.", nameof(import));
        var id = Guid.NewGuid();
        cache.Set(id, import, new MemoryCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10),
            Size = Math.Max(1, import.Data.Rows.Count)
        });
        return id;
    }

    public PendingArrImport? Take(Guid id, Guid studyId, string? userId)
    {
        lock (cache)
        {
            if (!cache.TryGetValue<PendingArrImport>(id, out var import) || import?.StudyId != studyId ||
                string.IsNullOrEmpty(userId) || !string.Equals(import.UserId, userId, StringComparison.Ordinal)) return null;
            cache.Remove(id);
            return import;
        }
    }

    public void Dispose() => cache.Dispose();
}

// SP-13/BUG-016: giới hạn yêu cầu 8 MiB (UploadRequestGuard, thay [RequestSizeLimit]) có dư so với giới hạn tệp 5 MiB để báo lỗi
// tiếng Việt ngay trên trang; yêu cầu vượt 8 MiB được đọc bỏ rồi nhận trang 413 tiếng Việt (xem UploadLimits).
[MSA.Analyzer.Web.Hosting.UploadRequestGuard]
[RequestFormLimits(MultipartBodyLengthLimit = MSA.Analyzer.Web.Hosting.UploadLimits.MaxRequestBytes)]
public sealed class ImportModel(ArrWorksheetService worksheet, ArrFileService files, ArrImportStore store,
    ICurrentUser currentUser, ILogger<ImportModel> logger) : PageModel
{
    public Guid StudyId { get; private set; }
    public ArrImportPreview? Preview { get; private set; }
    public Guid? PreviewId { get; private set; }
    [BindProperty] public Guid Token { get; set; }
    [BindProperty] public bool Overwrite { get; set; }
    [BindProperty] public IFormFile? Upload { get; set; }

    [RequirePermission(Permissions.WorksheetImport)]
    public async Task<IActionResult> OnGetAsync(Guid studyId, CancellationToken ct)
    {
        try
        {
            await LoadAsync(studyId, ct);
            return Page();
        }
        catch (StudyOperationException) { return NotFound(); } // BUG-017: trang 404 tiếng Việt có bố cục
    }

    [RequirePermission(Permissions.WorksheetImport)]
    public async Task<IActionResult> OnPostPreviewAsync(Guid studyId, CancellationToken ct)
    {
        // BUG-015: Study không tồn tại hoặc không phải AR&R trả 404 (trước đây 200 kèm thông báo lỗi).
        // Study đã lưu trữ vẫn hiện thông báo trên trang như cũ.
        if (!await worksheet.ExistsAsync(studyId, ct)) return NotFound();
        var postedToken = Token;
        try
        {
            await LoadAsync(studyId, ct);
            if (!ModelState.IsValid || Upload is null || Upload.Length == 0)
                throw new StudyOperationException("Chọn tệp CSV hoặc XLSX hợp lệ để xem trước.");
            await using var stream = Upload.OpenReadStream();
            var data = files.Read(stream, Upload.Length, Upload.FileName);
            Preview = await worksheet.PreviewAsync(studyId, postedToken, data, ct);
            if (Preview.Issues.Count == 0) PreviewId = store.Add(new(studyId, Overwrite, data, Preview, currentUser.UserId!));
        }
        catch (StudyOperationException ex) { ModelState.AddModelError("", ex.Message); }
        return Page();
    }

    [RequirePermission(Permissions.WorksheetImport)]
    public async Task<IActionResult> OnPostConfirmAsync(Guid studyId, Guid previewId, CancellationToken ct)
    {
        // BUG-015: kiểm trước khi lấy bản xem trước (trước đây cũng 404 nhưng chỉ sau khi xử lý lỗi).
        if (!await worksheet.ExistsAsync(studyId, ct)) return NotFound();
        StudyId = studyId;
        PendingArrImport? pending = null;
        try
        {
            pending = store.Take(previewId, studyId, currentUser.UserId)
                ?? throw new StudyOperationException("Phiên xem trước không hợp lệ hoặc đã hết hạn. Hãy xem trước tệp lại.");
            await worksheet.ImportAsync(studyId, pending.Preview.Token, pending.Data, pending.Overwrite, ct);
            TempData["ArrSaved"] = "Đã xác nhận nhập dữ liệu từ tệp.";
            return RedirectToPage("./Worksheet", new { studyId });
        }
        catch (StudyOperationException ex) { ModelState.AddModelError("", ex.Message); }
        catch (WriteGateTimeoutException ex)
        {
            // ADR-003 §4.5.4: chưa ghi gì; giữ bản xem trước để người dùng xác nhận lại mà không phải tải tệp lên.
            ModelState.AddModelError("", ex.Message);
            Preview = pending!.Preview;
            Overwrite = pending.Overwrite;
            PreviewId = store.Add(pending);
        }
        catch (SqliteException ex)
        {
            logger.LogWarning(ex, "Không thể xác nhận nhập AR&R cho Study {StudyId}", studyId);
            ModelState.AddModelError("", "Không thể nhập dữ liệu. Hãy xem trước tệp lại.");
        }
        try { await LoadAsync(studyId, ct); }
        catch (StudyOperationException ex) { return NotFound(ex.Message); }
        return Page();
    }

    private async Task LoadAsync(Guid studyId, CancellationToken ct)
    {
        StudyId = studyId;
        var page = await worksheet.LoadAsync(studyId, 1, ct);
        if (page.Study.IsArchived) throw new StudyOperationException("Không thể nhập tệp cho nghiên cứu đã lưu trữ.");
        Token = page.Study.ConcurrencyToken;
        ModelState.Remove(nameof(Token));
    }
}
