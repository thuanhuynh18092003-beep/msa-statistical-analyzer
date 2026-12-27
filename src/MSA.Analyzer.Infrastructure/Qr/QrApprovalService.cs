using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MSA.Analyzer.Core.ARR;
using MSA.Analyzer.Core.Auditing;
using MSA.Analyzer.Core.Qr;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Auditing;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Entities;
using MSA.Analyzer.Infrastructure.Services;

namespace MSA.Analyzer.Infrastructure.Qr;

/// <summary>Trạng thái phê duyệt tem QR của một run ([SPEC] §3.2) = <c>Action</c> của sự kiện có <c>Sequence</c> lớn nhất.</summary>
public enum QrApprovalState { None, Requested, Withdrawn, Approved, Rejected, Revoked }

/// <summary>Kết quả một thao tác ghi. Tầng Web ánh xạ sang mã HTTP (400/403/404/409) và thông báo tiếng Việt.</summary>
public enum QrActionStatus
{
    Success,
    /// <summary>Dữ liệu nhập sai (lý do quá ngắn/dài, ký tự lạ, thiếu số thứ tự) → 400.</summary>
    Invalid,
    /// <summary>Vi phạm bốn mắt, rút đề nghị của người khác, không có người đăng nhập → 403 (+ <c>Access.Denied</c>).</summary>
    Forbidden,
    /// <summary>Study/run không tồn tại hoặc run không thuộc Study cùng loại (<c>QR-C-RUN-MISMATCH</c>) → 404.</summary>
    NotFound,
    /// <summary>Không đủ điều kiện (mã quy tắc) hoặc sai trạng thái phê duyệt → 409.</summary>
    NotAllowed,
    /// <summary>Dữ liệu hoặc trạng thái đổi giữa lúc tải trang/pha đọc và pha ghi → 409.</summary>
    Changed
}

public sealed record QrActionResult(QrActionStatus Status, string Message)
{
    public IReadOnlyList<string> RuleCodes { get; init; } = [];
    public IReadOnlyList<string> Reasons { get; init; } = [];
    public Guid? LabelId { get; init; }
    public string? DisplayNumber { get; init; }
    public bool Succeeded => Status == QrActionStatus.Success;
}

/// <summary>Một tem trong khối "Tem QR" (TASK-044 chỉ hiện số tem và trạng thái).</summary>
public sealed record QrLabelSummary(Guid Id, string DisplayNumber, string ResultText, DateTime CreatedAtUtc, bool Revoked, bool Superseded)
{
    public string StatusText => Revoked ? "Đã thu hồi" : Superseded ? "Đã thay thế" : "Hiệu lực";
}

/// <summary>Sự kiện phê duyệt để hiển thị (không có mã định danh nhạy cảm ngoài tên đăng nhập đã chụp).</summary>
public sealed record QrApprovalEventSummary(int Sequence, string Action, string ActorUserId, string ActorUserName, DateTime OccurredAtUtc,
    string? Reason, string? ConditionalReason);

/// <summary>Dữ liệu khối "Tem QR" trên trang Kết quả GR&amp;R (chỉ đọc).</summary>
public sealed record QrPanel(
    Guid StudyId,
    Guid RunId,
    QrEligibilityOutcome Outcome,
    bool Allowed,
    IReadOnlyList<string> RuleCodes,
    IReadOnlyList<string> Reasons,
    QrApprovalState State,
    int LastSequence,
    QrApprovalEventSummary? Last,
    QrApprovalEventSummary? PendingRequest,
    string? ExecutedByUserId,
    IReadOnlyList<QrLabelSummary> Labels,
    int ReasonMinLength,
    int ConditionalReasonMinLength);

