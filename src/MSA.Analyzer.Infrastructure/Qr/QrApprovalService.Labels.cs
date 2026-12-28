using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using MSA.Analyzer.Core.Auditing;
using MSA.Analyzer.Core.Qr;
using MSA.Analyzer.Infrastructure.Auditing;
using MSA.Analyzer.Infrastructure.Entities;
using MSA.Analyzer.Infrastructure.Services;

namespace MSA.Analyzer.Infrastructure.Qr;

/// <summary>
/// TASK-046 (SPEC-QR-PRINT v1.1 §3.5, §3.6, §7; ADR-007 §29.3; AC-QR-17, 18, 22, 29): in lại (tem mới thay tem cũ), thu hồi tem, thu hồi phê duyệt.
/// Ba pha như phần phê duyệt; đánh giá, mã tem, bản chụp nội dung dựng trước giao dịch ghi. Mọi bảng chỉ thêm: tem cũ không bị sửa.
/// </summary>
public sealed partial class QrApprovalService
{
    public static readonly TimeSpan ReprintUserWindow = TimeSpan.FromMinutes(60);
    public static readonly TimeSpan ReprintRunWindow = TimeSpan.FromHours(24);

    public const string LabelNotFoundMessage = "Không tìm thấy tem của lần phân tích này.";
    public const string ReprintNotAllowedMessage = "Không in lại được tem này.";
    public const string AlreadyRevokedMessage = "Tem này đã bị thu hồi trước đó.";

    /// <summary><c>LabelRevocations.Scope</c>.</summary>
    internal const string LabelScope = "Label";
    internal const string ApprovalScope = "Approval";

    public static string ReprintUserLimitMessage(int limit) =>
        $"Bạn đã in lại tem {limit.ToString(CultureInfo.InvariantCulture)} lần trong vòng một giờ, đạt giới hạn cho phép. Hãy chờ rồi thử lại.";

    public static string ReprintRunLimitMessage(int limit, DateTime availableAtUtc) =>
        $"Lần phân tích này đã được in lại {limit.ToString(CultureInfo.InvariantCulture)} lần trong 24 giờ, đạt giới hạn cho phép. " +
        $"In lại được tiếp từ {availableAtUtc.AddSeconds(1).ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture)} UTC. Tem hiện tại vẫn mở và tải được.";

    private sealed record LoadedLabel(QrRunContext Run, Label Label, LabelRevocation? Revocation, Label? Successor);

    private Task<LoadedLabel?> LoadLabelAsync(Guid studyId, Guid runId, Guid labelId, CancellationToken ct) =>
        AnalysisTransactions.ReadSnapshotAsync(db, async () =>
        {
            var run = await LoadAsync(studyId, runId, ct);
            if (run is null) return null;
            var label = await LabelsOf(run).AsNoTracking().SingleOrDefaultAsync(x => x.Id == labelId && x.StudyId == studyId, ct);
            return label is null ? null : new LoadedLabel(run, label,
                await db.LabelRevocations.AsNoTracking().SingleOrDefaultAsync(x => x.LabelId == labelId, ct),
                await db.Labels.AsNoTracking().SingleOrDefaultAsync(x => x.SupersedesLabelId == labelId, ct));
        }, ct);

    // ───────────────────────────── In lại ─────────────────────────────

