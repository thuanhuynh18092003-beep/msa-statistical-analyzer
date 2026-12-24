using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Core.Auditing;
using MSA.Analyzer.Infrastructure.Entities;

namespace MSA.Analyzer.Infrastructure.Services;

public readonly record struct ArrFileKey(int PartId, int AppraiserId = 0, int Trial = 0)
{
    public bool IsReference => AppraiserId == 0;
}

public sealed record ArrFileRow(int Line, ArrFileKey Key, bool? Decision);
public sealed record ArrFileIssue(int Line, string Message);
public sealed record ArrFileData(IReadOnlyList<ArrFileRow> Rows, IReadOnlyList<ArrFileIssue> Issues);
public sealed record ArrImportChange(ArrFileRow Row, bool? SavedDecision);
public sealed record ArrImportPreview(Guid Token, int Added, int Unchanged, int Conflicts, int Skipped,
    IReadOnlyList<ArrFileIssue> Issues, IReadOnlyList<ArrImportChange> Changes);
public sealed record ArrDatasetSummary(int Assessments, int RequiredAssessments, int References,
    int RequiredReferences, int InvalidAssessments, int InvalidReferences)
{
    public int MissingAssessments => RequiredAssessments - Assessments + InvalidAssessments;
    public int MissingReferences => RequiredReferences - References + InvalidReferences;
    public bool IsReady => InvalidAssessments == 0 && InvalidReferences == 0 && MissingAssessments == 0 && MissingReferences == 0;
}