/// <summary>
/// TASK-044 (SPEC-QR-PRINT v1.1 §3.2, §3.8, §7; ADR-007 §18.1, §29.1; QR-PASS-CRITERIA v1.2 §5): đề nghị, rút đề nghị, phê duyệt, từ chối
/// tem QR của một run; phê duyệt tạo tem trong cùng giao dịch.
/// <para>Mỗi thao tác ghi theo ba pha (ADR-003 §4.1):</para>
/// <list type="number">
/// <item>Pha 1 — giao dịch đọc trì hoãn (<c>AnalysisTransactions.ReadSnapshotAsync</c>): Study (<c>Type</c> đọc từ CSDL, QS-43-4), run theo đúng
/// loại và đúng Study, sự kiện phê duyệt cuối. Sau đó, ngoài giao dịch: hàm quyết định Core (<c>EvaluateGrr</c> hoặc <c>EvaluateArr</c> theo
/// <c>Study.Type</c>, không bao giờ gọi nhánh còn lại), quy tắc quy trình <c>QR-P-NO-EXECUTOR</c>, máy trạng thái, bốn mắt.</item>
/// <item>Pha 2 — ngoài giao dịch: sinh mã tem, URL trong QR, <c>ContentJson</c>, các JSON của bản ghi quyết định.</item>
/// <item>Pha 3 — <c>BeginWriteTransactionAsync</c> (cổng ghi + <c>BEGIN IMMEDIATE</c>): đọc lại và so loại Study, <c>IsArchived</c>, token phân tích
/// hiệu lực, sự tồn tại của run, <c>Sequence</c> cuối, bốn mắt (người chạy, người đề nghị); đếm số tem trong ngày (phê duyệt); ghi theo thứ tự
/// ADR-007 §29.1; commit. Không gọi Core, không dựng nội dung, không I/O tệp trong giao dịch.</item>
/// </list>
/// Không ghi <c>AnalysisStudies</c> hay bảng run (AC-QR-11). Thao tác bị từ chối vì không đủ điều kiện không ghi dòng nào (AC-QR-06; chỉ log);
/// vi phạm bốn mắt ghi đúng một <c>Access.Denied</c> (AC-QR-07). Sau commit tạo tem: một dòng log Information (ADR-007 §29.4).
/// </summary>
public sealed class QrApprovalService
{
    public const string ChangedMessage = "Dữ liệu hoặc trạng thái vừa thay đổi. Hãy tải lại trang.";
    public const string NotFoundMessage = "Không tìm thấy lần phân tích của nghiên cứu này.";
    public const string NoUserMessage = "Cần đăng nhập để thực hiện thao tác tem QR.";
    public const string FourEyesExecutorMessage = "Người phê duyệt phải khác người chạy phân tích (bốn mắt).";
    public const string FourEyesRequesterMessage = "Người phê duyệt phải khác người đề nghị (bốn mắt).";
    public const string WithdrawOwnMessage = "Chỉ người đề nghị mới rút được đề nghị này.";
    public const string NotEligibleMessage = "Kết quả này không đủ điều kiện để tạo tem QR.";
    public const string ArrLabelMessage =
        "Bản đầu chưa có tem AR&R (QR-PASS-CRITERIA §7.1): chỉ tạo tem QR cho nghiên cứu GR&R.";
    public const string ConditionalReasonRequiredMessage =
        "Kết quả đạt có điều kiện: phải nhập lý do chấp nhận có điều kiện.";

    /// <summary>Ghi kiểm toán <c>Access.Denied</c> của bốn mắt: lý do trong <c>Details</c>.</summary>
    public const string FourEyesDenialReason = "QR-FOUR-EYES";
    public const string WithdrawDenialReason = "QR-WITHDRAW-NOT-REQUESTER";

