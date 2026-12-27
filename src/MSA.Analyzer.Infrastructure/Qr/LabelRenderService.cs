using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MSA.Analyzer.Core.Auditing;
using MSA.Analyzer.Core.Qr;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Auditing;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Entities;
using MSA.Analyzer.Infrastructure.Services;

namespace MSA.Analyzer.Infrastructure.Qr;

/// <summary>Dữ liệu để dựng tem ([SPEC] §3.4: chỉ từ ba cột bất biến của tem, không đọc lại số liệu của run).</summary>
public sealed record LabelRenderSource(Guid LabelId, string DisplayNumber, string QrPayload, GrrLabelContent Content, QrLabelOptions Label);

/// <summary>Kết quả mở/tải tem. <see cref="Content"/> chỉ có khi <see cref="Succeeded"/>.</summary>
public sealed record LabelRenderResult<T>(QrActionStatus Status, string Message) where T : class
{
    public IReadOnlyList<string> RuleCodes { get; init; } = [];
    public IReadOnlyList<string> Reasons { get; init; } = [];
    /// <summary>Study và run của tem (để quay về trang Kết quả); null khi không có tem.</summary>
    public Guid? StudyId { get; init; }
    public Guid? RunId { get; init; }
    public LabelRenderSource? Source { get; init; }
    public T? Content { get; init; }
    /// <summary>Với <see cref="QrActionStatus.RateLimited"/>: thời gian tới lúc được mở/tải tiếp.</summary>
    public TimeSpan? RetryAfter { get; init; }
    public bool Succeeded => Status == QrActionStatus.Success;
}

/// <summary>
/// TASK-045 (SPEC-QR-PRINT v1.1 §3.3, §3.4; ADR-007 §29.2, §29.4; AC-QR-23, 41, 17, 22): mở trang tem hoặc tải PDF tem theo <c>LabelId</c>.
/// <list type="number">
/// <item>Pha 1 — giao dịch đọc trì hoãn: tem, thu hồi, tem thay thế, Study, run, sự kiện phê duyệt cuối. Ngoài giao dịch: đánh giá lại bằng
/// <see cref="QrRunEvaluator"/>. Không còn cho phép → mã quy tắc và lý do, 0 dòng, không dựng nội dung.</item>
/// <item>Pha 2 — ngoài giao dịch và ngoài cổng ghi: gọi hàm dựng của tầng Web (QR, SVG, PDF) trong bộ nhớ. Lỗi dựng → ngoại lệ, chưa ghi gì.</item>
/// <item>Pha 3 — giao dịch ghi ngắn: so lại Study, run, sự kiện phê duyệt, thu hồi, thay thế; đếm số lần mở/tải của người này trong 60 phút;
/// ghi một <c>LabelRenderEvents</c> và một <c>AuditEvents</c> <c>Label.Render</c>; commit. Nội dung chỉ trả sau commit.</item>
/// </list>
/// Không ghi <c>AnalysisStudies</c> hay bảng run (AC-QR-11). Tiêu chí <c>Qr:Criteria:*</c> cố định trong một tiến trình nên pha 3 không so lại
/// dấu vân tay cấu hình.
/// </summary>
public sealed class LabelRenderService
{
    public static readonly TimeSpan LimitWindow = TimeSpan.FromMinutes(60);

    public const string NotFoundMessage = "Không tìm thấy tem.";
    public const string NotAllowedMessage = "Không mở hoặc tải được tem này.";
    public const string NoUserMessage = "Cần đăng nhập để mở hoặc tải tem.";
    public const string UnreadableContentMessage = "Bản chụp nội dung của tem không đọc được.";

    private readonly AnalyzerDbContext db;
    private readonly QrRunEvaluator evaluator;
    private readonly QrOptions options;
    private readonly AuditTrail audit;
    private readonly TimeProvider clock;
    private readonly ILogger<LabelRenderService> logger;

    public LabelRenderService(AnalyzerDbContext db, QrEligibilityService eligibility, QrOptions options, AuditTrail audit,
        TimeProvider? clock = null, ILogger<LabelRenderService>? logger = null)
    {
        this.db = db;
        this.options = options;
        this.audit = audit;
        this.clock = clock ?? TimeProvider.System;
        this.logger = logger ?? NullLogger<LabelRenderService>.Instance;
        evaluator = new QrRunEvaluator(db, eligibility, this.logger);
    }

    /// <summary>Chỉ cho test: ranh giới pha (<c>"evaluated"</c>, <c>"prepared"</c>, <c>"write"</c>, <c>"before-commit"</c>).</summary>
    internal Func<string, Task>? PhaseHook { get; set; }

    public static string LimitMessage(int limit) =>
        $"Bạn đã mở hoặc tải tem {limit.ToString(CultureInfo.InvariantCulture)} lần trong vòng một giờ, đạt giới hạn cho phép. Hãy chờ rồi thử lại.";

