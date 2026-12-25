using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Core.Auditing;
using MSA.Analyzer.Infrastructure.Auditing;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Entities;

namespace MSA.Analyzer.Infrastructure.Services;

public sealed record ArrAssessmentCell(int PartId, int AppraiserId, int Trial)
{
    public string FormKey => $"assessment.{PartId}.{AppraiserId}.{Trial}";
}

public sealed record ArrWorksheet(AnalysisStudy Study, int PageNumber, int PageCount,
    int FirstPart, int LastPart, IReadOnlyDictionary<string, bool> Values)
{
    public static string ReferenceKey(int partId) => $"reference.{partId}";

    public IEnumerable<ArrAssessmentCell> Cells(int partId) =>
        from appraiser in Enumerable.Range(1, Study.Configuration.NumberOfAppraisers)
        from trial in Enumerable.Range(1, Study.Configuration.NumberOfTrials)
        select new ArrAssessmentCell(partId, appraiser, trial);
}

/// <param name="audit">TASK-035: người thực hiện và nhật ký kiểm toán (DI). <c>null</c>: <see cref="AuditTrail.Unattended"/>.</param>
public sealed partial class ArrWorksheetService(AnalyzerDbContext db, AuditTrail? audit = null)
{
    /// <summary>
    /// BUG-015: Study có tồn tại và thuộc loại AR&amp;R hay không (kể cả đã lưu trữ). Dùng để trả 404 cho handler POST,
    /// tách khỏi các lỗi nghiệp vụ khác (trang không còn tồn tại, xung đột phiên bản…).
    /// </summary>
    public Task<bool> ExistsAsync(Guid studyId, CancellationToken ct) =>
        db.AnalysisStudies.AsNoTracking().AnyAsync(x => x.Id == studyId && x.Type == StudyType.Arr, ct);

    public async Task<ArrWorksheet> LoadAsync(Guid studyId, int pageNumber, CancellationToken ct)
    {
        var study = await FindStudyAsync(studyId, ct);
        var page = CreatePage(study, pageNumber);
        var assessments = await Assessments(page).AsNoTracking().ToListAsync(ct);
        var references = await References(page).AsNoTracking().ToListAsync(ct);
        var values = assessments.ToDictionary(
            x => new ArrAssessmentCell(x.PartId, x.AppraiserId, x.Trial).FormKey, x => x.IsAccepted);
        foreach (var reference in references)
            values.Add(ArrWorksheet.ReferenceKey(reference.PartId), reference.IsAccepted);
        return page with { Values = values };
    }

    public async Task SaveAsync(Guid studyId, int pageNumber, Guid token,
        IReadOnlyDictionary<string, string[]> fields, CancellationToken ct)
    {
        // Reserve the SQLite writer before checking the token and reading the saved page.
        await using var transaction = await db.BeginWriteTransactionAsync(ct);
        var study = await FindStudyAsync(studyId, ct, tracked: true);
        if (study.IsArchived)
            throw new StudyOperationException("Không thể lưu bảng dữ liệu của nghiên cứu đã lưu trữ.");
        if (study.ConcurrencyToken != token)
            throw new StudyOperationException("Nghiên cứu đã thay đổi. Hãy tải lại bảng trước khi lưu.");

        var page = CreatePage(study, pageNumber);
        var parts = Enumerable.Range(page.FirstPart, page.LastPart - page.FirstPart + 1).ToArray();
        var cells = parts.SelectMany(page.Cells).ToArray();
        var keys = parts.Select(ArrWorksheet.ReferenceKey).Concat(cells.Select(x => x.FormKey));
        var values = ParseFields(keys, fields);

        var assessments = await Assessments(page).ToDictionaryAsync(x => (x.PartId, x.AppraiserId, x.Trial), ct);
        var references = await References(page).ToDictionaryAsync(x => x.PartId, ct);
        foreach (var cell in cells)
        {
            var value = values[cell.FormKey];
            if (assessments.TryGetValue((cell.PartId, cell.AppraiserId, cell.Trial), out var saved))
            {
                if (value.HasValue) saved.IsAccepted = value.Value;
                else db.ArrAssessments.Remove(saved);
            }
            else if (value.HasValue)
            {
                db.ArrAssessments.Add(new ArrAssessment { StudyId = studyId, PartId = cell.PartId,
                    AppraiserId = cell.AppraiserId, Trial = cell.Trial, IsAccepted = value.Value });
            }
        }
        foreach (var part in parts)
        {
            var value = values[ArrWorksheet.ReferenceKey(part)];
            if (references.TryGetValue(part, out var saved))
            {
                if (value.HasValue) saved.IsAccepted = value.Value;
                else db.ArrReferences.Remove(saved);
            }
            else if (value.HasValue)
            {
                db.ArrReferences.Add(new ArrReference { StudyId = studyId, PartId = part, IsAccepted = value.Value });
            }
        }
        await CommitChangesAsync(study, AuditActions.WorksheetSave, changed => new { kind = "ARR", page = pageNumber, changedCells = changed }, ct);
        await transaction.CommitAsync(ct);
    }