    private static readonly JsonSerializerOptions Json = new()
    {
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly AnalyzerDbContext db;
    private readonly QrEligibilityService eligibility;
    private readonly QrOptions options;
    private readonly AuditTrail audit;
    private readonly AuditLog? securityLog;
    private readonly LabelCodeGenerator codes;
    private readonly TimeProvider clock;
    private readonly ILogger<QrApprovalService> logger;

    public QrApprovalService(AnalyzerDbContext db, QrEligibilityService eligibility, QrOptions options, AuditTrail audit,
        AuditLog? securityLog = null, LabelCodeGenerator? codes = null, TimeProvider? clock = null, ILogger<QrApprovalService>? logger = null)
    {
        this.db = db;
        this.eligibility = eligibility;
        this.options = options;
        this.audit = audit;
        this.securityLog = securityLog;
        this.codes = codes ?? new LabelCodeGenerator();
        this.clock = clock ?? TimeProvider.System;
        this.logger = logger ?? NullLogger<QrApprovalService>.Instance;
    }

    /// <summary>
    /// Chỉ cho test: gọi ở ranh giới pha (<c>"evaluated"</c> sau pha 1 + đánh giá, <c>"prepared"</c> sau pha 2, <c>"write"</c> trong pha 3
    /// trước <c>SaveChanges</c>, <c>"before-commit"</c> sau <c>SaveChanges</c>). Dùng để dò khóa ghi và giả lập lỗi giữa giao dịch.
    /// </summary>
    internal Func<string, Task>? PhaseHook { get; set; }

    public QrOptions Options => options;

    // ───────────────────────────── Đọc ─────────────────────────────

    /// <summary>Dữ liệu khối "Tem QR"; null khi run không thuộc Study hoặc khác loại.</summary>
    public async Task<QrPanel?> GetPanelAsync(Guid studyId, Guid runId, CancellationToken ct)
    {
        var (context, labels) = await AnalysisTransactions.ReadSnapshotAsync(db, async () =>
        {
            var loaded = await LoadAsync(studyId, runId, ct);
            if (loaded is null) return (null, (IReadOnlyList<QrLabelSummary>)[]);
            var rows = await LabelsOf(loaded).AsNoTracking().OrderBy(x => x.CreatedAtUtc).ThenBy(x => x.DisplayNumber)
                .Select(x => new { x.Id, x.DisplayNumber, x.ResultText, x.CreatedAtUtc }).ToListAsync(ct);
            var ids = rows.Select(x => x.Id).ToList();
            var revoked = await db.LabelRevocations.AsNoTracking().Where(x => ids.Contains(x.LabelId)).Select(x => x.LabelId).ToListAsync(ct);
            var superseded = await db.Labels.AsNoTracking().Where(x => x.SupersedesLabelId != null && ids.Contains(x.SupersedesLabelId.Value))
                .Select(x => x.SupersedesLabelId!.Value).ToListAsync(ct);
            return ((RunContext?)loaded, (IReadOnlyList<QrLabelSummary>)rows.Select(x => new QrLabelSummary(x.Id, x.DisplayNumber, x.ResultText,
                x.CreatedAtUtc, revoked.Contains(x.Id), superseded.Contains(x.Id))).ToList());
        }, ct);
        if (context is null) return null;
        var evaluation = Evaluate(context);
        return new QrPanel(studyId, runId, evaluation.Result.Outcome, evaluation.Allowed, evaluation.Codes, evaluation.Reasons, context.State,
            context.LastSequence, Summary(context.Last), context.State == QrApprovalState.Requested ? Summary(context.Last) : null,
            context.ExecutedByUserId, labels, options.ReasonMinLength, options.ConditionalReasonMinLength);
    }

    // ───────────────────────────── Đề nghị ─────────────────────────────

    /// <summary>[SPEC] §3.2: (chưa có)/Từ chối/Đã rút/Đã thu hồi → Chờ phê duyệt. Quyền <c>analysis.run</c> (kiểm ở tầng Web).</summary>
    public async Task<QrActionResult> RequestAsync(Guid studyId, Guid runId, int expectedSequence, CancellationToken ct)
    {
        if (audit.UserId is not { } actor) return new(QrActionStatus.Forbidden, NoUserMessage);
        var context = await AnalysisTransactions.ReadSnapshotAsync(db, () => LoadAsync(studyId, runId, ct), ct);
        if (context is null) return NotFound();
        if (context.LastSequence != expectedSequence) return Changed();
        if (context.State is not (QrApprovalState.None or QrApprovalState.Rejected or QrApprovalState.Withdrawn or QrApprovalState.Revoked))
            return StateNotAllowed(context.State, "đề nghị phê duyệt");
        var evaluation = Evaluate(context);
        if (!evaluation.Allowed) return NotEligible(evaluation, "Request", context);
        if (context.Type == StudyType.Arr) return new(QrActionStatus.NotAllowed, ArrLabelMessage);
        await Hook("evaluated");

        // Pha 2
        var now = clock.GetUtcNow();
        var decision = Decision(context, evaluation, QrEligibilityDecision.StageRequest, now.UtcDateTime, actor);
        await Hook("prepared");

        // Pha 3
        return await WriteAsync(context, async () =>
        {
            db.QrEligibilityDecisions.Add(decision);
            db.QrApprovalEvents.Add(Event(context, QrApprovalEvent.Requested, now.UtcDateTime, actor, decision.Id, requestEventId: null));
            audit.Add(db, AuditActions.QrApprovalRequest, studyId, runId, details: new
            {
                kind = Kind(context.Type), sequence = context.LastSequence + 1, outcome = evaluation.Result.Outcome.ToString(),
                ruleCodes = evaluation.Codes, decisionId = decision.Id
            });
            await Task.CompletedTask;
            return new QrActionResult(QrActionStatus.Success, "Đã gửi đề nghị phê duyệt tem QR.") { RuleCodes = evaluation.Codes };
        }, requireRequester: null, ct);
    }

    // ───────────────────────────── Rút đề nghị ─────────────────────────────

    /// <summary>[SPEC] §3.2: Chờ phê duyệt → Đã rút; chỉ người đề nghị.</summary>
    public async Task<QrActionResult> WithdrawAsync(Guid studyId, Guid runId, int expectedSequence, CancellationToken ct)
    {
        if (audit.UserId is not { } actor) return new(QrActionStatus.Forbidden, NoUserMessage);
        var context = await AnalysisTransactions.ReadSnapshotAsync(db, () => LoadAsync(studyId, runId, ct), ct);
        if (context is null) return NotFound();
        if (context.LastSequence != expectedSequence) return Changed();
        if (context.State != QrApprovalState.Requested) return StateNotAllowed(context.State, "rút đề nghị");
        if (!string.Equals(context.Last!.ActorUserId, actor, StringComparison.Ordinal))
            return await DeniedAsync(WithdrawOwnMessage, WithdrawDenialReason, "Qr.ApprovalWithdraw", context, ct);
        await Hook("evaluated");
        var now = clock.GetUtcNow().UtcDateTime;
        await Hook("prepared");
        return await WriteAsync(context, async () =>
        {
            db.QrApprovalEvents.Add(Event(context, QrApprovalEvent.Withdrawn, now, actor, null, context.Last!.Id));
            audit.Add(db, AuditActions.QrApprovalWithdraw, studyId, runId, details: new
            {
                kind = Kind(context.Type), sequence = context.LastSequence + 1, requestEventId = context.Last!.Id
            });
            await Task.CompletedTask;
            return new QrActionResult(QrActionStatus.Success, "Đã rút đề nghị phê duyệt tem QR.");
        }, requireRequester: actor, ct);
    }

    // ───────────────────────────── Từ chối ─────────────────────────────

    /// <summary>[SPEC] §3.2: Chờ phê duyệt → Từ chối; <c>result.approve</c>, bốn mắt, lý do ≥ <c>Qr:Approval:ReasonMinLength</c>.</summary>
    public async Task<QrActionResult> RejectAsync(Guid studyId, Guid runId, int expectedSequence, string? reason, CancellationToken ct)
    {
        if (audit.UserId is not { } actor) return new(QrActionStatus.Forbidden, NoUserMessage);
        if (ReasonError(reason, 0, out _) is { } shape) return new(QrActionStatus.Invalid, shape);
        var context = await AnalysisTransactions.ReadSnapshotAsync(db, () => LoadAsync(studyId, runId, ct), ct);
        if (context is null) return NotFound();
        if (context.LastSequence != expectedSequence) return Changed();
        if (context.State != QrApprovalState.Requested) return StateNotAllowed(context.State, "từ chối");
        if (FourEyes(context, actor) is { } violation) return await DeniedAsync(violation, FourEyesDenialReason, AuditActions.QrReject, context, ct);
        if (ReasonError(reason, options.ReasonMinLength, out var text) is { } error) return new(QrActionStatus.Invalid, error);
        await Hook("evaluated");
        var now = clock.GetUtcNow().UtcDateTime;
        await Hook("prepared");
        return await WriteAsync(context, async () =>
        {
            db.QrApprovalEvents.Add(Event(context, QrApprovalEvent.Rejected, now, actor, null, context.Last!.Id, reason: text));
            audit.Add(db, AuditActions.QrReject, studyId, runId, details: new
            {
                kind = Kind(context.Type), sequence = context.LastSequence + 1, requestEventId = context.Last!.Id, reason = text
            });
            await Task.CompletedTask;
            return new QrActionResult(QrActionStatus.Success, "Đã từ chối đề nghị tem QR.");
        }, requireRequester: null, ct, fourEyesActor: actor);
    }

    // ───────────────────────────── Phê duyệt + tạo tem ─────────────────────────────

    /// <summary>
    /// [SPEC] §3.2: Chờ phê duyệt → Đã phê duyệt; <c>result.approve</c>, bốn mắt; đánh giá lại = <c>Eligible</c>, hoặc
    /// <c>RequiresConditionalApproval</c> kèm lý do ≥ <c>Qr:Approval:ConditionalReasonMinLength</c>. Tạo tem trong cùng giao dịch (AC-QR-08).
    /// Mã tem trùng (vi phạm chỉ mục <c>LookupCode</c>) → thử lại pha 3 đúng một lần với mã mới (AC-QR-12).
    /// </summary>
    public async Task<QrActionResult> ApproveAsync(Guid studyId, Guid runId, int expectedSequence, string? conditionalReason, CancellationToken ct)
    {
        if (audit.UserId is not { } actor) return new(QrActionStatus.Forbidden, NoUserMessage);
        if (ReasonError(conditionalReason, 0, out _) is { } shape) return new(QrActionStatus.Invalid, shape);
        var context = await AnalysisTransactions.ReadSnapshotAsync(db, () => LoadAsync(studyId, runId, ct), ct);
        if (context is null) return NotFound();
        if (context.LastSequence != expectedSequence) return Changed();
        if (context.State != QrApprovalState.Requested) return StateNotAllowed(context.State, "phê duyệt");
        if (FourEyes(context, actor) is { } violation) return await DeniedAsync(violation, FourEyesDenialReason, AuditActions.QrApprove, context, ct);
        var evaluation = Evaluate(context);
        if (!evaluation.Allowed) return NotEligible(evaluation, "Approve", context);
        if (context.Type == StudyType.Arr) return new(QrActionStatus.NotAllowed, ArrLabelMessage);
        string? acceptedReason = null;
        if (evaluation.Result.Outcome == QrEligibilityOutcome.RequiresConditionalApproval)
        {
            if (string.IsNullOrWhiteSpace(conditionalReason))
                return new(QrActionStatus.Invalid, ConditionalReasonRequiredMessage) { RuleCodes = evaluation.Codes, Reasons = evaluation.Reasons };
            if (ReasonError(conditionalReason, options.ConditionalReasonMinLength, out var text) is { } error)
                return new(QrActionStatus.Invalid, error) { RuleCodes = evaluation.Codes, Reasons = evaluation.Reasons };
            acceptedReason = text;
        }
        await Hook("evaluated");

        // Pha 2: mọi nội dung dựng ngoài giao dịch ghi.
        var now = clock.GetUtcNow();
        var zone = clock.LocalTimeZone;
        var decision = Decision(context, evaluation, QrEligibilityDecision.StageApprove, now.UtcDateTime, actor);
        var content = LabelContentBuilder.BuildGrr(context.StudyCode, runId, context.ExecutedAtUtc, now, zone, evaluation.Result.Outcome,
            evaluation.Grr?.GrrRatio, evaluation.Grr?.NdcInteger, evaluation.Grr?.ToleranceRatio);
        var prefix = LabelContentBuilder.DisplayNumberPrefix(now, zone);
        var eventId = Guid.NewGuid();
        var labelId = Guid.NewGuid();

        for (var attempt = 1; ; attempt++)
        {
            var code = codes.Next();
            var payload = options.LookupUrl(code).ToUpperInvariant();
            if (attempt == 1) await Hook("prepared");
            string? displayNumber = null;
            try
            {
                var result = await WriteAsync(context, async () =>
                {
                    // Đếm tem trong ngày (truy vấn đọc ngắn trong giao dịch, ADR-007 §18.2/§29.1).
                    var today = await db.Labels.AsNoTracking().CountAsync(x => x.DisplayNumber.StartsWith(prefix), ct);
                    displayNumber = LabelContentBuilder.DisplayNumber(prefix, today + 1);
                    db.QrEligibilityDecisions.Add(decision);
                    db.QrApprovalEvents.Add(Event(context, QrApprovalEvent.Approved, now.UtcDateTime, actor, decision.Id, context.Last!.Id,
                        conditionalReason: acceptedReason, id: eventId));
                    db.Labels.Add(new Label
                    {
                        Id = labelId, StudyId = studyId, GrrRunId = context.Type == StudyType.Grr ? runId : null,
                        ArrRunId = context.Type == StudyType.Arr ? runId : null, LookupCode = code, DisplayNumber = displayNumber,
                        ApprovalEventId = eventId, EligibilityDecisionId = decision.Id, Outcome = evaluation.Result.Outcome.ToString(),
                        ResultText = content.ResultText, ContentJson = content.ContentJson, TemplateVersion = Label.WebTemplateVersion,
                        QrPayload = payload, CreatedAtUtc = now.UtcDateTime, CreatedByUserId = actor
                    });
                    audit.Add(db, AuditActions.QrApprove, studyId, runId, details: new
                    {
                        kind = Kind(context.Type), sequence = context.LastSequence + 1, requestEventId = context.Last!.Id,
                        outcome = evaluation.Result.Outcome.ToString(), ruleCodes = evaluation.Codes, decisionId = decision.Id,
                        conditionalReason = acceptedReason, labelId
                    });
                    // Mã tem (đã in công khai trong QR) chỉ ghi ở Label.Create ([SPEC] §7).
                    audit.Add(db, AuditActions.LabelCreate, studyId, runId, details: new
                    {
                        labelId, displayNumber, lookupCode = code, approvalEventId = eventId, templateVersion = Label.WebTemplateVersion
                    });
                    return new QrActionResult(QrActionStatus.Success, $"Đã phê duyệt và tạo tem {displayNumber}.")
                    {
                        RuleCodes = evaluation.Codes, LabelId = labelId, DisplayNumber = displayNumber
                    };
                }, requireRequester: null, ct, fourEyesActor: actor, retryOnCodeClash: attempt == 1 ? code : null);
                if (result.Succeeded)
                    logger.LogInformation(
                        "Tao tem QR: LabelId {LabelId}, so tem {DisplayNumber}, ma tem {LookupCode}, RunId {RunId}, Study {StudyCode}, luc {CreatedAtUtc:O}.",
                        labelId, displayNumber, code, runId, context.StudyCode, now.UtcDateTime);
                return result;
            }
            catch (LookupCodeClashException) when (attempt == 1)
            {
                logger.LogWarning("Ma tem trung khi tao tem cho run {RunId}; thu lai mot lan voi ma moi.", runId);
            }
        }
    }

    // ───────────────────────────── Pha 1 ─────────────────────────────

    private sealed record RunContext(
        Guid StudyId, string StudyCode, StudyType Type, bool IsArchived, Guid EffectiveToken,
        Guid RunId, Guid SnapshotToken, string AlgorithmVersion, DateTime ExecutedAtUtc, string? ExecutedByUserId, string Payload,
        int LastSequence, QrApprovalEvent? Last)
    {
        public QrApprovalState State => Last is null ? QrApprovalState.None : ParseState(Last.Action);
    }

    private async Task<RunContext?> LoadAsync(Guid studyId, Guid runId, CancellationToken ct)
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
        return new RunContext(studyId, study.Code, study.Type, study.IsArchived, effective, runId, run.SnapshotToken, run.AlgorithmVersion,
            run.ExecutedAtUtc, run.ExecutedByUserId, run.Payload, last?.Sequence ?? 0, last);
    }