    /// <summary>Study và run của tem, để GET tới đường mở tem quay về trang Kết quả (chỉ đọc, không có nội dung tem).</summary>
    public async Task<(Guid StudyId, Guid RunId)?> LocateAsync(Guid labelId, CancellationToken ct)
    {
        var row = await db.Labels.AsNoTracking().Where(x => x.Id == labelId).Select(x => new { x.StudyId, x.GrrRunId, x.ArrRunId }).SingleOrDefaultAsync(ct);
        return row is null ? null : (row.StudyId, (row.GrrRunId ?? row.ArrRunId)!.Value);
    }

    private sealed record Loaded(Label Label, QrRunContext? Run, bool Revoked, bool Superseded);

    /// <param name="labelId">Tem cần mở.</param>
    /// <param name="format">Một trong <see cref="LabelRenderEvent.Formats"/>.</param>
    /// <param name="render">Dựng nội dung trong bộ nhớ (pha 2). Không được ghi tệp hay gọi mạng (AC-QR-43).</param>
    /// <param name="ct">Hủy.</param>
    public async Task<LabelRenderResult<T>> RenderAsync<T>(Guid labelId, string format, Func<LabelRenderSource, T> render, CancellationToken ct)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(render);
        if (!LabelRenderEvent.Formats.Contains(format, StringComparer.Ordinal)) throw new ArgumentOutOfRangeException(nameof(format), format, null);
        if (audit.UserId is not { } actor) return new(QrActionStatus.Forbidden, NoUserMessage);

        // Pha 1
        var loaded = await AnalysisTransactions.ReadSnapshotAsync(db, async () =>
        {
            var row = await db.Labels.AsNoTracking().SingleOrDefaultAsync(x => x.Id == labelId, ct);
            return row is null ? null : new Loaded(row, await evaluator.LoadAsync(row.StudyId, RunIdOf(row), ct),
                await db.LabelRevocations.AsNoTracking().AnyAsync(x => x.LabelId == labelId, ct),
                await db.Labels.AsNoTracking().AnyAsync(x => x.SupersedesLabelId == labelId, ct));
        }, ct);
        if (loaded is null) return new(QrActionStatus.NotFound, NotFoundMessage);
        var label = loaded.Label;
        LabelRenderResult<T> Result(QrActionStatus status, string message) => new(status, message) { StudyId = label.StudyId, RunId = RunIdOf(label) };

        var check = Check(loaded);
        if (check.Codes.Count > 0 || check.Evaluation is not { } evaluation || check.Content is not { } content || loaded.Run is not { } run)
        {
            // [SPEC] §7: thao tác bị từ chối vì không đủ điều kiện không ghi dòng (chỉ log).
            logger.LogInformation("Tu choi mo/tai tem {LabelId} ({Format}), run {RunId}: {RuleCodes}.", labelId, format, RunIdOf(label),
                string.Join(",", check.Codes));
            return Result(QrActionStatus.NotAllowed, NotAllowedMessage) with { RuleCodes = check.Codes, Reasons = check.Reasons };
        }
        await Hook("evaluated");

        // Pha 2
        var source = new LabelRenderSource(label.Id, label.DisplayNumber, label.QrPayload, content, options.Label);
        var rendered = render(source);
        await Hook("prepared");