public sealed partial class ArrWorksheetService
{
    public async Task<ArrDatasetSummary> GetSummaryAsync(Guid studyId, CancellationToken ct)
    {
        var study = await FindStudyAsync(studyId, ct);
        var c = study.Configuration;
        CreatePage(study, 1);
        var assessments = await db.ArrAssessments.CountAsync(x => x.StudyId == studyId, ct);
        var references = await db.ArrReferences.CountAsync(x => x.StudyId == studyId, ct);
        // SQLite's bool conversion would conceal stored integers other than 0 and 1.
        var invalidAssessments = await db.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS Value FROM ArrAssessments WHERE StudyId = {studyId} AND
                (typeof(PartId) <> 'integer' OR typeof(AppraiserId) <> 'integer' OR typeof(Trial) <> 'integer' OR
                 PartId NOT BETWEEN 1 AND {c.NumberOfParts} OR AppraiserId NOT BETWEEN 1 AND {c.NumberOfAppraisers} OR
                 Trial NOT BETWEEN 1 AND {c.NumberOfTrials} OR IsAccepted NOT IN (0, 1))
            """).SingleAsync(ct);
        var invalidReferences = await db.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS Value FROM ArrReferences WHERE StudyId = {studyId} AND
                (typeof(PartId) <> 'integer' OR PartId NOT BETWEEN 1 AND {c.NumberOfParts} OR IsAccepted NOT IN (0, 1))
            """).SingleAsync(ct);
        return new(assessments, c.NumberOfParts * c.NumberOfAppraisers * c.NumberOfTrials,
            references, c.NumberOfParts, invalidAssessments, invalidReferences);
    }

    public async Task<ArrImportPreview> PreviewAsync(Guid studyId, Guid token, ArrFileData file, CancellationToken ct)
    {
        var study = await FindStudyAsync(studyId, ct);
        EnsureImportable(study, token);
        var issues = ValidateFile(study, file);
        var existing = await ReadImportKeysAsync(studyId, file.Rows, ct);
        // Guard against a concurrent writer between the snapshot check and the key queries.
        EnsureImportable(await FindStudyAsync(studyId, ct), token);
        var added = 0;
        var unchanged = 0;
        var conflicts = 0;
        var skipped = 0;
        var changes = new List<ArrImportChange>();
        var invalidLines = issues.Select(x => x.Line).ToHashSet();
        foreach (var row in file.Rows)
        {
            if (invalidLines.Contains(row.Line)) continue;
            if (!row.Decision.HasValue) skipped++;
            else if (!existing.TryGetValue(row.Key, out var value))
            {
                added++;
                changes.Add(new(row, null));
            }
            else if (value == row.Decision.Value) unchanged++;
            else
            {
                conflicts++;
                changes.Add(new(row, value));
            }
        }
        return new(token, added, unchanged, conflicts, skipped, issues, changes);
    }

    public async Task ImportAsync(Guid studyId, Guid token, ArrFileData file, bool overwrite, CancellationToken ct)
    {
        await using var transaction = await db.BeginWriteTransactionAsync(ct);
        var study = await FindStudyAsync(studyId, ct, tracked: true);
        EnsureImportable(study, token);
        if (ValidateFile(study, file).Count != 0)
            throw new StudyOperationException("Tệp có lỗi. Hãy sửa tệp và xem trước lại.");

        var existing = await ReadImportKeysAsync(studyId, file.Rows, ct);
        foreach (var row in file.Rows)
        {
            if (row.Decision is not bool decision) continue;
            var key = row.Key;
            var found = existing.TryGetValue(key, out var saved);
            if (found && (!overwrite || saved == decision)) continue;
            if (key.IsReference)
            {
                var entity = new ArrReference { StudyId = studyId, PartId = key.PartId, IsAccepted = decision };
                if (found) db.ArrReferences.Update(entity);
                else db.ArrReferences.Add(entity);
            }
            else
            {
                var entity = new ArrAssessment { StudyId = studyId, PartId = key.PartId,
                    AppraiserId = key.AppraiserId, Trial = key.Trial, IsAccepted = decision };
                if (found) db.ArrAssessments.Update(entity);
                else db.ArrAssessments.Add(entity);
            }
        }
        var imported = file.Rows.Count(x => x.Decision.HasValue);
        await CommitChangesAsync(study, AuditActions.WorksheetImportConfirm,
            changed => new { kind = "ARR", importedRows = imported, overwrite, changedCells = changed }, ct);
        await transaction.CommitAsync(ct);
    }

    public async IAsyncEnumerable<ArrFileRow> ExportAsync(Guid studyId,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        // A deferred transaction supplies a consistent read snapshot for both tables without taking the writer lock.
        var connection = (Microsoft.Data.Sqlite.SqliteConnection)db.Database.GetDbConnection();
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            await using var transaction = connection.BeginTransaction(deferred: true);
            // DEV-FIX-031A (WG-D6): giải phóng wrapper của EF (không sở hữu giao dịch) để trả lại lượt mở kết nối mà UseTransaction
            // đã lấy; trước đây wrapper không được dispose nên kết nối còn mở tới khi DbContext bị dispose cuối request.
            await using (await db.Database.UseTransactionAsync(transaction, ct))
            {
                await FindStudyAsync(studyId, ct);
                await foreach (var row in db.ArrReferences.AsNoTracking().Where(x => x.StudyId == studyId)
                    .OrderBy(x => x.PartId).AsAsyncEnumerable().WithCancellation(ct))
                    yield return new(0, new(row.PartId), row.IsAccepted);
                await foreach (var row in db.ArrAssessments.AsNoTracking().Where(x => x.StudyId == studyId)
                    .OrderBy(x => x.PartId).ThenBy(x => x.AppraiserId).ThenBy(x => x.Trial).AsAsyncEnumerable().WithCancellation(ct))
                    yield return new(0, new(row.PartId, row.AppraiserId, row.Trial), row.IsAccepted);
            }
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    private static void EnsureImportable(AnalysisStudy study, Guid token)
    {
        if (study.IsArchived) throw new StudyOperationException("Không thể nhập tệp cho nghiên cứu đã lưu trữ.");
        if (study.ConcurrencyToken != token)
            throw new StudyOperationException("Dữ liệu hoặc cấu hình đã thay đổi. Hãy xem trước tệp lại.");
        CreatePage(study, 1);
    }

    private static List<ArrFileIssue> ValidateFile(AnalysisStudy study, ArrFileData file)
    {
        var c = study.Configuration;
        var issues = file.Issues.ToList();
        var seen = new HashSet<ArrFileKey>();
        foreach (var row in file.Rows)
        {
            var key = row.Key;
            if (key.PartId < 1 || key.PartId > c.NumberOfParts || (!key.IsReference &&
                (key.AppraiserId < 1 || key.AppraiserId > c.NumberOfAppraisers || key.Trial < 1 || key.Trial > c.NumberOfTrials)))
                issues.Add(new(row.Line, "Khóa ngoài cấu hình nghiên cứu."));
            if (!seen.Add(key)) issues.Add(new(row.Line, "Khóa bị trùng trong tệp."));
        }
        return issues;
    }

    private async Task<Dictionary<ArrFileKey, bool>> ReadImportKeysAsync(Guid studyId,
        IReadOnlyList<ArrFileRow> rows, CancellationToken ct)
    {
        var keys = rows.Where(x => x.Decision.HasValue).Select(x => x.Key).ToHashSet();
        var existing = new Dictionary<ArrFileKey, bool>();
        var referenceParts = keys.Where(x => x.IsReference).Select(x => x.PartId).ToArray();
        if (referenceParts.Length > 0)
        {
            var references = await db.ArrReferences.AsNoTracking()
                .Where(x => x.StudyId == studyId && referenceParts.Contains(x.PartId)).ToListAsync(ct);
            foreach (var row in references) existing.Add(new(row.PartId), row.IsAccepted);
        }
        foreach (var part in keys.Where(x => !x.IsReference).GroupBy(x => x.PartId))
        {
            var appraisers = part.Select(x => x.AppraiserId).Distinct().ToArray();
            var trials = part.Select(x => x.Trial).Distinct().ToArray();
            var assessments = await db.ArrAssessments.AsNoTracking().Where(x => x.StudyId == studyId &&
                x.PartId == part.Key && appraisers.Contains(x.AppraiserId) && trials.Contains(x.Trial)).ToListAsync(ct);
            foreach (var row in assessments)
            {
                var key = new ArrFileKey(row.PartId, row.AppraiserId, row.Trial);
                if (keys.Contains(key)) existing.Add(key, row.IsAccepted);
            }
        }
        return existing;
    }
}