    private sealed record RunRow(Guid SnapshotToken, string AlgorithmVersion, DateTime ExecutedAtUtc, string? ExecutedByUserId, string Payload);

    private IQueryable<QrApprovalEvent> EventsOf(StudyType type, Guid runId) => type == StudyType.Grr
        ? db.QrApprovalEvents.Where(x => x.GrrRunId == runId)
        : db.QrApprovalEvents.Where(x => x.ArrRunId == runId);

    private IQueryable<Label> LabelsOf(RunContext context) => context.Type == StudyType.Grr
        ? db.Labels.Where(x => x.GrrRunId == context.RunId)
        : db.Labels.Where(x => x.ArrRunId == context.RunId);

    // ───────────────────────────── Đánh giá (ngoài giao dịch) ─────────────────────────────

    private sealed record GrrFigures(double? GrrRatio, double? NdcRaw, int? NdcInteger, double? ToleranceRatio);

    private sealed record Evaluation(QrEligibilityResult Result, IReadOnlyList<string> Codes, IReadOnlyList<string> Reasons, bool Allowed,
        string InputsJson, GrrFigures? Grr);

    private Evaluation Evaluate(RunContext context)
    {
        var state = new QrStudyState(context.StudyId, context.Type, context.IsArchived, context.EffectiveToken);
        QrEligibilityResult result;
        object inputs;
        GrrFigures? figures = null;
        if (context.Type == StudyType.Grr)
        {
            var snapshot = TryRead<GrrAnalysisSnapshot>(context.Payload);
            var input = new QrGrrRunInput(context.RunId, context.StudyId, context.SnapshotToken, context.AlgorithmVersion,
                snapshot?.SpecificationVersion, snapshot?.Parts ?? 0, snapshot?.Operators ?? 0, snapshot?.Trials ?? 0, snapshot?.Lsl, snapshot?.Usl,
                snapshot?.Statistics, snapshot?.Classification);
            result = eligibility.EvaluateGrr(state, input);
            var total = snapshot?.Statistics?.Components?.FirstOrDefault(c => c is not null && c.Name == QrEligibilityService.TotalGrrComponent);
            figures = new GrrFigures(snapshot?.Statistics?.GrrRatio, snapshot?.Statistics?.NdcRaw, snapshot?.Classification?.NdcInteger,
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
        return new Evaluation(result, allCodes, reasons, allowed, Serialize(inputs, QrEligibilityDecision.InputsMaxBytes), figures);
    }

    private static T? TryRead<T>(string payload) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(payload); }
        catch (Exception e) when (e is JsonException or NotSupportedException or ArgumentException or InvalidOperationException) { return null; }
    }