    /// <summary>
    /// [SPEC] §3.5: từ tem đang hiệu lực <paramref name="labelId"/> tạo tem mới (mã mới, bản chụp nội dung mới, cùng lần phê duyệt); tem cũ thành
    /// "Đã thay thế". Quyền <c>qr.print</c> (kiểm ở tầng Web). Hai giới hạn đếm trên bảng <c>Labels</c> trong giao dịch ghi.
    /// </summary>
    public async Task<QrActionResult> ReprintAsync(Guid studyId, Guid runId, Guid labelId, string? reason, CancellationToken ct)
    {
        if (audit.UserId is not { } actor) return new(QrActionStatus.Forbidden, NoUserMessage);
        if (ReasonError(reason, options.ReprintReasonMinLength, out var text) is { } error) return new(QrActionStatus.Invalid, error);
        var loaded = await LoadLabelAsync(studyId, runId, labelId, ct);
        if (loaded is null) return new(QrActionStatus.NotFound, LabelNotFoundMessage);
        var (context, old) = (loaded.Run, loaded.Label);
        // Bản chụp của tem cũ không cần đọc được: tem mới có bản chụp mới.
        var check = evaluator.CheckLabel(old, context, loaded.Revocation is not null, loaded.Successor is not null, contentRequired: false);
        if (check.Codes.Count > 0 || check.Evaluation is not { } evaluation)
        {
            logger.LogInformation("Tu choi in lai tem {LabelId}, run {RunId}: {RuleCodes}.", labelId, runId, string.Join(",", check.Codes));
            return new(QrActionStatus.NotAllowed, ReprintNotAllowedMessage) { RuleCodes = check.Codes, Reasons = check.Reasons };
        }
        await Hook("evaluated");

        // Pha 2. Ngày phê duyệt và tiền tố số tem theo lần phê duyệt đang hiệu lực ([SPEC] §4.2), không theo ngày in lại.
        var now = clock.GetUtcNow();
        var zone = clock.LocalTimeZone;
        var approvedAt = new DateTimeOffset(DateTime.SpecifyKind(context.Last!.OccurredAtUtc, DateTimeKind.Utc));
        var decision = Decision(context, evaluation, QrEligibilityDecision.StageReprint, now.UtcDateTime, actor);
        var content = LabelContentBuilder.BuildGrr(context.StudyCode, runId, context.ExecutedAtUtc, approvedAt, zone, evaluation.Result.Outcome,
            evaluation.Grr?.GrrRatio, evaluation.Grr?.NdcInteger, evaluation.Grr?.ToleranceRatio);
        var prefix = LabelContentBuilder.DisplayNumberPrefix(approvedAt, zone);
        var newId = Guid.NewGuid();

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
                    if (await db.LabelRevocations.AsNoTracking().AnyAsync(x => x.LabelId == labelId, ct) ||
                        await db.Labels.AsNoTracking().AnyAsync(x => x.SupersedesLabelId == labelId, ct)) return Changed();
                    if (await ReprintLimitAsync(actor, context, now.UtcDateTime, ct) is { } limited) return limited;
                    displayNumber = LabelContentBuilder.DisplayNumber(prefix,
                        await db.Labels.AsNoTracking().CountAsync(x => x.DisplayNumber.StartsWith(prefix), ct) + 1);
                    db.QrEligibilityDecisions.Add(decision);
                    db.Labels.Add(new Label
                    {
                        Id = newId, StudyId = studyId, GrrRunId = old.GrrRunId, ArrRunId = old.ArrRunId, LookupCode = code, DisplayNumber = displayNumber,
                        ApprovalEventId = old.ApprovalEventId, EligibilityDecisionId = decision.Id, Outcome = evaluation.Result.Outcome.ToString(),
                        ResultText = content.ResultText, ContentJson = content.ContentJson, TemplateVersion = Label.WebTemplateVersion,
                        QrPayload = payload, SupersedesLabelId = labelId, CreatedAtUtc = now.UtcDateTime, CreatedByUserId = actor
                    });
                    audit.Add(db, AuditActions.LabelReprint, studyId, runId, details: new
                    {
                        labelId = newId, displayNumber, supersedesLabelId = labelId, supersedesDisplayNumber = old.DisplayNumber,
                        outcome = evaluation.Result.Outcome.ToString(), ruleCodes = evaluation.Codes, decisionId = decision.Id,
                        approvalEventId = old.ApprovalEventId, reason = text
                    });
                    // Mã tem chỉ ghi ở Label.Create ([SPEC] §7).
                    audit.Add(db, AuditActions.LabelCreate, studyId, runId, details: new
                    {
                        labelId = newId, displayNumber, lookupCode = code, approvalEventId = old.ApprovalEventId, templateVersion = Label.WebTemplateVersion
                    });
                    return new QrActionResult(QrActionStatus.Success, $"Đã tạo tem {displayNumber} thay cho tem {old.DisplayNumber}. Hãy gỡ tem cũ.")
                    {
                        RuleCodes = evaluation.Codes, LabelId = newId, DisplayNumber = displayNumber
                    };
                }, requireRequester: null, ct, retryOnCodeClash: attempt == 1 ? code : null);
                if (result.Succeeded)
                    logger.LogInformation(
                        "Tao tem QR (in lai, thay {OldDisplayNumber}): LabelId {LabelId}, so tem {DisplayNumber}, ma tem {LookupCode}, RunId {RunId}, Study {StudyCode}, luc {CreatedAtUtc:O}.",
                        old.DisplayNumber, newId, displayNumber, code, runId, context.StudyCode, now.UtcDateTime);
                return result;
            }
            catch (LookupCodeClashException) when (attempt == 1)
            {
                logger.LogWarning("Ma tem trung khi in lai tem cho run {RunId}; thu lai mot lan voi ma moi.", runId);
            }
        }
    }

    /// <summary>
    /// [SPEC] §3.5, PO-QR-22: chạy trong giao dịch ghi. Tem in lại là tem có <c>SupersedesLabelId</c>. Giới hạn theo người → 429; theo run → thông báo
    /// nghiệp vụ (409). Vượt cả hai thì báo giới hạn theo run, vì chờ hết một giờ vẫn chưa in lại được.
    /// </summary>
    private async Task<QrActionResult?> ReprintLimitAsync(string actor, QrRunContext context, DateTime now, CancellationToken ct)
    {
        var runSince = now - ReprintRunWindow;
        var ofRun = await LabelsOf(context).AsNoTracking().Where(x => x.SupersedesLabelId != null && x.CreatedAtUtc > runSince)
            .OrderByDescending(x => x.CreatedAtUtc).Select(x => x.CreatedAtUtc).Take(options.ReprintMaxPerRunPerDay).ToListAsync(ct);
        if (ofRun.Count >= options.ReprintMaxPerRunPerDay)
            return new(QrActionStatus.NotAllowed, ReprintRunLimitMessage(options.ReprintMaxPerRunPerDay, ofRun[^1] + ReprintRunWindow));
        var userSince = now - ReprintUserWindow;
        var ofUser = await db.Labels.AsNoTracking().Where(x => x.SupersedesLabelId != null && x.CreatedByUserId == actor && x.CreatedAtUtc > userSince)
            .OrderByDescending(x => x.CreatedAtUtc).Select(x => x.CreatedAtUtc).Take(options.ReprintMaxPerUserPerHour).ToListAsync(ct);
        return ofUser.Count >= options.ReprintMaxPerUserPerHour
            ? new(QrActionStatus.RateLimited, ReprintUserLimitMessage(options.ReprintMaxPerUserPerHour)) { RetryAfter = ofUser[^1] + ReprintUserWindow - now }
            : null;
    }

    // ───────────────────────────── Thu hồi tem ─────────────────────────────

    /// <summary>
    /// [SPEC] §3.6: thu hồi một tem (kể cả tem đã thay thế, vì tem giấy cũ có thể còn dán). Quyền <c>qr.revoke</c>. Không cần kết quả còn đủ điều kiện:
    /// Study lưu trữ hoặc run lịch sử vẫn thu hồi được.
    /// </summary>
    public async Task<QrActionResult> RevokeLabelAsync(Guid studyId, Guid runId, Guid labelId, string? reason, CancellationToken ct)
    {
        if (audit.UserId is not { } actor) return new(QrActionStatus.Forbidden, NoUserMessage);
        if (ReasonError(reason, options.ReasonMinLength, out var text) is { } error) return new(QrActionStatus.Invalid, error);
        var loaded = await LoadLabelAsync(studyId, runId, labelId, ct);
        if (loaded is null) return new(QrActionStatus.NotFound, LabelNotFoundMessage);
        if (loaded.Revocation is not null)
            return new(QrActionStatus.NotAllowed, AlreadyRevokedMessage)
            {
                RuleCodes = [QrRuleCodes.ProcessLabelRevoked], Reasons = [QrRuleCodes.Describe(QrRuleCodes.ProcessLabelRevoked)]
            };
        await Hook("evaluated");
        var now = clock.GetUtcNow().UtcDateTime;
        var row = new LabelRevocation
        {
            Id = Guid.NewGuid(), LabelId = labelId, Scope = LabelScope, Reason = text, RevokedByUserId = actor, RevokedAtUtc = now
        };
        await Hook("prepared");
        var result = await WriteAsync(loaded.Run, async () =>
        {
            // Tem vừa được in lại: người thu hồi đang nhìn trang cũ và tem mới vẫn hiệu lực → bắt tải lại thay vì báo thành công.
            if (await db.LabelRevocations.AsNoTracking().AnyAsync(x => x.LabelId == labelId, ct) ||
                await db.Labels.AsNoTracking().Where(x => x.SupersedesLabelId == labelId).Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct) != loaded.Successor?.Id)
                return Changed();
            db.LabelRevocations.Add(row);
            audit.Add(db, AuditActions.LabelRevoke, studyId, runId, details: new
            {
                labelId, displayNumber = loaded.Label.DisplayNumber, approvalEventId = loaded.Label.ApprovalEventId, reason = text
            });
            return new QrActionResult(QrActionStatus.Success, $"Đã thu hồi tem {loaded.Label.DisplayNumber}. Hãy gỡ tem đã dán.")
            {
                LabelId = labelId, DisplayNumber = loaded.Label.DisplayNumber
            };
        }, requireRequester: null, ct, compareStudyData: false);
        if (result.Succeeded)
            logger.LogInformation("Thu hoi tem QR: LabelId {LabelId}, so tem {DisplayNumber}, RunId {RunId}, luc {RevokedAtUtc:O}.",
                labelId, loaded.Label.DisplayNumber, runId, now);
        return result;
    }

    // ───────────────────────────── Thu hồi phê duyệt ─────────────────────────────

    /// <summary>
    /// [SPEC] §3.2, §3.6: Đã phê duyệt → Đã thu hồi, kèm mọi tem chưa thu hồi của lần phê duyệt đó trong một giao dịch. Danh sách tem đọc trong giao dịch
    /// ghi, nên tem in lại vừa tạo cũng bị thu hồi. Quyền <c>qr.revoke</c>.
    /// </summary>
    public async Task<QrActionResult> RevokeApprovalAsync(Guid studyId, Guid runId, int expectedSequence, string? reason, CancellationToken ct)
    {
        if (audit.UserId is not { } actor) return new(QrActionStatus.Forbidden, NoUserMessage);
        if (ReasonError(reason, options.ReasonMinLength, out var text) is { } error) return new(QrActionStatus.Invalid, error);
        var context = await AnalysisTransactions.ReadSnapshotAsync(db, () => LoadAsync(studyId, runId, ct), ct);
        if (context is null) return NotFound();
        if (context.LastSequence != expectedSequence) return Changed();
        if (context.Last is not { Action: QrApprovalEvent.Approved } approval) return StateNotAllowed(context.State, "thu hồi phê duyệt");
        await Hook("evaluated");
        var now = clock.GetUtcNow().UtcDateTime;
        var revoked = Event(context, QrApprovalEvent.Revoked, now, actor, null, null, reason: text);
        await Hook("prepared");
        var count = 0;
        var result = await WriteAsync(context, async () =>
        {
            var labels = await db.Labels.AsNoTracking()
                .Where(x => x.ApprovalEventId == approval.Id && !db.LabelRevocations.Any(r => r.LabelId == x.Id))
                .OrderBy(x => x.CreatedAtUtc).Select(x => new { x.Id, x.DisplayNumber }).ToListAsync(ct);
            count = labels.Count;
            db.QrApprovalEvents.Add(revoked);
            db.LabelRevocations.AddRange(labels.Select(x => new LabelRevocation
            {
                Id = Guid.NewGuid(), LabelId = x.Id, Scope = ApprovalScope, ApprovalEventId = revoked.Id, Reason = text, RevokedByUserId = actor, RevokedAtUtc = now
            }));
            audit.Add(db, AuditActions.QrApprovalRevoke, studyId, runId, details: new
            {
                kind = Kind(context.Type), sequence = context.LastSequence + 1, approvalEventId = approval.Id, reason = text,
                labels = labels.Select(x => new { labelId = x.Id, displayNumber = x.DisplayNumber }).ToArray()
            });
            return new QrActionResult(QrActionStatus.Success,
                $"Đã thu hồi phê duyệt và {count.ToString(CultureInfo.InvariantCulture)} tem của lần phê duyệt này. Hãy gỡ các tem đã dán.");
        }, requireRequester: null, ct, compareStudyData: false);
        if (result.Succeeded)
            logger.LogInformation("Thu hoi phe duyet tem QR: RunId {RunId}, {LabelCount} tem, luc {RevokedAtUtc:O}.", runId, count, now);
        return result;
    }
}
