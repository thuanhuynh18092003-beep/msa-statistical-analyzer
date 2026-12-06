using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Core.ARR;
using MSA.Analyzer.Core.Interfaces;
using MSA.Analyzer.Core.Models;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Entities;

namespace MSA.Analyzer.Infrastructure.Services;

public sealed record ArrAnalysisView(ArrAnalysisRun Run, bool IsHistorical, AttributeResult Result);

public sealed class ArrAnalysisService(AnalyzerDbContext db, ArrWorksheetService worksheet,
    IAttributeAgreementCalculator calculator)
{
    public async Task<Guid> AnalyzeAsync(Guid id, Guid token, int version, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var study = await db.AnalysisStudies.AsTracking().SingleOrDefaultAsync(x => x.Id == id && x.Type == StudyType.Arr, ct)
            ?? throw new StudyOperationException("Không tìm thấy nghiên cứu AR&R.");
        if (study.IsArchived) throw new StudyOperationException("Nghiên cứu đã lưu trữ.");
        if (study.ConcurrencyToken != token || study.DatasetVersion != version)
            throw new StudyOperationException("Dữ liệu hoặc cấu hình đã thay đổi. Hãy tải lại bảng.");
        if (!(await worksheet.GetSummaryAsync(id, ct)).IsReady)
            throw new StudyOperationException("Cần lưu đủ đánh giá và chuẩn hợp lệ trước khi phân tích.");
        var existing = await db.ArrAnalysisRuns.AsNoTracking().Where(x => x.StudyId == id &&
            x.SnapshotToken == token && x.AlgorithmVersion == AttributeResult.AlgorithmVersion)
            .Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct);
        if (existing.HasValue)
        {
            // Run cùng snapshot đã có: dữ liệu hiện hành đã được phân tích (BUG-011).
            StudyWorkflow.MarkAnalyzed(study);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return existing.Value;
        }

        var input = await db.ArrAssessments.AsNoTracking().Where(x => x.StudyId == id)
            .Join(db.ArrReferences.AsNoTracking(), a => new { a.StudyId, a.PartId }, r => new { r.StudyId, r.PartId },
                (a, r) => new { a.PartId, a.AppraiserId, a.Trial, a.IsAccepted, Standard = r.IsAccepted })
            .Select(x => new AttributeAssessment(x.PartId.ToString(CultureInfo.InvariantCulture),
                x.AppraiserId.ToString(CultureInfo.InvariantCulture), x.Trial, x.IsAccepted, x.Standard)).ToArrayAsync(ct);
        var result = calculator.Calculate(input);
        ct.ThrowIfCancellationRequested();
        var run = new ArrAnalysisRun
        {
            Id = Guid.NewGuid(), StudyId = id, SnapshotToken = token, DatasetVersion = version,
            ExecutedAtUtc = DateTime.UtcNow, AlgorithmVersion = AttributeResult.AlgorithmVersion,
            Payload = JsonSerializer.Serialize(result)
        };
        db.ArrAnalysisRuns.Add(run);
        StudyWorkflow.MarkAnalyzed(study);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return run.Id;
    }

    public Task<Guid?> LatestIdAsync(Guid studyId, CancellationToken ct) =>
        db.ArrAnalysisRuns.AsNoTracking().Where(x => x.StudyId == studyId)
            .OrderByDescending(x => x.ExecutedAtUtc).ThenByDescending(x => x.Id)
            .Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct);

    public async Task<ArrAnalysisView?> GetAsync(Guid studyId, Guid resultId, CancellationToken ct)
    {
        var token = await db.AnalysisStudies.AsNoTracking().Where(x => x.Id == studyId && x.Type == StudyType.Arr)
            .Select(x => (Guid?)x.ConcurrencyToken).SingleOrDefaultAsync(ct);
        if (token is null) return null;
        var run = await db.ArrAnalysisRuns.AsNoTracking()
            .SingleOrDefaultAsync(x => x.StudyId == studyId && x.Id == resultId, ct);
        return run is null ? null : new(run, run.SnapshotToken != token,
            JsonSerializer.Deserialize<AttributeResult>(run.Payload)!);
    }
}