    private static double? Finite(double? value) => value is double v && double.IsFinite(v) ? v : null;

    // ───────────────────────────── Pha 2 ─────────────────────────────

    private QrEligibilityDecision Decision(RunContext context, Evaluation evaluation, string stage, DateTime evaluatedAtUtc, string actor) => new()
    {
        Id = Guid.NewGuid(),
        StudyId = context.StudyId,
        GrrRunId = context.Type == StudyType.Grr ? context.RunId : null,
        ArrRunId = context.Type == StudyType.Arr ? context.RunId : null,
        SnapshotToken = context.SnapshotToken,
        AlgorithmVersion = context.AlgorithmVersion,
        Stage = stage,
        Outcome = evaluation.Result.Outcome.ToString(),
        RuleCodes = Serialize(evaluation.Codes, QrEligibilityDecision.RuleCodesMaxBytes),
        InputsJson = evaluation.InputsJson,
        CriteriaVersion = evaluation.Result.CriteriaVersion,
        ConfigFingerprint = evaluation.Result.ConfigFingerprint,
        ProcessRules = Serialize(new
        {
            requireExecutor = eligibility.Options.RequireExecutor,
            reasonMinLength = options.ReasonMinLength,
            conditionalReasonMinLength = options.ConditionalReasonMinLength
        }, QrEligibilityDecision.ProcessRulesMaxBytes),
        EvaluatedAtUtc = evaluatedAtUtc,
        EvaluatedByUserId = actor
    };