        // Pha 3
        db.ChangeTracker.Clear();
        DateTime renderedAt;
        await using (var transaction = await db.BeginWriteTransactionAsync(ct))
        {
            if (!await UnchangedAsync(label, run, ct)) return Result(QrActionStatus.Changed, QrApprovalService.ChangedMessage);
            renderedAt = clock.GetUtcNow().UtcDateTime;
            var since = renderedAt - LimitWindow;
            var limit = options.Label.RenderMaxPerUserPerHour;
            var recent = await db.LabelRenderEvents.AsNoTracking().Where(x => x.RenderedByUserId == actor && x.RenderedAtUtc > since)
                .OrderByDescending(x => x.RenderedAtUtc).Select(x => x.RenderedAtUtc).Take(limit).ToListAsync(ct);
            if (recent.Count >= limit)
                return Result(QrActionStatus.RateLimited, LimitMessage(limit)) with { RetryAfter = recent[^1] + LimitWindow - renderedAt };
            db.LabelRenderEvents.Add(new LabelRenderEvent
            {
                Id = Guid.NewGuid(), LabelId = label.Id, Format = format, RenderedByUserId = actor,
                RenderedByUserName = AuditTrail.Truncate(audit.UserName, QrApprovalEvent.UserNameMaxLength) ?? "", RenderedAtUtc = renderedAt,
                EligibilityOutcome = evaluation.Result.Outcome.ToString(), CriteriaVersion = evaluation.Result.CriteriaVersion,
                ConfigFingerprint = evaluation.Result.ConfigFingerprint, LabelWidthMm = options.Label.WidthMm, LabelHeightMm = options.Label.HeightMm,
                CorrelationId = AuditTrail.Truncate(audit.CorrelationId, QrApprovalEvent.CorrelationIdMaxLength) ?? "-"
            });
            // Mã tem chỉ ghi ở Label.Create ([SPEC] §7); không có giá trị đo hay nội dung tem.
            audit.Add(db, AuditActions.LabelRender, label.StudyId, RunIdOf(label), details: new
            {
                labelId = label.Id, displayNumber = label.DisplayNumber, format, outcome = evaluation.Result.Outcome.ToString(),
                ruleCodes = evaluation.Codes, widthMm = options.Label.WidthMm, heightMm = options.Label.HeightMm
            });
            await Hook("write");
            await db.SaveChangesAsync(ct);
            await Hook("before-commit");
            await transaction.CommitAsync(ct);
        }
        // ADR-007 §29.4: đối chiếu sau khôi phục; ghi sau commit.
        logger.LogInformation(
            "Mo/tai tem QR: LabelId {LabelId}, so tem {DisplayNumber}, ma tem {LookupCode}, RunId {RunId}, Study {StudyCode}, dang {Format}, luc {RenderedAtUtc:O}.",
            label.Id, label.DisplayNumber, label.LookupCode, RunIdOf(label), run.StudyCode, format, renderedAt);
        return Result(QrActionStatus.Success, "") with { Source = source, Content = rendered };
    }

    private static Guid RunIdOf(Label label) => (label.GrrRunId ?? label.ArrRunId)!.Value;

    private sealed record CheckResult(List<string> Codes, List<string> Reasons, QrRunEvaluation? Evaluation, GrrLabelContent? Content);

    /// <summary>[SPEC] §3.3: các lý do không cho mở/tải (rỗng = cho phép). Quy tắc quy trình của tem trước, rồi hàm quyết định.</summary>
    private CheckResult Check(Loaded loaded)
    {
        var codes = new List<string>();
        var reasons = new List<string>();
        void Refuse(string code, string? reason = null)
        {
            codes.Add(code);
            reasons.Add(reason ?? QrRuleCodes.Describe(code));
        }
        if (loaded.Revoked) Refuse(QrRuleCodes.ProcessLabelRevoked);
        if (loaded.Superseded) Refuse(QrRuleCodes.ProcessLabelSuperseded);
        if (loaded.Run is not { } run)
        {
            Refuse(QrRuleCodes.RunMismatch);
            return new(codes, reasons, null, null);
        }
        var approval = run.Last is { Action: QrApprovalEvent.Approved } last && last.Id == loaded.Label.ApprovalEventId ? last : null;
        if (approval is null) Refuse(QrRuleCodes.ProcessApprovalNotInForce);
        var evaluation = evaluator.Evaluate(run);
        if (!evaluation.Allowed)
        {
            codes.AddRange(evaluation.Codes);
            reasons.AddRange(evaluation.Reasons);
        }
        else if (approval is not null && evaluation.Result.Outcome == QrEligibilityOutcome.RequiresConditionalApproval &&
                 string.IsNullOrWhiteSpace(approval.ConditionalReason))
            Refuse(QrRuleCodes.ProcessNoConditionalReason);
        // Bản đầu chỉ có tem GR&R (QR-PASS-CRITERIA §7.1).
        if (codes.Count == 0 && run.Type != StudyType.Grr) Refuse(QrRuleCodes.ArrSpecMissing, QrApprovalService.ArrLabelMessage);
        var content = LabelContentBuilder.ReadGrr(loaded.Label.ContentJson);
        if (codes.Count == 0 && content is null) Refuse(QrRuleCodes.Integrity, UnreadableContentMessage);
        return new(codes, reasons, evaluation, content);
    }

    /// <summary>Pha 3: mọi điều kiện của pha 1 có thể đổi do người khác ghi còn nguyên.</summary>
    private async Task<bool> UnchangedAsync(Label label, QrRunContext run, CancellationToken ct)
    {
        var study = await db.AnalysisStudies.AsNoTracking().Where(x => x.Id == run.StudyId)
            .Select(x => new { x.Type, x.IsArchived, x.ConcurrencyToken, x.AnalysisDataToken, x.AnalysisDataTokenBase }).SingleOrDefaultAsync(ct);
        if (study is null || study.Type != run.Type || study.IsArchived != run.IsArchived ||
            StudyTokens.Effective(study.ConcurrencyToken, study.AnalysisDataToken, study.AnalysisDataTokenBase) != run.EffectiveToken) return false;
        var last = await evaluator.EventsOf(run.Type, run.RunId).AsNoTracking().OrderByDescending(x => x.Sequence).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct);
        return last == label.ApprovalEventId &&
            !await db.LabelRevocations.AsNoTracking().AnyAsync(x => x.LabelId == label.Id, ct) &&
            !await db.Labels.AsNoTracking().AnyAsync(x => x.SupersedesLabelId == label.Id, ct);
    }

    private async Task Hook(string phase)
    {
        if (PhaseHook is { } hook) await hook(phase);
    }
}
