using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Core.Auditing;
using MSA.Analyzer.Core.GRR;
using MSA.Analyzer.Core.Qr;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Entities;
using MSA.Analyzer.Infrastructure.Qr;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Tests.DevFix031a;
using MSA.Analyzer.Tests.Task026;
using MSA.Analyzer.Tests.Task031;
using MSA.Analyzer.Tests.Task043;
using static MSA.Analyzer.Tests.Task044.QrSupport;

namespace MSA.Analyzer.Tests.Task044;

/// <summary>
/// TASK-044 (SPEC-QR-PRINT v1.1 §3.2, §3.8, §4, §7; ADR-007 §29.1): đề nghị, rút, phê duyệt, từ chối và tạo tem qua <see cref="QrApprovalService"/>
/// trên CSDL tạm có cổng ghi bật và bộ canh lệnh ghi ở chế độ ném lỗi (mọi ghi phải qua cổng).
/// AC-QR-06..12, AC-QR-17 (phần phê duyệt), AC-QR-22 (phần phê duyệt).
/// </summary>
public sealed class QrApprovalServiceTests
{
    // ───────────── AC-QR-06: đề nghị bị từ chối → 0 dòng ─────────────

    public static TheoryData<string> NotAllowedCases => ["Failed", "NotEvaluated", "Historical", "Archived", "Algorithm10", "NoExecutor", "Tolerance", "Conditional"];

