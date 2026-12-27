using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Core.Qr;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Entities;
using MSA.Analyzer.Infrastructure.Services;

namespace MSA.Analyzer.Infrastructure.Qr;

/// <summary>[SPEC] §6: kết luận về tem trên trang tra cứu, theo thứ tự ưu tiên (giá trị nhỏ hơn được nêu trước).</summary>
public enum LabelLookupState
{
    Revoked,
    Superseded,
    StudyArchived,
    Historical,
    /// <summary>Dữ liệu run hoặc bản chụp nội dung không đọc được (sửa bằng công cụ ngoài): không kết luận "Hợp lệ".</summary>
    Unreadable,
    Valid
}

/// <summary>Chỉ số GR&amp;R của run (giá trị thô từ payload, không tính lại).</summary>
public sealed record LabelLookupFigures(
    string? Classification, string? ClassificationRule, double? GrrRatio, int? NdcInteger, double? NdcRaw, double? ToleranceRatio, string? Model,
    decimal? Lsl, decimal? Usl, string? Unit, int Parts, int Operators, int Trials, string? SpecificationVersion, IReadOnlyList<string> Warnings);

/// <summary>Một tem cùng run, kèm mã tem để liên kết.</summary>
public sealed record LabelLookupEntry(QrLabelSummary Label, string LookupCode);

/// <summary>Dữ liệu trang tra cứu tem ([SPEC] §6; QR-PASS-CRITERIA §7.2). Không có giá trị đo, không có mã QR.</summary>
public sealed record LabelLookupView(
    QrLabelSummary Label,
    IReadOnlyList<LabelLookupState> States,
    DateTime? RevokedAtUtc, string? RevocationReason,
    LabelLookupEntry? Successor,
    Guid StudyId, string StudyCode, StudyType StudyType,
    Guid RunId, int DatasetVersion, DateTime ExecutedAtUtc, string AlgorithmVersion, string? ExecutedByUserId,
    string? ApprovedByUserId, DateTime? ApprovedAtUtc, string? ConditionalReason,
    string CriteriaVersion, string ConfigFingerprint, IReadOnlyList<string> RuleCodes,
    GrrLabelContent? Content, LabelLookupFigures? Figures,
    IReadOnlyList<LabelLookupEntry> RunLabels)
{
    /// <summary>Kết luận chính (đứng đầu danh sách).</summary>
    public LabelLookupState State => States[0];
}

/// <summary>
/// TASK-046 (SPEC-QR-PRINT v1.1 §6, AC-QR-16, 32): tra cứu tem theo mã. <b>Chỉ đọc</b>: một giao dịch đọc, không ghi gì kể cả kiểm toán. Không gọi hàm
/// quyết định: trang nêu kết luận đã phê duyệt và trạng thái hiện tại, không đánh giá lại theo cấu hình hiện hành ([CRIT] E24).
/// </summary>
public sealed class LabelLookupService(AnalyzerDbContext db)
{
    /// <returns>Null khi mã sai mẫu hoặc không có tem (nơi gọi trả cùng một trang 404).</returns>
    public async Task<LabelLookupView?> FindAsync(string? input, CancellationToken ct) =>
        QrLabelCode.TryNormalize(input, out var code) ? await AnalysisTransactions.ReadSnapshotAsync(db, () => ReadAsync(code, ct), ct) : null;

    private sealed record RunRow(Guid SnapshotToken, int DatasetVersion, DateTime ExecutedAtUtc, string AlgorithmVersion, string? ExecutedByUserId, string Payload);