    private QrApprovalEvent Event(RunContext context, string action, DateTime occurredAtUtc, string actor, Guid? decisionId, Guid? requestEventId,
        string? reason = null, string? conditionalReason = null, Guid? id = null) => new()
    {
        Id = id ?? Guid.NewGuid(),
        StudyId = context.StudyId,
        GrrRunId = context.Type == StudyType.Grr ? context.RunId : null,
        ArrRunId = context.Type == StudyType.Arr ? context.RunId : null,
        Sequence = context.LastSequence + 1,
        Action = action,
        ActorUserId = actor,
        ActorUserName = AuditTrail.Truncate(audit.UserName, QrApprovalEvent.UserNameMaxLength) ?? "",
        Reason = reason,
        ConditionalReason = conditionalReason,
        EligibilityDecisionId = decisionId,
        RequestEventId = requestEventId,
        OccurredAtUtc = occurredAtUtc,
        CorrelationId = AuditTrail.Truncate(audit.CorrelationId, QrApprovalEvent.CorrelationIdMaxLength) ?? "-"
    };

    private static string Serialize(object value, int maxBytes)
    {
        var json = JsonSerializer.Serialize(value, value.GetType(), Json);
        if (Encoding.UTF8.GetByteCount(json) > maxBytes)
            throw new InvalidOperationException($"Dữ liệu quyết định tem QR vượt giới hạn {maxBytes.ToString(CultureInfo.InvariantCulture)} byte.");
        return json;
    }

