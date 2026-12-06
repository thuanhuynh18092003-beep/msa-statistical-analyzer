using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Caching.Memory;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Services;

namespace MSA.Analyzer.Web.Pages.ARR;

public sealed record PendingArrImport(Guid StudyId, bool Overwrite, ArrFileData Data, ArrImportPreview Preview);

public sealed class ArrImportStore : IDisposable
{
    private readonly MemoryCache cache = new(new MemoryCacheOptions { SizeLimit = 100_000 });

    public Guid Add(PendingArrImport import)
    {
        var id = Guid.NewGuid();
        cache.Set(id, import, new MemoryCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10),
            Size = Math.Max(1, import.Data.Rows.Count)
        });
        return id;
    }

    public PendingArrImport? Take(Guid id, Guid studyId)
    {
        lock (cache)
        {
            if (!cache.TryGetValue<PendingArrImport>(id, out var import) || import?.StudyId != studyId) return null;
            cache.Remove(id);
            return import;
        }
    }

    public void Dispose() => cache.Dispose();
}

// SP-13: giới hạn yêu cầu có dư so với giới hạn tệp 5 MiB để báo lỗi tiếng Việt ngay trên trang (xem UploadLimits).
[RequestSizeLimit(MSA.Analyzer.Web.Hosting.UploadLimits.MaxRequestBytes)]
[RequestFormLimits(MultipartBodyLengthLimit = MSA.Analyzer.Web.Hosting.UploadLimits.MaxRequestBytes)]
public sealed class ImportModel(ArrWorksheetService worksheet, ArrFileService files, ArrImportStore store,
    ILogger<ImportModel> logger) : PageModel
{
    public Guid StudyId { get; private set; }
    public ArrImportPreview? Preview { get; private set; }
    public Guid? PreviewId { get; private set; }
    [BindProperty] public Guid Token { get; set; }
    [BindProperty] public bool Overwrite { get; set; }
    [BindProperty] public IFormFile? Upload { get; set; }

    public async Task<IActionResult> OnGetAsync(Guid studyId, CancellationToken ct)
    {
        try
        {
            await LoadAsync(studyId, ct);
            return Page();
        }
        catch (StudyOperationException ex) { return NotFound(ex.Message); }
    }

    public async Task<IActionResult> OnPostPreviewAsync(Guid studyId, CancellationToken ct)
    {
        var postedToken = Token;
        try
        {
            await LoadAsync(studyId, ct);
            if (!ModelState.IsValid || Upload is null || Upload.Length == 0)
                throw new StudyOperationException("Chọn tệp CSV hoặc XLSX hợp lệ để xem trước.");
            await using var stream = Upload.OpenReadStream();
            var data = files.Read(stream, Upload.Length, Upload.FileName);
            Preview = await worksheet.PreviewAsync(studyId, postedToken, data, ct);
            if (Preview.Issues.Count == 0) PreviewId = store.Add(new(studyId, Overwrite, data, Preview));
        }
        catch (StudyOperationException ex) { ModelState.AddModelError("", ex.Message); }
        return Page();
    }

    public async Task<IActionResult> OnPostConfirmAsync(Guid studyId, Guid previewId, CancellationToken ct)
    {
        StudyId = studyId;
        try
        {
            var pending = store.Take(previewId, studyId)
                ?? throw new StudyOperationException("Phiên xem trước không hợp lệ hoặc đã hết hạn. Hãy xem trước tệp lại.");
            await worksheet.ImportAsync(studyId, pending.Preview.Token, pending.Data, pending.Overwrite, ct);
            TempData["ArrSaved"] = "Đã xác nhận nhập dữ liệu từ tệp.";
            return RedirectToPage("./Worksheet", new { studyId });
        }
        catch (StudyOperationException ex) { ModelState.AddModelError("", ex.Message); }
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
