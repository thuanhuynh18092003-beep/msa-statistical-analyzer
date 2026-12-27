using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using MSA.Analyzer.Core.ARR;
using MSA.Analyzer.Core.Qr;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Entities;
using MSA.Analyzer.Infrastructure.Services;

namespace MSA.Analyzer.Infrastructure.Qr;

/// <summary>Những gì pha 1 đọc về một run để đánh giá tem QR và so lại ở pha 3.</summary>
internal sealed record QrRunContext(
    Guid StudyId, string StudyCode, StudyType Type, bool IsArchived, Guid EffectiveToken,
    Guid RunId, Guid SnapshotToken, string AlgorithmVersion, DateTime ExecutedAtUtc, string? ExecutedByUserId, string Payload,
    int LastSequence, QrApprovalEvent? Last)
{
    public QrApprovalState State => Last is null ? QrApprovalState.None : ParseState(Last.Action);

    private static QrApprovalState ParseState(string action) => action switch
    {
        QrApprovalEvent.Requested => QrApprovalState.Requested,
        QrApprovalEvent.Withdrawn => QrApprovalState.Withdrawn,
        QrApprovalEvent.Approved => QrApprovalState.Approved,
        QrApprovalEvent.Rejected => QrApprovalState.Rejected,
        QrApprovalEvent.Revoked => QrApprovalState.Revoked,
        // Giá trị lạ (công cụ ngoài): không cho chuyển trạng thái nào.
        _ => QrApprovalState.Approved
    };
}

internal sealed record QrGrrFigures(double? GrrRatio, double? NdcRaw, int? NdcInteger, double? ToleranceRatio);

internal sealed record QrRunEvaluation(QrEligibilityResult Result, IReadOnlyList<string> Codes, IReadOnlyList<string> Reasons, bool Allowed,
    string InputsJson, QrGrrFigures? Grr);