    // ───────────────────────────── Pha 3 ─────────────────────────────

    private sealed class LookupCodeClashException : Exception;

    /// <summary>
    /// Giao dịch ghi ngắn: so lại các giá trị của pha 1 (loại Study, lưu trữ, token phân tích hiệu lực, run còn đúng Study, <c>Sequence</c> cuối,
    /// bốn mắt), rồi <paramref name="write"/> thêm dòng và <c>SaveChanges</c>, commit. Khác bất kỳ giá trị nào → <see cref="QrActionStatus.Changed"/>,
    /// không ghi. Vi phạm ràng buộc (mã 19: chỉ mục duy nhất hoặc trigger) → rollback; nếu là trùng mã tem <paramref name="retryOnCodeClash"/>
    /// thì ném <see cref="LookupCodeClashException"/> để thử lại một lần, ngược lại <see cref="QrActionStatus.Changed"/>.
    /// </summary>
    private async Task<QrActionResult> WriteAsync(RunContext context, Func<Task<QrActionResult>> write, string? requireRequester,
        CancellationToken ct, string? fourEyesActor = null, string? retryOnCodeClash = null)
    {
        db.ChangeTracker.Clear();
        var clash = false;
        await using (var transaction = await db.BeginWriteTransactionAsync(ct))
        {
            var study = await db.AnalysisStudies.AsNoTracking().Where(x => x.Id == context.StudyId)
                .Select(x => new { x.Type, x.IsArchived, x.ConcurrencyToken, x.AnalysisDataToken, x.AnalysisDataTokenBase })
                .SingleOrDefaultAsync(ct);
            if (study is null || study.Type != context.Type || study.IsArchived != context.IsArchived ||
                StudyTokens.Effective(study.ConcurrencyToken, study.AnalysisDataToken, study.AnalysisDataTokenBase) != context.EffectiveToken)
                return Changed();
            var run = context.Type == StudyType.Grr
                ? await db.GrrAnalysisRuns.AsNoTracking().Where(x => x.Id == context.RunId && x.StudyId == context.StudyId)
                    .Select(x => new { x.ExecutedByUserId }).SingleOrDefaultAsync(ct)
                : await db.ArrAnalysisRuns.AsNoTracking().Where(x => x.Id == context.RunId && x.StudyId == context.StudyId)
                    .Select(x => new { x.ExecutedByUserId }).SingleOrDefaultAsync(ct);
            // Run bất biến (TASK-041): chỉ cần còn tồn tại và đúng Study; người chạy đọc lại cho bốn mắt.
            if (run is null) return Changed();
            var last = await EventsOf(context.Type, context.RunId).AsNoTracking().OrderByDescending(x => x.Sequence)
                .Select(x => new { x.Id, x.Sequence, x.ActorUserId }).FirstOrDefaultAsync(ct);
            if ((last?.Sequence ?? 0) != context.LastSequence || last?.Id != context.Last?.Id) return Changed();
            // Bốn mắt kiểm lại ở pha 3 (ADR-007 §18.2): người chạy đọc từ run, người đề nghị từ sự kiện Requested.
            if (fourEyesActor is not null &&
                (string.Equals(run.ExecutedByUserId, fourEyesActor, StringComparison.Ordinal) ||
                 string.Equals(last?.ActorUserId, fourEyesActor, StringComparison.Ordinal)))
                return Changed();
            if (requireRequester is not null && !string.Equals(last?.ActorUserId, requireRequester, StringComparison.Ordinal)) return Changed();

            var result = await write();
            await Hook("write");
            try
            {
                await db.SaveChangesAsync(ct);
                await Hook("before-commit");
                await transaction.CommitAsync(ct);
                return result;
            }
            catch (DbUpdateException e) when (AnalysisTransactions.IsConstraintViolation(e))
            {
                await transaction.RollbackAsync(CancellationToken.None);
                db.ChangeTracker.Clear();
                clash = retryOnCodeClash is not null;
            }
        }
        // Ngoài giao dịch: xác định có phải trùng mã tem (xác suất không đáng kể; AC-QR-12) hay trạng thái đã đổi.
        if (clash && await db.Labels.AsNoTracking().AnyAsync(x => x.LookupCode == retryOnCodeClash, ct) &&
            await EventsOf(context.Type, context.RunId).AsNoTracking().MaxAsync(x => (int?)x.Sequence, ct) is var max && (max ?? 0) == context.LastSequence)
            throw new LookupCodeClashException();
        return Changed();
    }

    // ───────────────────────────── Tiện ích ─────────────────────────────

