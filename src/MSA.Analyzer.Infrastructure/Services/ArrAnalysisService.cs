using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Core.ARR;
using MSA.Analyzer.Core.Interfaces;
using MSA.Analyzer.Core.Models;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Auditing;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Entities;

namespace MSA.Analyzer.Infrastructure.Services;

public sealed record ArrAnalysisView(ArrAnalysisRun Run, bool IsHistorical, AttributeResult Result);

/// <param name="limiter">Bộ giới hạn phân tích đồng thời (singleton qua DI). <c>null</c>: không giới hạn (dùng khi tạo trực tiếp).</param>
/// <param name="audit">TASK-035: người thực hiện và nhật ký kiểm toán (DI). <c>null</c>: <see cref="AuditTrail.Unattended"/>.</param>
public sealed class ArrAnalysisService(AnalyzerDbContext db, ArrWorksheetService worksheet,
    IAttributeAgreementCalculator calculator, AnalysisConcurrencyLimiter? limiter = null, AuditTrail? audit = null)
{
    private const string NotFoundMessage = "Không tìm thấy nghiên cứu AR&R.";
    private readonly AuditTrail audit = audit ?? AuditTrail.Unattended;

    /// <summary>
    /// ADR-003 §4.1 (TASK-031): phân tích ba pha như <see cref="GrrWorksheetService.AnalyzeAsync"/>. Bootstrap AR&amp;R
    /// (tới vài giây với 1.000.000 đánh giá) chạy ngoài mọi giao dịch nên không chặn thao tác ghi của người khác.
    /// <paramref name="worksheet"/> phải dùng cùng <see cref="AnalyzerDbContext"/> (DI theo scope) để đọc trong cùng snapshot.
    /// </summary>
    public async Task<Guid> AnalyzeAsync(Guid id, Guid token, int version, CancellationToken ct)
    {
        var (input, existing) = await AnalysisTransactions.ReadSnapshotAsync(db, async () =>
        {
            var study = await db.AnalysisStudies.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.Type == StudyType.Arr, ct)
                ?? throw new StudyOperationException(NotFoundMessage);
            if (study.IsArchived) throw new StudyOperationException("Nghiên cứu đã lưu trữ.");
            if (study.ConcurrencyToken != token || study.DatasetVersion != version)
                throw new StudyOperationException(AnalysisTransactions.ChangedMessage);
            if (!(await worksheet.GetSummaryAsync(id, ct)).IsReady)
                throw new StudyOperationException("Cần lưu đủ đánh giá và chuẩn hợp lệ trước khi phân tích.");
            if (await FindRunAsync(id, token, ct) is Guid found) return ((AttributeAssessment[]?)null, (Guid?)found);
            var rows = await db.ArrAssessments.AsNoTracking().Where(x => x.StudyId == id)
                .Join(db.ArrReferences.AsNoTracking(), a => new { a.StudyId, a.PartId }, r => new { r.StudyId, r.PartId },
                    (a, r) => new { a.PartId, a.AppraiserId, a.Trial, a.IsAccepted, Standard = r.IsAccepted })
                .Select(x => new AttributeAssessment(x.PartId.ToString(CultureInfo.InvariantCulture),
                    x.AppraiserId.ToString(CultureInfo.InvariantCulture), x.Trial, x.IsAccepted, x.Standard)).ToArrayAsync(ct);
            return (rows, (Guid?)null);
        }, ct);

        string? payload = null;
        if (input is not null)
            payload = limiter is null ? Compute(input) : await limiter.RunAsync(() => Compute(input), ct);
        ct.ThrowIfCancellationRequested();

        return await AnalysisTransactions.WriteRunAsync(db, audit, id, StudyType.Arr, NotFoundMessage, token, version,
            AttributeResult.AlgorithmVersion,
            () => FindRunAsync(id, token, ct),
            payload is null ? null : () =>
            {
                var run = new ArrAnalysisRun
                {
                    Id = Guid.NewGuid(), StudyId = id, SnapshotToken = token, DatasetVersion = version,
                    ExecutedAtUtc = DateTime.UtcNow, AlgorithmVersion = AttributeResult.AlgorithmVersion, Payload = payload,
                    ExecutedByUserId = audit.UserId
                };
                db.ArrAnalysisRuns.Add(run);
                return run.Id;
            }, ct);
    }

    /// <summary>Pha 2: chỉ dùng dữ liệu đã đọc, không truy cập CSDL.</summary>
    private string Compute(AttributeAssessment[] input) => JsonSerializer.Serialize(calculator.Calculate(input));

    private Task<Guid?> FindRunAsync(Guid id, Guid token, CancellationToken ct) =>
        db.ArrAnalysisRuns.AsNoTracking().Where(x => x.StudyId == id &&
            x.SnapshotToken == token && x.AlgorithmVersion == AttributeResult.AlgorithmVersion)
            .Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct);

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