    private async Task<LabelLookupView?> ReadAsync(string code, CancellationToken ct)
    {
        var label = await db.Labels.AsNoTracking().SingleOrDefaultAsync(x => x.LookupCode == code, ct);
        if (label is null) return null;
        var study = await db.AnalysisStudies.AsNoTracking().Where(x => x.Id == label.StudyId)
            .Select(x => new { x.Code, x.Type, x.IsArchived, x.ConcurrencyToken, x.AnalysisDataToken, x.AnalysisDataTokenBase }).SingleOrDefaultAsync(ct);
        var runId = label.GrrRunId ?? label.ArrRunId;
        var run = label.GrrRunId is { } grr
            ? await db.GrrAnalysisRuns.AsNoTracking().Where(x => x.Id == grr && x.StudyId == label.StudyId).Select(x => new RunRow(x.SnapshotToken,
                x.DatasetVersion, x.ExecutedAtUtc, x.AlgorithmVersion, x.ExecutedByUserId, x.Payload)).SingleOrDefaultAsync(ct)
            : await db.ArrAnalysisRuns.AsNoTracking().Where(x => x.Id == label.ArrRunId && x.StudyId == label.StudyId).Select(x => new RunRow(x.SnapshotToken,
                x.DatasetVersion, x.ExecutedAtUtc, x.AlgorithmVersion, x.ExecutedByUserId, x.Payload)).SingleOrDefaultAsync(ct);
        // Khóa ngoại và trigger của CSDL bảo đảm có đủ; thiếu (công cụ ngoài tắt khóa ngoại) thì coi như không tìm thấy, không báo "Hợp lệ".
        if (study is null || run is null || runId is not { } id) return null;

        var history = await QrLabelHistory.LoadAsync(db, label.GrrRunId is not null
            ? db.Labels.Where(x => x.GrrRunId == id) : db.Labels.Where(x => x.ArrRunId == id), ct);
        var approval = await db.QrApprovalEvents.AsNoTracking().SingleOrDefaultAsync(x => x.Id == label.ApprovalEventId, ct);
        var revocation = history.Revocations.GetValueOrDefault(label.Id);
        // Phê duyệt đã thu hồi mà thiếu dòng thu hồi của tem (CSDL sửa bằng công cụ ngoài): tem vẫn là đã thu hồi.
        var revokedEvent = revocation is not null || approval is null ? null : await db.QrApprovalEvents.AsNoTracking()
            .Where(x => (label.GrrRunId != null ? x.GrrRunId == id : x.ArrRunId == id) && x.Sequence > approval.Sequence && x.Action == QrApprovalEvent.Revoked)
            .OrderBy(x => x.Sequence).FirstOrDefaultAsync(ct);
        var decision = await db.QrEligibilityDecisions.AsNoTracking().Where(x => x.Id == label.EligibilityDecisionId)
            .Select(x => new { x.CriteriaVersion, x.ConfigFingerprint, x.RuleCodes }).SingleOrDefaultAsync(ct);

        var content = LabelContentBuilder.ReadGrr(label.ContentJson);
        var figures = label.GrrRunId is not null ? Figures(run.Payload) : null;
        var summaries = history.Summaries().ToDictionary(x => x.Id);
        var entries = history.Labels.Select(x => new LabelLookupEntry(summaries[x.Id], x.LookupCode)).ToList();
        var successor = history.SuccessorOf(label.Id);

        var states = new List<LabelLookupState>();
        if (revocation is not null || revokedEvent is not null) states.Add(LabelLookupState.Revoked);
        if (successor is not null) states.Add(LabelLookupState.Superseded);
        if (study.IsArchived) states.Add(LabelLookupState.StudyArchived);
        var effective = StudyTokens.Effective(study.ConcurrencyToken, study.AnalysisDataToken, study.AnalysisDataTokenBase);
        if (StudyTokens.IsHistorical(run.SnapshotToken, effective))
            states.Add(LabelLookupState.Historical);
        if (content is null || figures is null || approval is null || decision is null) states.Add(LabelLookupState.Unreadable);
        if (states.Count == 0) states.Add(LabelLookupState.Valid);

        return new(summaries[label.Id], states, revocation?.RevokedAtUtc ?? revokedEvent?.OccurredAtUtc, revocation?.Reason ?? revokedEvent?.Reason,
            successor is null ? null : entries.Single(x => x.Label.Id == successor.Id),
            label.StudyId, study.Code, study.Type, id, run.DatasetVersion, run.ExecutedAtUtc, run.AlgorithmVersion, run.ExecutedByUserId,
            approval?.ActorUserId, approval?.OccurredAtUtc, approval?.ConditionalReason,
            decision?.CriteriaVersion ?? "", decision?.ConfigFingerprint ?? "", Codes(decision?.RuleCodes), content, figures, entries);
    }

    private static LabelLookupFigures? Figures(string payload)
    {
        var snapshot = QrRunEvaluator.TryRead<GrrAnalysisSnapshot>(payload);
        if (snapshot is not { Statistics: { Components: not null } statistics, Classification: { } classification }) return null;
        var total = statistics.Components.FirstOrDefault(x => x is not null && x.Name == QrEligibilityService.TotalGrrComponent);
        if (total is null) return null;
        return new(classification.StatusLabel, classification.RuleId, statistics.GrrRatio, classification.NdcInteger, statistics.NdcRaw, total.ToleranceRatio,
            statistics.SelectedModel, snapshot.Lsl, snapshot.Usl, snapshot.Unit, snapshot.Parts, snapshot.Operators, snapshot.Trials,
            snapshot.SpecificationVersion, [.. (statistics.Warnings ?? []).Concat(classification.ValidationIssues ?? []).Where(x => x is not null)]);
    }

    private static IReadOnlyList<string> Codes(string? json)
    {
        try { return json is null ? [] : [.. (JsonSerializer.Deserialize<string?[]>(json) ?? []).OfType<string>()]; }
        catch (JsonException) { return []; }
    }
}
