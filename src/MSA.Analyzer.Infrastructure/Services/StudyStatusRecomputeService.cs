using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Core.Auditing;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Auditing;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Entities;

namespace MSA.Analyzer.Infrastructure.Services;

/// <summary>Kết quả của một Study trong lệnh <c>recompute-study-status</c>.</summary>
public enum StudyStatusRecomputeKind
{
    /// <summary>Được tính lại: <c>AnalysisOutdated</c> → false, <c>Status</c> theo dữ liệu đã lưu.</summary>
    Change,
    /// <summary>Khớp điều kiện nhưng đã lưu trữ: chỉ đếm, không sửa.</summary>
    SkippedArchived,
    /// <summary><c>Status</c> là <c>Analyzed</c>/<c>Reported</c> mà không có run cùng loại: không sửa, cần kiểm tra tay.</summary>
    Anomaly
}

public sealed record StudyStatusRecomputeItem(Guid StudyId, string Code, StudyType Type, StudyStatus OldStatus, StudyStatus NewStatus,
    bool OldOutdated, bool NewOutdated, StudyStatusRecomputeKind Kind);

public sealed record StudyStatusRecomputeResult(IReadOnlyList<StudyStatusRecomputeItem> Items)
{
    public int Changed => Items.Count(x => x.Kind == StudyStatusRecomputeKind.Change);
    public int SkippedArchived => Items.Count(x => x.Kind == StudyStatusRecomputeKind.SkippedArchived);
    public int Anomalies => Items.Count(x => x.Kind == StudyStatusRecomputeKind.Anomaly);
}

/// <summary>
/// TASK-039 mục 2 (R2-3..R2-6, <c>TASK-039-quan-sat-con-mo.md</c> §2): tính lại trạng thái Study cũ có <c>AnalysisOutdated = 1</c> mà chưa có
/// run cùng loại (dữ liệu trước DEV-FIX-027A/BUG-011). Dùng đúng quy tắc <see cref="StudyWorkflow.MarkInputsChangedAsync"/>.
/// Không đổi <c>ConcurrencyToken</c>, token phân tích, <c>DatasetVersion</c>, <c>UpdatedAtUtc</c>, <c>UpdatedByUserId</c>; không chạm run, dữ liệu đo, báo cáo.
/// </summary>
/// <param name="audit">Người thực hiện; <c>null</c>: <see cref="AuditTrail.Unattended"/> (hệ thống: <c>UserName = system</c>, <c>UserId</c>/<c>ClientIp</c> null).</param>
public sealed class StudyStatusRecomputeService(AnalyzerDbContext db, AuditTrail? audit = null)
{
    public const string ToolName = "recompute-study-status";
    private readonly AuditTrail audit = audit ?? AuditTrail.Unattended;

    /// <summary>R2-3: <c>AnalysisOutdated = 1</c> và không có run cùng loại (kể cả Study đã lưu trữ, để đếm "bỏ qua").</summary>
    private IQueryable<AnalysisStudy> Candidates(IQueryable<AnalysisStudy> studies) => studies
        .Where(s => s.AnalysisOutdated &&
            ((s.Type == StudyType.Grr && !db.GrrAnalysisRuns.Any(r => r.StudyId == s.Id)) ||
             (s.Type == StudyType.Arr && !db.ArrAnalysisRuns.Any(r => r.StudyId == s.Id))))
        .OrderBy(s => s.Code).ThenBy(s => s.Id);

    /// <summary>Xem trước: chỉ đọc, không ghi gì.</summary>
    public async Task<StudyStatusRecomputeResult> PreviewAsync(CancellationToken ct = default)
    {
        var items = new List<StudyStatusRecomputeItem>();
        foreach (var study in await Candidates(db.AnalysisStudies.AsNoTracking()).ToListAsync(ct))
            items.Add(await PlanAsync(study, ct));
        return new(items);
    }

    /// <summary>
    /// R2-6: một giao dịch ghi cho toàn bộ (qua cổng ghi). Đọc lại điều kiện R2-3 <b>trong</b> giao dịch, nên dòng vừa đổi bởi người khác
    /// không bị sửa nhầm. Mỗi Study đổi có đúng một sự kiện <see cref="AuditActions.StudyStatusRecompute"/> trong cùng giao dịch.
    /// </summary>
    public async Task<StudyStatusRecomputeResult> ApplyAsync(CancellationToken ct = default)
    {
        db.ChangeTracker.Clear();
        await using var transaction = await db.BeginWriteTransactionAsync(ct);
        var items = new List<StudyStatusRecomputeItem>();
        foreach (var study in await Candidates(db.AnalysisStudies.AsTracking()).ToListAsync(ct))
        {
            var item = await PlanAsync(study, ct);
            items.Add(item);
            if (item.Kind != StudyStatusRecomputeKind.Change) continue;
            study.Status = item.NewStatus;
            study.AnalysisOutdated = item.NewOutdated;
            audit.Add(db, AuditActions.StudyStatusRecompute, study.Id, datasetVersion: study.DatasetVersion, details: new
            {
                oldStatus = item.OldStatus.ToString(), newStatus = item.NewStatus.ToString(), oldOutdated = item.OldOutdated,
                newOutdated = item.NewOutdated, tool = ToolName
            });
        }
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new(items);
    }

    /// <summary>R2-4: Draft/DataReady → tính lại theo dữ liệu đã lưu; Analyzed/Reported không run → bất thường; lưu trữ → bỏ qua.</summary>
    private async Task<StudyStatusRecomputeItem> PlanAsync(AnalysisStudy study, CancellationToken ct)
    {
        if (study.IsArchived)
            return new(study.Id, study.Code, study.Type, study.Status, study.Status, study.AnalysisOutdated, study.AnalysisOutdated,
                StudyStatusRecomputeKind.SkippedArchived);
        if (study.Status is not (StudyStatus.Draft or StudyStatus.DataReady))
            return new(study.Id, study.Code, study.Type, study.Status, study.Status, study.AnalysisOutdated, study.AnalysisOutdated,
                StudyStatusRecomputeKind.Anomaly);
        var (status, outdated) = await StudyWorkflow.InputsChangedStateAsync(db, study, ct);
        return new(study.Id, study.Code, study.Type, study.Status, status, study.AnalysisOutdated, outdated, StudyStatusRecomputeKind.Change);
    }
}