    private readonly AuditTrail audit = audit ?? AuditTrail.Unattended;

    /// <summary>
    /// Ghi các thay đổi đang theo dõi (trong giao dịch ghi của nơi gọi) và đúng một sự kiện kiểm toán <paramref name="auditAction"/>
    /// (TASK-035). Không có ô nào đổi thì Study giữ nguyên (không tăng phiên bản/đổi token), chỉ ghi sự kiện với số ô đổi = 0.
    /// Trả true nếu dữ liệu đã đổi.
    /// </summary>
    private async Task<bool> CommitChangesAsync(AnalysisStudy study, string auditAction, Func<int, object> details, CancellationToken ct)
    {
        if (!db.ChangeTracker.HasChanges())
        {
            audit.Add(db, auditAction, study.Id, datasetVersion: study.DatasetVersion, details: details(0));
            await db.SaveChangesAsync(ct);
            return false;
        }
        var changed = db.ChangeTracker.Entries().Count(e => e.Entity is ArrAssessment or ArrReference &&
            e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted);
        study.DatasetVersion++;
        // TASK-039: đánh giá/chuẩn đổi = dữ liệu phân tích đổi: đổi cả ConcurrencyToken và token phân tích.
        StudyTokens.RenewAnalysisData(study);
        study.UpdatedAtUtc = DateTime.UtcNow;
        study.UpdatedByUserId = audit.UserId;
        audit.Add(db, auditAction, study.Id, datasetVersion: study.DatasetVersion, details: details(changed));
        try
        {
            await db.SaveChangesAsync(ct);
            // BUG-011: tính lại trạng thái từ dữ liệu vừa ghi (cùng giao dịch, chưa commit).
            await StudyWorkflow.MarkInputsChangedAsync(db, study, ct);
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            throw new StudyOperationException("Không thể lưu đánh giá và chuẩn tham chiếu. Dữ liệu đã lưu được giữ nguyên.");
        }
    }

    private async Task<AnalysisStudy> FindStudyAsync(Guid id, CancellationToken ct, bool tracked = false)
    {
        var studies = tracked ? db.AnalysisStudies.AsTracking() : db.AnalysisStudies.AsNoTracking();
        return await studies.Include(x => x.Configuration).SingleOrDefaultAsync(x => x.Id == id && x.Type == StudyType.Arr, ct)
            ?? throw new StudyOperationException("Không tìm thấy nghiên cứu AR&R.");
    }

    private static ArrWorksheet CreatePage(AnalysisStudy study, int pageNumber)
    {
        var config = study.Configuration;
        if (config.NumberOfParts is < 1 or > 500 || config.NumberOfAppraisers is < 1 or > 100 ||
            config.NumberOfTrials is < 1 or > 20)
            throw new StudyOperationException("Cấu hình số mẫu, người đánh giá hoặc lần thử không hợp lệ.");

        // Keep each request bounded, including studies with the largest supported configuration.
        var partsPerPage = Math.Max(1, 500 / (config.NumberOfAppraisers * config.NumberOfTrials + 1));
        var pageCount = (config.NumberOfParts + partsPerPage - 1) / partsPerPage;
        if (pageNumber < 1 || pageNumber > pageCount)
            throw new StudyOperationException("Không tìm thấy trang bảng dữ liệu AR&R.");
        return new(study, pageNumber, pageCount, (pageNumber - 1) * partsPerPage + 1,
            Math.Min(pageNumber * partsPerPage, config.NumberOfParts), new Dictionary<string, bool>());
    }

    private IQueryable<ArrAssessment> Assessments(ArrWorksheet page) => db.ArrAssessments.Where(x =>
        x.StudyId == page.Study.Id && x.PartId >= page.FirstPart && x.PartId <= page.LastPart);

    private IQueryable<ArrReference> References(ArrWorksheet page) => db.ArrReferences.Where(x =>
        x.StudyId == page.Study.Id && x.PartId >= page.FirstPart && x.PartId <= page.LastPart);

    private static Dictionary<string, bool?> ParseFields(IEnumerable<string> keys,
        IReadOnlyDictionary<string, string[]> fields)
    {
        var values = new Dictionary<string, bool?>();
        foreach (var key in keys)
        {
            if (!fields.TryGetValue(key, out var input) || input.Length != 1)
                throw new StudyOperationException("Biểu mẫu thiếu khóa hoặc có khóa bị trùng.");
            values.Add(key, input[0] switch
            {
                "" => null,
                "OK" => true,
                "NG" => false,
                _ => throw new StudyOperationException("Giá trị đánh giá và chuẩn phải là Chưa nhập, OK hoặc NG.")
            });
        }
        if (values.Count != fields.Count)
            throw new StudyOperationException("Biểu mẫu chứa khóa ngoài cấu hình trang.");
        return values;
    }
}