    [Theory]
    [MemberData(nameof(NotAllowedCases))]
    public async Task Request_NotAllowedRun_ReturnsReasons_AndWritesNothing(string kind)
    {
        await using var database = await GateDb.CreateAsync();
        var (studyId, runId) = kind switch
        {
            "Failed" => await SeedGrrAsync(database, "QR-F", QrEligibilityUnitTests.Grr(0.35, 6)),
            "NotEvaluated" => await SeedGrrAsync(database, "QR-NE", QrEligibilityUnitTests.Grr(null, 14)),
            "Historical" => await SeedGrrAsync(database, "QR-H", snapshotToken: Guid.NewGuid()),
            "Algorithm10" => await SeedGrrAsync(database, "QR-A", algorithmVersion: "crossed-random-effects-1.0"),
            "NoExecutor" => await SeedGrrAsync(database, "QR-X", executedBy: null),
            "Tolerance" => await SeedGrrAsync(database, "QR-T", QrEligibilityUnitTests.Grr(0.05, 20, 0.5)),
            "Conditional" => await SeedGrrAsync(database, "QR-C", QrEligibilityUnitTests.Grr(0.15, 8)),
            _ => await SeedGrrAsync(database, "QR-AR")
        };
        if (kind == "Archived")
            await using (var db = database.Context())
            {
                var token = (await db.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == studyId)).ConcurrencyToken;
                await new StudyService(db).ArchiveAsync(studyId, token);
            }
        var before = await CountsAsync(database);
        var studyBefore = await StudyAndRunsAsync(database);
        await using var context = database.Context();
        var result = await Service(database, context, Engineer).RequestAsync(studyId, runId, 0, default);
        Assert.Equal(QrActionStatus.NotAllowed, result.Status);
        Assert.Equal(QrApprovalService.NotEligibleMessage, result.Message);
        var expected = kind switch
        {
            "Failed" => new[] { QrRuleCodes.GrrFailed, "CLS-GRR-GT30" },
            "NotEvaluated" => [QrRuleCodes.GrrNotEvaluated, "CLS-NE-MISSING"],
            "Historical" => [QrRuleCodes.Historical],
            "Archived" => [QrRuleCodes.Archived],
            "Algorithm10" => [QrRuleCodes.Algorithm],
            "NoExecutor" => [QrRuleCodes.GrrPass, QrRuleCodes.ProcessNoExecutor],
            "Tolerance" => [QrRuleCodes.GrrToleranceAbove30],
            _ => [QrRuleCodes.GrrConditionalDisabled]
        };
        Assert.Equal(expected, result.RuleCodes);
        Assert.Equal(expected.Select(QrRuleCodes.Describe), result.Reasons);
        Assert.All(result.Reasons, r => Assert.DoesNotContain("?", r, StringComparison.Ordinal));
        if (kind == "NoExecutor")
            Assert.Equal("Lần phân tích này được tạo trước khi có đăng nhập nên không xác định được người chạy; không thể phê duyệt bốn mắt để tạo tem QR.",
                result.Reasons[^1]);
        Assert.Equal(before, await CountsAsync(database));
        Assert.Equal(studyBefore, await StudyAndRunsAsync(database));
    }

    [Fact]
    public async Task Request_ArrRun_DefaultCriteria_IsNotEvaluated_WritesNothing()
    {
        await using var database = await GateDb.CreateAsync();
        Guid studyId, runId;
        await using (var db = database.Context()) (studyId, runId) = await Task026Data.ArrWithRunAsync(db, "QR-ARR");
        var before = await CountsAsync(database);
        await using var context = database.Context();
        var result = await Service(database, context, Engineer).RequestAsync(studyId, runId, 0, default);
        Assert.Equal(QrActionStatus.NotAllowed, result.Status);
        Assert.Equal([QrRuleCodes.ArrSpecMissing, QrRuleCodes.ProcessNoExecutor], result.RuleCodes); // run AR&R mẫu không có người chạy
        Assert.Equal(before, await CountsAsync(database));
    }

    /// <summary>QS-43-4: run không thuộc Study hoặc khác loại → QR-C-RUN-MISMATCH (404), 0 dòng; nhánh còn lại không bao giờ được gọi.</summary>
    [Fact]
    public async Task Request_RunOfOtherStudyOrType_IsRunMismatch_NotFound()
    {
        await using var database = await GateDb.CreateAsync();
        var (grrStudy, grrRun) = await SeedGrrAsync(database, "QR-M1");
        var (otherStudy, _) = await SeedGrrAsync(database, "QR-M2");
        Guid arrStudy, arrRun;
        await using (var db = database.Context()) (arrStudy, arrRun) = await Task026Data.ArrWithRunAsync(db, "QR-M3");
        var before = await CountsAsync(database);
        await using var context = database.Context();
        var service = Service(database, context, Engineer, Eligibility());
        foreach (var (study, run) in new[] { (otherStudy, grrRun), (arrStudy, grrRun), (grrStudy, arrRun), (Guid.NewGuid(), grrRun), (grrStudy, Guid.NewGuid()) })
        {
            var result = await service.RequestAsync(study, run, 0, default);
            Assert.Equal(QrActionStatus.NotFound, result.Status);
            Assert.Equal([QrRuleCodes.RunMismatch], result.RuleCodes);
            Assert.Null(await service.GetPanelAsync(study, run, default));
        }
        Assert.Equal(before, await CountsAsync(database));
    }

    // ───────────── Đề nghị thành công ─────────────

    [Fact]
    public async Task Request_Eligible_WritesDecisionEventAndAudit_InOneTransaction_StudyAndRunsUnchanged()
    {
        await using var database = await GateDb.CreateAsync();
        var (studyId, runId) = await SeedGrrAsync(database, "QR-R");
        var studyBefore = await StudyAndRunsAsync(database);
        await using var context = database.Context();
        var result = await Service(database, context, Engineer).RequestAsync(studyId, runId, 0, default);
        Assert.True(result.Succeeded, result.Message);
        Assert.Equal("Đã gửi đề nghị phê duyệt tem QR.", result.Message);
        var counts = await CountsAsync(database);
        Assert.Equal((1L, 1L, 0L), (counts.Decisions, counts.Events, counts.Labels));
        await using var db = database.Context();
        var decision = await db.QrEligibilityDecisions.SingleAsync();
        Assert.Equal((QrEligibilityDecision.StageRequest, "Eligible", runId, (Guid?)null), (decision.Stage, decision.Outcome, decision.GrrRunId!.Value, decision.ArrRunId));
        Assert.Equal("[\"QR-G-PASS\"]", decision.RuleCodes);
        Assert.Equal(QrCriteriaFingerprint.CriteriaVersion, decision.CriteriaVersion);
        Assert.Equal(Eligibility().ConfigFingerprint, decision.ConfigFingerprint);
        Assert.Equal("{\"requireExecutor\":true,\"reasonMinLength\":10,\"conditionalReasonMinLength\":20}", decision.ProcessRules);
        using (var inputs = JsonDocument.Parse(decision.InputsJson))
        {
            Assert.Equal("GRR", inputs.RootElement.GetProperty("kind").GetString());
            Assert.Equal(0.05, inputs.RootElement.GetProperty("grrRatio").GetDouble());
            Assert.Equal(JsonValueKind.Null, inputs.RootElement.GetProperty("toleranceRatio").ValueKind);
            Assert.False(inputs.RootElement.GetProperty("toleranceUnrepresentable").GetBoolean());
            Assert.Equal(10, inputs.RootElement.GetProperty("parts").GetInt32());
        }
        Assert.Equal(Engineer, decision.EvaluatedByUserId);
        var e = await db.QrApprovalEvents.SingleAsync();
        Assert.Equal((1, QrApprovalEvent.Requested, Engineer, decision.Id, (Guid?)null), (e.Sequence, e.Action, e.ActorUserId, e.EligibilityDecisionId!.Value, e.RequestEventId));
        Assert.Equal("test-correlation", e.CorrelationId);
        var audit = await db.AuditEvents.Where(x => x.Action.StartsWith("Qr.") || x.Action.StartsWith("Label.")).ToListAsync();
        var request = Assert.Single(audit);
        Assert.Equal((AuditActions.QrApprovalRequest, AuditOutcomes.Success, (Guid?)runId, Engineer), (request.Action, request.Outcome, request.RunId, request.UserId));
        Assert.Equal(studyBefore, await StudyAndRunsAsync(database));

        // Đề nghị lại khi đang chờ: 409, 0 dòng.
        var again = await Service(database, context, Engineer).RequestAsync(studyId, runId, 1, default);
        Assert.Equal(QrActionStatus.NotAllowed, again.Status);
        Assert.Equal("Không thể đề nghị phê duyệt khi trạng thái phê duyệt là \"Chờ phê duyệt\".", again.Message);
        Assert.Equal(counts, await CountsAsync(database));
    }

    [Fact]
    public async Task StaleSequence_IsChanged_WritesNothing()
    {
        await using var database = await GateDb.CreateAsync();
        var (studyId, runId) = await SeedGrrAsync(database, "QR-SEQ");
        await using var context = database.Context();
        var stale = await Service(database, context, Engineer).RequestAsync(studyId, runId, 3, default);
        Assert.Equal((QrActionStatus.Changed, QrApprovalService.ChangedMessage), (stale.Status, stale.Message));
        Assert.Equal(0, (await CountsAsync(database)).Business);
        Assert.True((await Service(database, context, Engineer).RequestAsync(studyId, runId, 0, default)).Succeeded);
        var before = await CountsAsync(database);
        foreach (var call in new Func<QrApprovalService, Task<QrActionResult>>[]
        {
            s => s.ApproveAsync(studyId, runId, 0, null, default), s => s.RejectAsync(studyId, runId, 0, "Lý do đủ dài để từ chối", default),
            s => s.WithdrawAsync(studyId, runId, 0, default)
        })
            Assert.Equal(QrActionStatus.Changed, (await call(Service(database, context, Approver))).Status);
        Assert.Equal(before, await CountsAsync(database));
    }

    // ───────────── AC-QR-07: bốn mắt ─────────────

    [Fact]
    public async Task FourEyes_ApproverIsExecutorOrRequester_Forbidden_NoBusinessRows_OneAccessDenied()
    {
        await using var database = await GateDb.CreateAsync();
        var (studyId, runId) = await SeedGrrAsync(database, "QR-4E", executedBy: Engineer);
        await using var context = database.Context();
        Assert.True((await Service(database, context, Engineer2).RequestAsync(studyId, runId, 0, default)).Succeeded);
        foreach (var (actor, message) in new[] { (Engineer, QrApprovalService.FourEyesExecutorMessage), (Engineer2, QrApprovalService.FourEyesRequesterMessage) })
        foreach (var reject in new[] { false, true })
        {
            var before = await CountsAsync(database);
            var service = Service(database, context, actor);
            var result = reject
                ? await service.RejectAsync(studyId, runId, 1, "Lý do từ chối đủ dài", default)
                : await service.ApproveAsync(studyId, runId, 1, null, default);
            Assert.Equal((QrActionStatus.Forbidden, message), (result.Status, result.Message));
            var after = await CountsAsync(database);
            Assert.Equal(before.Business, after.Business);
            Assert.Equal(before.AuditSuccess, after.AuditSuccess);
            Assert.Equal(before.AuditDenied + 1, after.AuditDenied);
        }
        await using var db = database.Context();
        var denied = await db.AuditEvents.Where(x => x.Action == AuditActions.AccessDenied).OrderBy(x => x.OccurredAtUtc).ToListAsync();
        Assert.Equal(4, denied.Count);
        Assert.All(denied, d =>
        {
            Assert.Equal(AuditOutcomes.Denied, d.Outcome);
            Assert.Contains("\"reason\":\"QR-FOUR-EYES\"", d.Details, StringComparison.Ordinal);
            Assert.Contains(runId.ToString(), d.Details, StringComparison.Ordinal);
        });
        // Người thứ ba vẫn phê duyệt được.
        Assert.True((await Service(database, context, Approver).ApproveAsync(studyId, runId, 1, null, default)).Succeeded);
    }

    // ───────────── AC-QR-08, AC-QR-12, AC-QR-17: phê duyệt tạo tem ─────────────

    [Fact]
    public async Task Approve_Eligible_CreatesDecisionEventLabelAndTwoAuditEvents_StudyAndRunsUnchanged()
    {
        await using var database = await GateDb.CreateAsync();
        var executed = new DateTime(2026, 12, 26, 17, 30, 0, DateTimeKind.Utc); // 00:30 ngày 27/12/2026 giờ Việt Nam
        var (studyId, runId) = await SeedGrrAsync(database, "QR-OK-DAT", executedAtUtc: executed);
        var studyBefore = await StudyAndRunsAsync(database);
        var logger = new CapturingLogger<QrApprovalService>();
        await using (var db = database.Context())
            Assert.True((await Service(database, db, Engineer2).RequestAsync(studyId, runId, 0, default)).Succeeded);
        var approvedAt = new DateTimeOffset(2026, 12, 27, 1, 15, 0, TimeSpan.Zero);
        QrActionResult result;
        await using (var db = database.Context())
            result = await Service(database, db, Approver, clock: new Clock(approvedAt), logger: logger).ApproveAsync(studyId, runId, 1, "bỏ qua khi Eligible", default);
        Assert.True(result.Succeeded, result.Message);
        Assert.Equal("QR-20261227-0001", result.DisplayNumber);
        Assert.Equal("Đã phê duyệt và tạo tem QR-20261227-0001.", result.Message);

        await using var check = database.Context();
        var decisions = await check.QrEligibilityDecisions.OrderBy(x => x.EvaluatedAtUtc).ThenBy(x => x.Stage).ToListAsync();
        Assert.Equal([QrEligibilityDecision.StageApprove, QrEligibilityDecision.StageRequest], decisions.Select(x => x.Stage).Order(StringComparer.Ordinal));
        var approveDecision = decisions.Single(x => x.Stage == QrEligibilityDecision.StageApprove);
        var events = await check.QrApprovalEvents.OrderBy(x => x.Sequence).ToListAsync();
        Assert.Equal([QrApprovalEvent.Requested, QrApprovalEvent.Approved], events.Select(x => x.Action));
        var approved = events[1];
        Assert.Equal((2, Approver, events[0].Id, approveDecision.Id, (string?)null), (approved.Sequence, approved.ActorUserId, approved.RequestEventId!.Value,
            approved.EligibilityDecisionId!.Value, approved.ConditionalReason));
        Assert.Equal(approvedAt.UtcDateTime, approved.OccurredAtUtc);
        var label = await check.Labels.SingleAsync();
        Assert.Equal(result.LabelId, label.Id);
        Assert.True(QrLabelCode.IsWellFormed(label.LookupCode));
        Assert.Equal((studyId, (Guid?)runId, (Guid?)null, approved.Id, approveDecision.Id), (label.StudyId, label.GrrRunId, label.ArrRunId, label.ApprovalEventId, label.EligibilityDecisionId));
        Assert.Equal(("Eligible", "ĐẠT", "web-v1", (Guid?)null, Approver), (label.Outcome, label.ResultText, label.TemplateVersion, label.SupersedesLabelId, label.CreatedByUserId));
        Assert.Equal("QR-20261227-0001", label.DisplayNumber);
        // URL tra cứu = Qr:PublicBaseUrl + "/q/" + mã, viết hoa toàn bộ (QR alphanumeric).
        Assert.Equal(("https://msa.nhamay.local/q/" + label.LookupCode).ToUpperInvariant(), label.QrPayload);
        Assert.Equal("HTTPS://MSA.NHAMAY.LOCAL/Q/" + label.LookupCode, label.QrPayload);
        using (var content = JsonDocument.Parse(label.ContentJson))
        {
            var root = content.RootElement;
            Assert.Equal("web-v1", root.GetProperty("templateVersion").GetString());
            Assert.Equal("MSA GR&R", root.GetProperty("title").GetString());
            Assert.Equal("ĐẠT", root.GetProperty("resultText").GetString());
            Assert.Equal("QR-OK-DAT", root.GetProperty("studyCode").GetString());
            Assert.Equal(runId.ToString("D")[..8], root.GetProperty("run").GetString());
            Assert.Equal("27/12/2026", root.GetProperty("analysisDate").GetString());
            Assert.Equal("27/12/2026", root.GetProperty("approvalDate").GetString());
            Assert.Equal((0.05).ToString("P4", System.Globalization.CultureInfo.GetCultureInfo("vi-VN")), root.GetProperty("grrPercent").GetString());
            Assert.Equal("20", root.GetProperty("ndc").GetString());
            Assert.Equal("N/A", root.GetProperty("tolerancePercent").GetString());
            Assert.Equal("UTC+7", root.GetProperty("timeZone").GetString()); // TASK-045 (OBS-5)
            Assert.Equal(11, root.EnumerateObject().Count());
        }
        Assert.Contains("ĐẠT", label.ContentJson, StringComparison.Ordinal); // tiếng Việt có dấu lưu nguyên, không thoát \uXXXX
        var audit = await check.AuditEvents.Where(x => x.Action.StartsWith("Qr.") || x.Action.StartsWith("Label.")).OrderBy(x => x.Action).ToListAsync();
        Assert.Equal([AuditActions.LabelCreate, AuditActions.QrApprovalRequest, AuditActions.QrApprove], audit.Select(x => x.Action));
        // ADR-007 §29.1: Qr.Approve và Label.Create ghi trong cùng giao dịch với tem (cùng thời điểm, cùng mã tương quan). Thứ tự rowid giữa hai
        // dòng cùng bảng do EF Core sắp lệnh INSERT, không phải ngữ nghĩa (quyết định cần điều phối viên chấp nhận).
        Assert.Equal(audit[0].OccurredAtUtc, audit[2].OccurredAtUtc);
        Assert.Equal(approvedAt.UtcDateTime, audit[2].OccurredAtUtc);
        Assert.Equal(audit[0].CorrelationId, audit[2].CorrelationId);
        var create = audit[0];
        var approve = audit[2];
        Assert.Contains(label.LookupCode, create.Details, StringComparison.Ordinal);
        Assert.Contains("QR-20261227-0001", create.Details, StringComparison.Ordinal);
        Assert.DoesNotContain(label.LookupCode, approve.Details, StringComparison.Ordinal);
        Assert.Contains(label.Id.ToString(), approve.Details, StringComparison.Ordinal);
        foreach (var a in audit) Assert.DoesNotContain("6.25", a.Details, StringComparison.Ordinal);
        Assert.Equal(studyBefore, await StudyAndRunsAsync(database));
        // ADR-007 §29.4: một dòng log Information sau commit, không có giá trị đo.
        var line = Assert.Single(logger.Entries, x => x.Message.StartsWith("Tao tem QR", StringComparison.Ordinal));
        Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Information, line.Level);
        Assert.Contains(label.Id.ToString(), line.Message, StringComparison.Ordinal);
        Assert.Contains(label.LookupCode, line.Message, StringComparison.Ordinal);
        Assert.Contains("QR-20261227-0001", line.Message, StringComparison.Ordinal);
        Assert.Contains("QR-OK-DAT", line.Message, StringComparison.Ordinal);

        // Phê duyệt lại (đã phê duyệt): 409, 0 dòng; đề nghị lại khi đã phê duyệt: 409.
        var counts = await CountsAsync(database);
        await using var again = database.Context();
        Assert.Equal(QrActionStatus.NotAllowed, (await Service(database, again, Approver2).ApproveAsync(studyId, runId, 2, null, default)).Status);
        Assert.Equal(QrActionStatus.NotAllowed, (await Service(database, again, Engineer2).RequestAsync(studyId, runId, 2, default)).Status);
        Assert.Equal(counts, await CountsAsync(database));
        var panel = await Service(database, again, Approver2).GetPanelAsync(studyId, runId, default);
        Assert.NotNull(panel);
        Assert.Equal((QrApprovalState.Approved, 2), (panel.State, panel.LastSequence));
        var summary = Assert.Single(panel.Labels);
        Assert.Equal(("QR-20261227-0001", "Hiệu lực"), (summary.DisplayNumber, summary.StatusText));
    }

    [Fact]
    public async Task Approve_RunNoLongerEligible_IsRejected_WritesNothing_AndHistoricalAfterDataChange()
    {
        await using var database = await GateDb.CreateAsync();
        var (studyId, runId) = await SeedGrrAsync(database, "QR-HIST", QrEligibilityUnitTests.Grr(0.05, 20, 0.05, lsl: 0m, usl: 16m));
        await using var context = database.Context();
        Assert.True((await Service(database, context, Engineer2).RequestAsync(studyId, runId, 0, default)).Succeeded);
        // E15: chỉ sửa mô tả → token phân tích không đổi → vẫn phê duyệt được (kiểm ở cuối). Đổi USL → token phân tích đổi → lịch sử.
        var request = Task031Db.GrrRequest("QR-HIST");
        await using (var db = database.Context())
        {
            var study = await db.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == studyId);
            request.Description = "Chỉ sửa mô tả";
            await new StudyService(db).UpdateAsync(studyId, request, study.ConcurrencyToken);
        }
        var panel = await Service(database, context, Approver).GetPanelAsync(studyId, runId, default);
        Assert.Equal(QrEligibilityOutcome.Eligible, panel!.Outcome);
        await using (var db = database.Context())
        {
            var study = await db.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == studyId);
            request.UpperSpecificationLimit = 20m;
            await new StudyService(db).UpdateAsync(studyId, request, study.ConcurrencyToken);
        }
        var before = await CountsAsync(database);
        var result = await Service(database, context, Approver).ApproveAsync(studyId, runId, 1, null, default);
        Assert.Equal(QrActionStatus.NotAllowed, result.Status);
        Assert.Equal([QrRuleCodes.Historical], result.RuleCodes);
        Assert.Equal(before, await CountsAsync(database));
        // Từ chối vẫn được (không cần đánh giá).
        Assert.True((await Service(database, context, Approver).RejectAsync(studyId, runId, 1, "Dữ liệu đã đổi sau đề nghị", default)).Succeeded);
    }

    [Fact]
    public async Task Approve_DescriptionOnlyEdit_StillApproves()
    {
        await using var database = await GateDb.CreateAsync();
        var (studyId, runId) = await SeedGrrAsync(database, "QR-E15");
        await using var context = database.Context();
        Assert.True((await Service(database, context, Engineer2).RequestAsync(studyId, runId, 0, default)).Succeeded);
        await using (var db = database.Context())
        {
            var study = await db.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == studyId);
            var request = Task031Db.GrrRequest("QR-E15");
            request.Description = "Mô tả mới, không đổi dữ liệu phân tích";
            await new StudyService(db).UpdateAsync(studyId, request, study.ConcurrencyToken);
        }
        Assert.True((await Service(database, context, Approver).ApproveAsync(studyId, runId, 1, null, default)).Succeeded);
    }

    // ───────────── AC-QR-09: có điều kiện ─────────────

    [Fact]
    public async Task Approve_Conditional_RequiresReasonOfTwentyCharacters_ThenLabelSaysConditional()
    {
        await using var database = await GateDb.CreateAsync();
        var allow = Eligibility(allowConditional: true);
        var (studyId, runId) = await SeedGrrAsync(database, "QR-COND", QrEligibilityUnitTests.Grr(0.15, 8));
        await using var context = database.Context();
        Assert.True((await Service(database, context, Engineer2, allow).RequestAsync(studyId, runId, 0, default)).Succeeded);
        var before = await CountsAsync(database);
        foreach (var reason in new[] { null, "", "   ", "Đủ mười chín ký tự!" , new string('x', 501), "Lý do có ký tự\u0001điều khiển hai mươi" })
        {
            var result = await Service(database, context, Approver, allow).ApproveAsync(studyId, runId, 1, reason, default);
            Assert.Equal(QrActionStatus.Invalid, result.Status);
            Assert.Equal(before, await CountsAsync(database));
        }
        Assert.Equal(19, new System.Globalization.StringInfo("Đủ mười chín ký tự!").LengthInTextElements);
        // 20 phần tử văn bản viết bằng dấu tổ hợp (NFD): mỗi chữ có dấu tính một ký tự.
        var decomposed = "Chấp nhận có đk 2026".Normalize(System.Text.NormalizationForm.FormD);
        Assert.True(decomposed.Length > 20);
        Assert.Equal(20, new System.Globalization.StringInfo(decomposed).LengthInTextElements);
        var ok = await Service(database, context, Approver, allow).ApproveAsync(studyId, runId, 1, "  " + decomposed + "  ", default);
        Assert.True(ok.Succeeded, ok.Message);
        await using var check = database.Context();
        var label = await check.Labels.SingleAsync();
        Assert.Equal(("RequiresConditionalApproval", "ĐẠT CÓ ĐIỀU KIỆN"), (label.Outcome, label.ResultText));
        Assert.Contains("ĐẠT CÓ ĐIỀU KIỆN", label.ContentJson, StringComparison.Ordinal);
        var approved = await check.QrApprovalEvents.SingleAsync(x => x.Action == QrApprovalEvent.Approved);
        Assert.Equal(decomposed, approved.ConditionalReason);
        var audit = await check.AuditEvents.SingleAsync(x => x.Action == AuditActions.QrApprove);
        Assert.Contains("RequiresConditionalApproval", audit.Details, StringComparison.Ordinal);
    }

    // ───────────── Từ chối, rút ─────────────

    [Fact]
    public async Task Reject_NeedsReason_ThenRequestAgain_AndWithdrawOnlyByRequester()
    {
        await using var database = await GateDb.CreateAsync();
        var (studyId, runId) = await SeedGrrAsync(database, "QR-REJ");
        await using var context = database.Context();
        Assert.True((await Service(database, context, Engineer2).RequestAsync(studyId, runId, 0, default)).Succeeded);
        var before = await CountsAsync(database);
        foreach (var reason in new[] { null, "ngắn", "chín ký t" })
        {
            var r = await Service(database, context, Approver).RejectAsync(studyId, runId, 1, reason, default);
            Assert.Equal((QrActionStatus.Invalid, "Lý do phải có ít nhất 10 ký tự."), (r.Status, r.Message));
        }
        Assert.Equal(before, await CountsAsync(database));
        var rejected = await Service(database, context, Approver).RejectAsync(studyId, runId, 1, "  Thiếu hồ sơ hiệu chuẩn  ", default);
        Assert.True(rejected.Succeeded, rejected.Message);
        await using (var db = database.Context())
        {
            var e = await db.QrApprovalEvents.SingleAsync(x => x.Sequence == 2);
            Assert.Equal((QrApprovalEvent.Rejected, "Thiếu hồ sơ hiệu chuẩn", (Guid?)null), (e.Action, e.Reason, e.EligibilityDecisionId));
            Assert.Contains("Thiếu hồ sơ hiệu chuẩn", (await db.AuditEvents.SingleAsync(x => x.Action == AuditActions.QrReject)).Details, StringComparison.Ordinal);
        }
        // Đề nghị lại sau Từ chối.
        Assert.True((await Service(database, context, Engineer).RequestAsync(studyId, runId, 2, default)).Succeeded);
        // Rút bởi người khác: 403 + Access.Denied, 0 dòng nghiệp vụ.
        before = await CountsAsync(database);
        var foreign = await Service(database, context, Engineer2).WithdrawAsync(studyId, runId, 3, default);
        Assert.Equal((QrActionStatus.Forbidden, QrApprovalService.WithdrawOwnMessage), (foreign.Status, foreign.Message));
        var after = await CountsAsync(database);
        Assert.Equal((before.Business, before.AuditDenied + 1), (after.Business, after.AuditDenied));
        // Rút bởi người đề nghị.
        Assert.True((await Service(database, context, Engineer).WithdrawAsync(studyId, runId, 3, default)).Succeeded);
        var panel = await Service(database, context, Engineer).GetPanelAsync(studyId, runId, default);
        Assert.Equal((QrApprovalState.Withdrawn, 4), (panel!.State, panel.LastSequence));
        // Đã rút → đề nghị lại được; rút/từ chối/phê duyệt khi không chờ: 409.
        Assert.Equal(QrActionStatus.NotAllowed, (await Service(database, context, Engineer).WithdrawAsync(studyId, runId, 4, default)).Status);
        Assert.Equal(QrActionStatus.NotAllowed, (await Service(database, context, Approver).RejectAsync(studyId, runId, 4, "Lý do đủ dài để từ chối", default)).Status);
        Assert.True((await Service(database, context, Engineer).RequestAsync(studyId, runId, 4, default)).Succeeded);
        await using var check = database.Context();
        Assert.Equal([1, 2, 3, 4, 5], await check.QrApprovalEvents.OrderBy(x => x.Sequence).Select(x => x.Sequence).ToListAsync());
        Assert.Equal([AuditActions.QrApprovalRequest, AuditActions.QrReject, AuditActions.QrApprovalRequest, AuditActions.QrApprovalWithdraw, AuditActions.QrApprovalRequest],
            await AuditActionsAsync(database, "Qr."));
    }

    [Fact]
    public async Task NoSignedInUser_IsForbidden_WritesNothing()
    {
        await using var database = await GateDb.CreateAsync();
        var (studyId, runId) = await SeedGrrAsync(database, "QR-ANON");
        await using var context = database.Context();
        var service = new QrApprovalService(context, Eligibility(), Options, MSA.Analyzer.Infrastructure.Auditing.AuditTrail.Unattended);
        Assert.Equal(QrActionStatus.Forbidden, (await service.RequestAsync(studyId, runId, 0, default)).Status);
        Assert.Equal(0, (await CountsAsync(database)).Business);
    }

    // ───────────── AC-QR-08: đồng thời, nguyên tử ─────────────

    /// <summary>Hai người phê duyệt cùng lúc (cùng qua pha 1 trước khi bên nào ghi) → đúng 1 sự kiện Approved, 1 tem; bên thua nhận 409.</summary>
    [Fact]
    public async Task TwoApproversConcurrently_ExactlyOneApprovalAndOneLabel()
    {
        await using var database = await GateDb.CreateAsync();
        var (studyId, runId) = await SeedGrrAsync(database, "QR-RACE");
        await using (var db = database.Context())
            Assert.True((await Service(database, db, Engineer2).RequestAsync(studyId, runId, 0, default)).Succeeded);
        var bothPrepared = new Barrier(2);
        async Task<QrActionResult> ApproveAs(string user)
        {
            await using var db = database.Context();
            var service = Service(database, db, user);
            service.PhaseHook = phase =>
            {
                if (phase == "prepared") bothPrepared.SignalAndWait(TimeSpan.FromSeconds(30));
                return Task.CompletedTask;
            };
            return await service.ApproveAsync(studyId, runId, 1, null, default);
        }
        Task<QrActionResult> Start(string user)
        {
            using (ExecutionContext.SuppressFlow()) return Task.Factory.StartNew(() => ApproveAs(user), CancellationToken.None,
                TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();
        }
        var results = await Task.WhenAll(Start(Approver), Start(Approver2));
        Assert.Single(results, r => r.Succeeded);
        var loser = Assert.Single(results, r => !r.Succeeded);
        Assert.Equal(QrActionStatus.Changed, loser.Status);
        var counts = await CountsAsync(database);
        Assert.Equal((2L, 2L, 1L), (counts.Decisions, counts.Events, counts.Labels));
        await using var check = database.Context();
        Assert.Single(await check.AuditEvents.Where(x => x.Action == AuditActions.LabelCreate).ToListAsync());
        Assert.Single(await check.AuditEvents.Where(x => x.Action == AuditActions.QrApprove).ToListAsync());
        database.AssertGateFree();
    }

    /// <summary>Lỗi ở bất kỳ bước nào của pha 3 → không còn dòng nào (quyết định, sự kiện, tem, kiểm toán).</summary>
    [Theory]
    [InlineData("before-commit")]
    [InlineData("constraint")]
    public async Task Approve_FailureInsideWriteTransaction_LeavesNoRows(string failure)
    {
        await using var database = await GateDb.CreateAsync();
        var (studyId, runId) = await SeedGrrAsync(database, "QR-ATOM");
        await using (var db = database.Context())
            Assert.True((await Service(database, db, Engineer2).RequestAsync(studyId, runId, 0, default)).Succeeded);
        var before = await CountsAsync(database);
        var studyBefore = await StudyAndRunsAsync(database);
        await using var context = database.Context();
        var service = Service(database, context, Approver);
        service.PhaseHook = phase =>
        {
            if (failure == "before-commit" && phase == "before-commit") throw new InvalidOperationException("lỗi giả lập sau SaveChanges");
            if (failure == "constraint" && phase == "write")
                // Dòng vi phạm CHECK (Format lạ) thêm vào cùng SaveChanges: cả lô bị rollback.
                context.LabelRenderEvents.Add(new LabelRenderEvent
                {
                    Id = Guid.NewGuid(), LabelId = context.ChangeTracker.Entries<Label>().Single().Entity.Id, Format = "Zpl",
                    RenderedByUserId = Approver, RenderedByUserName = Approver, RenderedAtUtc = DateTime.UtcNow, EligibilityOutcome = "Eligible",
                    CriteriaVersion = "x", ConfigFingerprint = new string('0', 64), CorrelationId = "-"
                });
            return Task.CompletedTask;
        };
        if (failure == "before-commit")
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.ApproveAsync(studyId, runId, 1, null, default));
        else
            Assert.Equal(QrActionStatus.Changed, (await service.ApproveAsync(studyId, runId, 1, null, default)).Status);
        Assert.Equal(before, await CountsAsync(database));
        Assert.Equal(studyBefore, await StudyAndRunsAsync(database));
        database.AssertGateFree();
        // Sau lỗi vẫn phê duyệt được bình thường.
        await using var retry = database.Context();
        Assert.True((await Service(database, retry, Approver).ApproveAsync(studyId, runId, 1, null, default)).Succeeded);
    }

    /// <summary>
    /// ADR-007 §18.2/§29.1: pha 3 so lại những gì pha 1 đã đánh giá. Thay đổi chen vào giữa pha 2 và pha 3 (dữ liệu phân tích đổi, Study lưu trữ)
    /// → 409 "đã thay đổi", không ghi dòng nào.
    /// </summary>
    [Theory]
    [InlineData("data", "approve")]
    [InlineData("archive", "approve")]
    [InlineData("data", "request")]
    [InlineData("archive", "request")]
    // QS-44-4: loại Study bị sửa trực tiếp trong CSDL mà token không đổi.
    [InlineData("type", "approve")]
    [InlineData("type", "request")]
    public async Task ChangeBetweenPreparationAndWrite_IsChanged_WritesNothing(string change, string action)
    {
        await using var database = await GateDb.CreateAsync();
        var (studyId, runId) = await SeedGrrAsync(database, "QR-P3");
        if (action == "approve")
            await using (var db = database.Context())
                Assert.True((await Service(database, db, Engineer2).RequestAsync(studyId, runId, 0, default)).Succeeded);
        var before = await CountsAsync(database);
        var qrAudit = await AuditActionsAsync(database, "Qr.");
        await using var context = database.Context();
        var service = Service(database, context, action == "approve" ? Approver : Engineer);
        service.PhaseHook = async phase =>
        {
            if (phase != "prepared") return;
            await using var other = database.Context();
            var study = await other.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == studyId);
            if (change == "archive") await new StudyService(other).ArchiveAsync(studyId, study.ConcurrencyToken);
            else if (change == "type")
            {
                Assert.Equal(1, await other.ExecuteSqlRawInWriteTransactionAsync($"UPDATE AnalysisStudies SET Type = 'Arr' WHERE Id = '{studyId.ToString().ToUpperInvariant()}'"));
                var changed = await other.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == studyId);
                Assert.Equal((MSA.Analyzer.Core.Studies.StudyType.Arr, study.ConcurrencyToken, study.AnalysisDataToken, study.AnalysisDataTokenBase),
                    (changed.Type, changed.ConcurrencyToken, changed.AnalysisDataToken, changed.AnalysisDataTokenBase));
            }
            else
            {
                var request = Task031Db.GrrRequest("QR-P3", usl: 20m);
                await new StudyService(other).UpdateAsync(studyId, request, study.ConcurrencyToken);
            }
        };
        var result = action == "approve"
            ? await service.ApproveAsync(studyId, runId, 1, null, default)
            : await service.RequestAsync(studyId, runId, 0, default);
        Assert.Equal((QrActionStatus.Changed, QrApprovalService.ChangedMessage), (result.Status, result.Message));
        // Chỉ thêm sự kiện kiểm toán của chính thao tác chen vào (Study.Edit/Study.Archive); không dòng tem, không Qr.*/Label.*.
        Assert.Equal(before.Business, (await CountsAsync(database)).Business);
        Assert.Equal(qrAudit, await AuditActionsAsync(database, "Qr."));
        Assert.Empty(await AuditActionsAsync(database, "Label."));
        database.AssertGateFree();
    }

    // ───────────── AC-QR-12: mã tem ─────────────

    private static LabelCodeGenerator Sequence(params byte[] seeds)
    {
        var index = 0;
        return new LabelCodeGenerator(span => span.Fill(seeds[Math.Min(index++, seeds.Length - 1)]));
    }

    [Fact]
    public async Task CodeCollision_RetriesOnceWithNewCode()
    {
        await using var database = await GateDb.CreateAsync();
        var (s1, r1) = await SeedGrrAsync(database, "QR-COL1");
        var (s2, r2) = await SeedGrrAsync(database, "QR-COL2");
        var (s3, r3) = await SeedGrrAsync(database, "QR-COL3");
        Assert.True((await RequestAndApproveAsync(database, s1, r1, codes: Sequence(0xAA))).Succeeded);
        var existing = LabelCodeGenerator.Base32(Enumerable.Repeat((byte)0xAA, 16).ToArray());
        var logger = new CapturingLogger<QrApprovalService>();
        await using (var db = database.Context())
            Assert.True((await Service(database, db, Engineer2).RequestAsync(s2, r2, 0, default)).Succeeded);
        QrActionResult second;
        await using (var db = database.Context())
            second = await Service(database, db, Approver, codes: Sequence(0xAA, 0x55), logger: logger).ApproveAsync(s2, r2, 1, null, default);
        Assert.True(second.Succeeded, second.Message);
        Assert.Single(logger.Entries, x => x.Message.StartsWith("Ma tem trung", StringComparison.Ordinal));
        await using (var check = database.Context())
        {
            var codes = await check.Labels.OrderBy(x => x.DisplayNumber).Select(x => x.LookupCode).ToListAsync();
            Assert.Equal([existing, LabelCodeGenerator.Base32(Enumerable.Repeat((byte)0x55, 16).ToArray())], codes);
            Assert.Equal(["QR-20261227-0001", "QR-20261227-0002"], await check.Labels.OrderBy(x => x.DisplayNumber).Select(x => x.DisplayNumber).ToListAsync());
        }
        // Trùng cả hai lần: dừng sau một lần thử lại, 409, 0 dòng.
        await using (var db = database.Context())
            Assert.True((await Service(database, db, Engineer2).RequestAsync(s3, r3, 0, default)).Succeeded);
        var before = await CountsAsync(database);
        await using (var db = database.Context())
        {
            var third = await Service(database, db, Approver, codes: Sequence(0xAA, 0x55, 0x33)).ApproveAsync(s3, r3, 1, null, default);
            Assert.Equal(QrActionStatus.Changed, third.Status);
        }
        Assert.Equal(before, await CountsAsync(database));
        database.AssertGateFree();
    }

    [Fact]
    public void LabelCodeGenerator_TenThousandCodes_AreUniqueAndWellFormed_Base32Rfc4648()
    {
        var generator = new LabelCodeGenerator();
        var codes = Enumerable.Range(0, 10_000).Select(_ => generator.Next()).ToList();
        Assert.Equal(10_000, codes.Distinct(StringComparer.Ordinal).Count());
        Assert.All(codes, c => Assert.True(QrLabelCode.IsWellFormed(c), c));
        // Đủ 32 ký tự của bảng chữ xuất hiện (phân bố không lệch hẳn).
        Assert.Equal(32, codes.SelectMany(c => c).Distinct().Count());
        // RFC 4648 §10 (chữ hoa, không đệm).
        Assert.Equal("MZXW6YTBOI", LabelCodeGenerator.Base32("foobar"u8));
        Assert.Equal("MY", LabelCodeGenerator.Base32("f"u8));
        Assert.Equal("", LabelCodeGenerator.Base32([]));
        Assert.Equal(new string('A', 26), LabelCodeGenerator.Base32(new byte[16]));
        Assert.Equal("77777777777777777777777774", LabelCodeGenerator.Base32(Enumerable.Repeat((byte)0xFF, 16).ToArray()));
        // Nguồn byte mặc định là RandomNumberGenerator (không phải Random).
        var field = typeof(LabelCodeGenerator).GetField("fill", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        var fill = (Delegate)field.GetValue(generator)!;
        Assert.Equal(typeof(System.Security.Cryptography.RandomNumberGenerator), fill.Method.DeclaringType);
    }

    // ───────────── Giờ địa phương, số tem ─────────────

    /// <summary>[CRIT] v1.2 §7.1: run chạy 00:30 giờ Việt Nam (17:30Z hôm trước) → ngày phân tích là ngày Việt Nam; số tem theo ngày địa phương.</summary>
    [Fact]
    public async Task Dates_AndDisplayNumber_UseServerLocalTime()
    {
        await using var database = await GateDb.CreateAsync();
        var executed = new DateTime(2026, 12, 26, 17, 30, 0, DateTimeKind.Utc);
        var runs = new List<(Guid, Guid)>();
        for (var i = 0; i < 4; i++) runs.Add(await SeedGrrAsync(database, $"QR-TZ{i}", executedAtUtc: executed));
        // 16:59:59Z = 23:59:59 ngày 27/12 VN; 17:00:00Z = 00:00 ngày 28/12 VN.
        var times = new[]
        {
            new DateTimeOffset(2026, 12, 26, 17, 45, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 27, 16, 59, 59, TimeSpan.Zero),
            new DateTimeOffset(2026, 12, 27, 17, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 28, 3, 0, 0, TimeSpan.Zero)
        };
        var numbers = new List<string?>();
        for (var i = 0; i < 4; i++)
        {
            var result = await RequestAndApproveAsync(database, runs[i].Item1, runs[i].Item2, clock: new Clock(times[i]));
            Assert.True(result.Succeeded, result.Message);
            numbers.Add(result.DisplayNumber);
        }
        Assert.Equal(["QR-20261227-0001", "QR-20261227-0002", "QR-20261228-0001", "QR-20261228-0002"], numbers);
        await using var check = database.Context();
        var contents = await check.Labels.OrderBy(x => x.DisplayNumber).Select(x => x.ContentJson).ToListAsync();
        var dates = contents.Select(c => JsonDocument.Parse(c).RootElement).Select(r => (r.GetProperty("analysisDate").GetString(), r.GetProperty("approvalDate").GetString())).ToList();
        Assert.Equal([("27/12/2026", "27/12/2026"), ("27/12/2026", "27/12/2026"), ("27/12/2026", "28/12/2026"), ("27/12/2026", "28/12/2026")], dates);
        // Cùng thời điểm, múi giờ UTC: ngày khác (đổi múi giờ là điều duy nhất quyết định chữ ngày).
        var utc = LabelContentBuilder.BuildGrr("X", Guid.NewGuid(), executed, times[0], TimeZoneInfo.Utc, QrEligibilityOutcome.Eligible, 0.05, 20, null);
        Assert.Equal(("26/12/2026", "26/12/2026"), (utc.AnalysisDate, utc.ApprovalDate));
        Assert.Equal("QR-20261226-", LabelContentBuilder.DisplayNumberPrefix(times[0], TimeZoneInfo.Utc));
    }

    [Fact]
    public void LabelContent_StudyCodeTruncated_FilteredAndUnderTwoKilobytes()
    {
        var code = "ỐNG-ĐO-KÍCH-THƯỚC-ĐƯỜNG-KÍNH-01\u0007\u200B";
        var content = LabelContentBuilder.BuildGrr(code, Guid.Parse("abcdef01-2345-6789-abcd-ef0123456789"), new DateTime(2026, 12, 1), Now,
            Vietnam, QrEligibilityOutcome.RequiresConditionalApproval, 0.123456789, 7, 0.2999999);
        using var json = JsonDocument.Parse(content.ContentJson);
        var root = json.RootElement;
        Assert.Equal("ỐNG-ĐO-KÍCH-THƯỚC-ĐƯ", root.GetProperty("studyCode").GetString());
        Assert.Equal(20, new System.Globalization.StringInfo(root.GetProperty("studyCode").GetString()!).LengthInTextElements);
        Assert.Equal("abcdef01", root.GetProperty("run").GetString());
        Assert.Equal((0.123456789).ToString("P4", System.Globalization.CultureInfo.GetCultureInfo("vi-VN")), root.GetProperty("grrPercent").GetString()); // cùng định dạng trang Kết quả
        Assert.StartsWith("12,3457", root.GetProperty("grrPercent").GetString(), StringComparison.Ordinal);
        Assert.StartsWith("30,0000", root.GetProperty("tolerancePercent").GetString(), StringComparison.Ordinal);
        Assert.Equal("ĐẠT CÓ ĐIỀU KIỆN", content.ResultText);
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(content.ContentJson) <= Label.ContentMaxBytes);
        Assert.DoesNotContain("\\u0007", content.ContentJson, StringComparison.Ordinal);
        Assert.Throws<ArgumentOutOfRangeException>(() => LabelContentBuilder.ResultText(QrEligibilityOutcome.NotEligible));
        // Tổ hợp (NFD) không bị cắt giữa chữ và dấu.
        var nfd = new string('Ạ', 25).Normalize(System.Text.NormalizationForm.FormD);
        Assert.Equal(new string('Ạ', 20).Normalize(System.Text.NormalizationForm.FormD), LabelContentBuilder.CleanStudyCode(nfd));
    }

    // ───────────── AC-QR-22: không dựng nội dung khi giữ cổng ghi ─────────────

    /// <summary>
    /// Ở ranh giới pha: sau đánh giá và sau chuẩn bị (mã tem, ContentJson đã dựng) cổng ghi rảnh và khóa ghi SQLite rảnh (giao dịch đọc đã đóng);
    /// trong pha 3 cổng đang bị giữ bởi chính thao tác. Áp cho đề nghị, rút, từ chối, phê duyệt.
    /// </summary>
    [Fact]
    public async Task EvaluationAndPreparation_RunOutsideWriteGateAndLock()
    {
        await using var database = await GateDb.CreateAsync();
        var (studyId, runId) = await SeedGrrAsync(database, "QR-LOCK");
        var seen = new List<string>();
        void Probe(string phase)
        {
            var gate = database.Gate.Snapshot();
            if (phase is "evaluated" or "prepared")
            {
                Assert.False(gate.IsHeld, $"{phase}: cổng ghi đang bị giữ");
                var rc = WriteLockProbe.TryBeginImmediateNoWait(database.ConnectionString);
                Assert.True(rc == SQLitePCL.raw.SQLITE_OK, $"{phase}: {WriteLockProbe.Describe(rc)}");
            }
            else Assert.True(gate.IsHeld, $"{phase}: cổng ghi phải đang được giữ");
            seen.Add(phase);
        }
        async Task<QrActionResult> Run(string user, Func<QrApprovalService, Task<QrActionResult>> action)
        {
            await using var db = database.Context();
            var service = Service(database, db, user);
            service.PhaseHook = phase => { Probe(phase); return Task.CompletedTask; };
            return await action(service);
        }
        Assert.True((await Run(Engineer2, s => s.RequestAsync(studyId, runId, 0, default))).Succeeded);
        Assert.True((await Run(Engineer2, s => s.WithdrawAsync(studyId, runId, 1, default))).Succeeded);
        Assert.True((await Run(Engineer2, s => s.RequestAsync(studyId, runId, 2, default))).Succeeded);
        Assert.True((await Run(Approver, s => s.RejectAsync(studyId, runId, 3, "Lý do từ chối thử khóa", default))).Succeeded);
        Assert.True((await Run(Engineer2, s => s.RequestAsync(studyId, runId, 4, default))).Succeeded);
        Assert.True((await Run(Approver, s => s.ApproveAsync(studyId, runId, 5, null, default))).Succeeded);
        Assert.Equal(6 * 4, seen.Count);
        Assert.Equal(["evaluated", "prepared", "write", "before-commit"], seen.Take(4));
        database.AssertGateFree();
    }

    [Theory]
    [InlineData("Lý do bình thường", 10, null)]
    [InlineData("  có khoảng trắng hai đầu  ", 10, null)]
    [InlineData("Xuống dòng\r\nvà\ttab được", 10, null)]
    [InlineData("Ký tự\u0000NUL bị chặn rõ", 10, "Lý do chứa ký tự không hợp lệ.")]
    [InlineData("Ký tự\u007Fđiều khiển", 10, "Lý do chứa ký tự không hợp lệ.")]
    [InlineData("chín ký t", 10, "Lý do phải có ít nhất 10 ký tự.")]
    [InlineData("", 0, null)]
    public void ReasonValidation(string input, int min, string? error)
    {
        Assert.Equal(error, QrApprovalService.ReasonError(input, min, out var normalized));
        if (error is null) Assert.Equal(input.Trim(), normalized);
    }

    private const string InvisibleNote = "Lý do phải có ít nhất 10 ký tự. Ký tự vô hình không được tính; nhiều khoảng trắng liền nhau tính là một ký tự.";

    /// <summary>QS-44-1: ký tự vô hình không giúp đạt mức tối thiểu (mỗi loại lặp 12 lần, và chèn vào lý do ngắn).</summary>
    [Theory]
    [InlineData(0x200B)] // khoảng trắng độ rộng 0
    [InlineData(0x200D)]
    [InlineData(0x2060)]
    [InlineData(0xFEFF)]
    [InlineData(0x00AD)]
    [InlineData(0x202E)]
    [InlineData(0x3164)] // Hangul filler (thuộc nhóm chữ)
    [InlineData(0x115F)]
    [InlineData(0x2800)] // Braille trống
    [InlineData(0x034F)] // dấu tổ hợp không hiển thị
    [InlineData(0x0301)] // dấu sắc tổ hợp đứng một mình
    [InlineData(0xFE0F)]
    [InlineData(0xE000)] // dùng riêng
    [InlineData(0xE0041)] // ký tự thẻ, ngoài BMP
    public void ReasonValidation_InvisibleCharacters_AreNotCounted(int codePoint)
    {
        var invisible = char.ConvertFromUtf32(codePoint);
        var only = string.Concat(Enumerable.Repeat(invisible, 12));
        Assert.StartsWith("Lý do phải có ít nhất 10 ký tự.", QrApprovalService.ReasonError(only, 10, out _), StringComparison.Ordinal);
        Assert.StartsWith("Lý do phải có ít nhất 20 ký tự.", QrApprovalService.ReasonError(only + only, 20, out _), StringComparison.Ordinal);
        Assert.StartsWith("Lý do phải có ít nhất 10 ký tự.", QrApprovalService.ReasonError("ngắn" + only + "quá", 10, out _), StringComparison.Ordinal);
        Assert.Null(QrApprovalService.ReasonError("đủ mười ký tự" + only, 10, out _)); // có lẫn thì vẫn nhận, chỉ không tính
    }

    [Fact]
    public void ReasonValidation_RepeatedSpacesCountOnce_AndMessageExplains()
    {
        Assert.Equal(InvisibleNote, QrApprovalService.ReasonError("a" + new string(' ', 12) + "b", 10, out _));
        Assert.Equal(InvisibleNote, QrApprovalService.ReasonError(string.Concat(Enumerable.Repeat("\u200B", 12)), 10, out _));
        Assert.Null(QrApprovalService.ReasonError("a b c d e f", 10, out _)); // 6 chữ + 5 khoảng trắng
        Assert.Null(QrApprovalService.ReasonError("👨‍👩‍👧 gia đình ký", 10, out _)); // biểu tượng ghép bằng U+200D là một ký tự
    }

    /// <summary>QS-44-1 ở dịch vụ: từ chối và phê duyệt có điều kiện với lý do vô hình → 400, 0 dòng.</summary>
    [Fact]
    public async Task InvisibleReason_IsInvalid_ForRejectAndConditionalApprove_WritesNothing()
    {
        await using var database = await GateDb.CreateAsync();
        var allow = Eligibility(allowConditional: true);
        var (studyId, runId) = await SeedGrrAsync(database, "QR-VH", MSA.Analyzer.Tests.Task043.QrEligibilityUnitTests.Grr(0.15, 8));
        await using var context = database.Context();
        Assert.True((await Service(database, context, Engineer2, allow).RequestAsync(studyId, runId, 0, default)).Succeeded);
        var before = await CountsAsync(database);
        var invisible = string.Concat(Enumerable.Repeat("\u200B", 30));
        Assert.Equal(QrActionStatus.Invalid, (await Service(database, context, Approver, allow).RejectAsync(studyId, runId, 1, invisible, default)).Status);
        Assert.Equal(QrActionStatus.Invalid, (await Service(database, context, Approver, allow).ApproveAsync(studyId, runId, 1, invisible, default)).Status);
        Assert.Equal(before, await CountsAsync(database));
    }

    [Fact]
    public void ReasonValidation_LengthAndSurrogates()
    {
        Assert.Null(QrApprovalService.ReasonError(new string('a', 500), 10, out _));
        Assert.Equal("Lý do không được dài quá 500 ký tự.", QrApprovalService.ReasonError(new string('a', 501), 10, out _));
        Assert.Equal("Lý do chứa ký tự không hợp lệ.", QrApprovalService.ReasonError("Thiếu nửa cặp \uD83D rồi", 10, out _));
        Assert.Null(QrApprovalService.ReasonError("Biểu tượng 😀 hợp lệ rồi", 10, out _));
    }
}