    private async Task Hook(string phase)
    {
        if (PhaseHook is { } hook) await hook(phase);
    }

    private static string? FourEyes(RunContext context, string actor)
    {
        if (string.Equals(context.ExecutedByUserId, actor, StringComparison.Ordinal)) return FourEyesExecutorMessage;
        if (string.Equals(context.Last?.ActorUserId, actor, StringComparison.Ordinal)) return FourEyesRequesterMessage;
        return null;
    }

    private async Task<QrActionResult> DeniedAsync(string message, string reason, string operation, RunContext context, CancellationToken ct)
    {
        if (securityLog is not null)
            await securityLog.TryRecordSecurityAsync(AuditActions.AccessDenied, AuditOutcomes.Denied, audit.UserId ?? "-",
                new Dictionary<string, object?>
                {
                    ["reason"] = reason,
                    ["operation"] = operation,
                    ["studyId"] = context.StudyId,
                    ["runId"] = context.RunId,
                    ["sequence"] = context.LastSequence
                }, ct: CancellationToken.None);
        logger.LogInformation("Tu choi thao tac tem QR {Operation} cho run {RunId}: {Reason}.", operation, context.RunId, reason);
        return new(QrActionStatus.Forbidden, message);
    }

    private QrActionResult NotEligible(Evaluation evaluation, string stage, RunContext context)
    {
        // AC-QR-06: không ghi dòng nào; chỉ log.
        logger.LogInformation("Tem QR khong du dieu kien ({Stage}) cho run {RunId}: {RuleCodes}.", stage, context.RunId,
            string.Join(",", evaluation.Codes));
        var code = evaluation.Codes.Contains(QrRuleCodes.RunMismatch) ? QrActionStatus.NotFound : QrActionStatus.NotAllowed;
        return new(code, NotEligibleMessage) { RuleCodes = evaluation.Codes, Reasons = evaluation.Reasons };
    }

    private static QrActionResult NotFound() =>
        new(QrActionStatus.NotFound, NotFoundMessage) { RuleCodes = [QrRuleCodes.RunMismatch], Reasons = [QrRuleCodes.Describe(QrRuleCodes.RunMismatch)] };

    private static QrActionResult Changed() => new(QrActionStatus.Changed, ChangedMessage);

    private static QrActionResult StateNotAllowed(QrApprovalState state, string operation) =>
        new(QrActionStatus.NotAllowed, $"Không thể {operation} khi trạng thái phê duyệt là \"{StateText(state)}\".");

    public static string StateText(QrApprovalState state) => state switch
    {
        QrApprovalState.None => "Chưa đề nghị",
        QrApprovalState.Requested => "Chờ phê duyệt",
        QrApprovalState.Withdrawn => "Đã rút đề nghị",
        QrApprovalState.Approved => "Đã phê duyệt",
        QrApprovalState.Rejected => "Bị từ chối",
        QrApprovalState.Revoked => "Đã thu hồi phê duyệt",
        _ => state.ToString()
    };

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

    private static QrApprovalEventSummary? Summary(QrApprovalEvent? e) => e is null
        ? null
        : new(e.Sequence, e.Action, e.ActorUserId, e.ActorUserName, e.OccurredAtUtc, e.Reason, e.ConditionalReason);

    private static string Kind(StudyType type) => type == StudyType.Grr ? "GRR" : "ARR";

    /// <summary>
    /// Lý do người dùng nhập: bỏ khoảng trắng đầu/cuối; độ dài tính theo phần tử văn bản (chữ có dấu tổ hợp tính một ký tự); tối đa
    /// <see cref="QrOptions.ReasonMaxLength"/> ký tự UTF-16 (cột CSDL); cấm ký tự điều khiển trừ xuống dòng và tab. <paramref name="min"/> = 0:
    /// chỉ kiểm dạng (giá trị rỗng hợp lệ).
    /// </summary>
    internal static string? ReasonError(string? input, int min, out string normalized)
    {
        normalized = (input ?? "").Trim();
        if (normalized.Length > QrOptions.ReasonMaxLength)
            return $"Lý do không được dài quá {QrOptions.ReasonMaxLength.ToString(CultureInfo.InvariantCulture)} ký tự.";
        if (normalized.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')) ||
            normalized.Any(c => char.IsSurrogate(c)) && !IsWellFormedUtf16(normalized))
            return "Lý do chứa ký tự không hợp lệ.";
        if (new StringInfo(normalized).LengthInTextElements < min)
            return $"Lý do phải có ít nhất {min.ToString(CultureInfo.InvariantCulture)} ký tự.";
        return null;
    }

    private static bool IsWellFormedUtf16(string value)
    {
        for (var i = 0; i < value.Length; i++)
        {
            if (char.IsHighSurrogate(value[i]))
            {
                if (i + 1 >= value.Length || !char.IsLowSurrogate(value[i + 1])) return false;
                i++;
            }
            else if (char.IsLowSurrogate(value[i])) return false;
        }
        return true;
    }
}