/// <summary>
/// TASK-045: phần đọc run và đánh giá ([SPEC] §3.3) tách nguyên văn từ <see cref="QrApprovalService"/> (TASK-044) để đề nghị/phê duyệt và mở/tải tem
/// dùng <b>một</b> cách đánh giá. <see cref="LoadAsync"/> gọi trong giao dịch đọc của nơi gọi; <see cref="Evaluate"/> gọi ngoài mọi giao dịch.
/// </summary>
internal sealed class QrRunEvaluator(AnalyzerDbContext db, QrEligibilityService eligibility, ILogger logger)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public async Task<QrRunContext?> LoadAsync(Guid studyId, Guid runId, CancellationToken ct)
    {
        // QS-43-4: loại Study đọc từ CSDL, không lấy từ trang hay route.
        var study = await db.AnalysisStudies.AsNoTracking().Where(x => x.Id == studyId)
            .Select(x => new { x.Code, x.Type, x.IsArchived, x.ConcurrencyToken, x.AnalysisDataToken, x.AnalysisDataTokenBase })
            .SingleOrDefaultAsync(ct);
        if (study is null) return null;
        var effective = StudyTokens.Effective(study.ConcurrencyToken, study.AnalysisDataToken, study.AnalysisDataTokenBase);
        RunRow? run = study.Type switch
        {
            StudyType.Grr => await db.GrrAnalysisRuns.AsNoTracking().Where(x => x.Id == runId && x.StudyId == studyId)
                .Select(x => new RunRow(x.SnapshotToken, x.AlgorithmVersion, x.ExecutedAtUtc, x.ExecutedByUserId, x.Payload)).SingleOrDefaultAsync(ct),
            StudyType.Arr => await db.ArrAnalysisRuns.AsNoTracking().Where(x => x.Id == runId && x.StudyId == studyId)
                .Select(x => new RunRow(x.SnapshotToken, x.AlgorithmVersion, x.ExecutedAtUtc, x.ExecutedByUserId, x.Payload)).SingleOrDefaultAsync(ct),
            _ => null
        };
        if (run is null) return null;
        var last = await EventsOf(study.Type, runId).AsNoTracking().OrderByDescending(x => x.Sequence).FirstOrDefaultAsync(ct);
        return new QrRunContext(studyId, study.Code, study.Type, study.IsArchived, effective, runId, run.SnapshotToken, run.AlgorithmVersion,
            run.ExecutedAtUtc, run.ExecutedByUserId, run.Payload, last?.Sequence ?? 0, last);
    }

    private sealed record RunRow(Guid SnapshotToken, string AlgorithmVersion, DateTime ExecutedAtUtc, string? ExecutedByUserId, string Payload);

    public IQueryable<QrApprovalEvent> EventsOf(StudyType type, Guid runId) => type == StudyType.Grr
        ? db.QrApprovalEvents.Where(x => x.GrrRunId == runId)
        : db.QrApprovalEvents.Where(x => x.ArrRunId == runId);

    public QrRunEvaluation Evaluate(QrRunContext context)
    {
        var state = new QrStudyState(context.StudyId, context.Type, context.IsArchived, context.EffectiveToken);
        QrEligibilityResult result;
        object inputs;
        QrGrrFigures? figures = null;
        if (context.Type == StudyType.Grr)
        {
            var snapshot = TryRead<GrrAnalysisSnapshot>(context.Payload);
            var input = new QrGrrRunInput(context.RunId, context.StudyId, context.SnapshotToken, context.AlgorithmVersion,
                snapshot?.SpecificationVersion, snapshot?.Parts ?? 0, snapshot?.Operators ?? 0, snapshot?.Trials ?? 0, snapshot?.Lsl, snapshot?.Usl,
                snapshot?.Statistics, snapshot?.Classification);
            result = eligibility.EvaluateGrr(state, input);
            var total = snapshot?.Statistics?.Components?.FirstOrDefault(c => c is not null && c.Name == QrEligibilityService.TotalGrrComponent);
            figures = new QrGrrFigures(snapshot?.Statistics?.GrrRatio, snapshot?.Statistics?.NdcRaw, snapshot?.Classification?.NdcInteger,
                total?.ToleranceRatio);
            inputs = new
            {
                kind = "GRR", snapshotToken = context.SnapshotToken, effectiveToken = context.EffectiveToken, archived = context.IsArchived,
                algorithmVersion = context.AlgorithmVersion, specificationVersion = snapshot?.SpecificationVersion,
                parts = snapshot?.Parts, operators = snapshot?.Operators, trials = snapshot?.Trials, lsl = snapshot?.Lsl, usl = snapshot?.Usl,
                grrRatio = Finite(figures.GrrRatio), ndcRaw = Finite(figures.NdcRaw), ndcInteger = figures.NdcInteger,
                classification = snapshot?.Classification?.StatusLabel, classificationRule = snapshot?.Classification?.RuleId,
                // ADR-007 §34 mục 3: ghi rõ toleranceRatio null để phân biệt "không biểu diễn được" với "> 30 %".
                toleranceRatio = Finite(figures.ToleranceRatio), toleranceUnrepresentable = result.ToleranceUnrepresentable,
                executorKnown = context.ExecutedByUserId is not null
            };
        }
        else
        {
            var statistics = TryRead<AttributeResult>(context.Payload);
            result = eligibility.EvaluateArr(state, new QrArrRunInput(context.RunId, context.StudyId, context.SnapshotToken, context.AlgorithmVersion,
                statistics));
            inputs = new
            {
                kind = "ARR", snapshotToken = context.SnapshotToken, effectiveToken = context.EffectiveToken, archived = context.IsArchived,
                algorithmVersion = context.AlgorithmVersion, parts = statistics?.Parts, trials = statistics?.Trials,
                partsWithStandard = statistics?.PartsWithStandard, appraisers = statistics?.Appraisers?.Count,
                systemKappa = Finite(statistics?.Confusion?.CohenKappa), fleissKappa = Finite(statistics?.FleissKappa),
                executorKnown = context.ExecutedByUserId is not null
            };
        }
        var allCodes = result.RuleCodes.ToList();
        var reasons = result.Reasons.ToList();
        // [SPEC] §3.8: quy tắc quy trình, sau hàm quyết định Core (không thuộc [CRIT], không thuộc dấu vân tay).
        if (eligibility.Options.RequireExecutor && context.ExecutedByUserId is null)
        {
            allCodes.Add(QrRuleCodes.ProcessNoExecutor);
            reasons.Add(QrRuleCodes.Describe(QrRuleCodes.ProcessNoExecutor));
        }
        var allowed = (result.Outcome is QrEligibilityOutcome.Eligible or QrEligibilityOutcome.RequiresConditionalApproval) &&
            allCodes.Count == result.RuleCodes.Count;
        if (result.IsIntegrityFailure)
            logger.LogWarning("Du lieu run {RunId} khong toan ven khi danh gia tem QR (QR-C-INTEGRITY).", context.RunId);
        return new QrRunEvaluation(result, allCodes, reasons, allowed, Serialize(inputs, QrEligibilityDecision.InputsMaxBytes), figures);
    }

    private static T? TryRead<T>(string payload) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(payload); }
        catch (Exception e) when (e is JsonException or NotSupportedException or ArgumentException or InvalidOperationException) { return null; }
    }

    private static double? Finite(double? value) => value is double v && double.IsFinite(v) ? v : null;

    public static string Serialize(object value, int maxBytes)
    {
        var json = JsonSerializer.Serialize(value, value.GetType(), Json);
        if (Encoding.UTF8.GetByteCount(json) > maxBytes)
            throw new InvalidOperationException($"Dữ liệu quyết định tem QR vượt giới hạn {maxBytes.ToString(CultureInfo.InvariantCulture)} byte.");
        return json;
    }
}
