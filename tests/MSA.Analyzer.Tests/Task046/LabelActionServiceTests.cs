using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using MSA.Analyzer.Core.ARR;
using MSA.Analyzer.Core.Auditing;
using MSA.Analyzer.Core.Qr;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Entities;
using MSA.Analyzer.Infrastructure.Qr;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Tests.DevFix031a;
using MSA.Analyzer.Tests.Task026;
using MSA.Analyzer.Tests.Task031;
using MSA.Analyzer.Tests.Task034;
using MSA.Analyzer.Tests.Task035;
using MSA.Analyzer.Tests.Task043;
using MSA.Analyzer.Tests.Task044;
using static MSA.Analyzer.Tests.Task044.QrSupport;

namespace MSA.Analyzer.Tests.Task046;

/// <summary>
/// TASK-046: in lại, thu hồi tem, thu hồi phê duyệt qua <see cref="QrApprovalService"/> trên CSDL tạm có cổng ghi và bộ canh lệnh ghi
/// (AC-QR-17, 18, 22, 29), kèm các ca bắt đột biến Q12, Q13, Q43 của QC-TASK-045 (QS-45-7).
/// </summary>
public sealed class LabelActionServiceTests
{
    private const string Reason = "Tem cũ bị rách, dán lại";

    internal static async Task<(Guid StudyId, Guid RunId, Guid LabelId)> LabelledAsync(GateDb database, string code, TimeProvider? clock = null,
        QrGrrRunInput? unit = null, QrEligibilityService? eligibility = null, string? conditionalReason = null)
    {
        var (studyId, runId) = await SeedGrrAsync(database, code, unit);
        var approved = await RequestAndApproveAsync(database, studyId, runId, clock: clock, eligibility: eligibility, conditionalReason: conditionalReason);
        Assert.True(approved.Succeeded, approved.Message);
        return (studyId, runId, approved.LabelId!.Value);
    }

    private static async Task<QrActionResult> ReprintAsync(GateDb database, Guid studyId, Guid runId, Guid labelId, string user = Engineer,
        TimeProvider? clock = null, QrEligibilityService? eligibility = null, QrOptions? options = null, string? reason = Reason, LabelCodeGenerator? codes = null)
    {
        await using var db = database.Context();
        return await Service(database, db, user, eligibility, clock, codes, options).ReprintAsync(studyId, runId, labelId, reason, default);
    }

    private static LabelRenderService Render(GateDb database, AnalyzerDbContext db, string user = Engineer, QrEligibilityService? eligibility = null)
    {
        var time = new Clock(Now);
        return new LabelRenderService(db, eligibility ?? Eligibility(), Options, TestAudit.Trail(new TestCurrentUser(user, user), time), time);
    }

    internal static async Task SqlAsync(GateDb database, string sql)
    {
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        await Task026Data.ExecuteAsync(connection, sql);
    }

    private static JsonElement Json(string? details) => JsonDocument.Parse(details!).RootElement;

    // ───────────── In lại (AC-QR-29) ─────────────

    [Fact]
    public async Task Reprint_CreatesNewLabel_SameApproval_OldRowUntouched_TwoAudits()
    {
        await using var database = await GateDb.CreateAsync();
        var (studyId, runId, oldId) = await LabelledAsync(database, "IL-1");
        var before = await CountsAsync(database);
        var studyBefore = await StudyAndRunsAsync(database);
        Label old;
        await using (var db = database.Context()) old = await db.Labels.AsNoTracking().SingleAsync();
        // In lại ngày hôm sau (giờ Việt Nam): ngày phê duyệt và tiền tố số tem vẫn theo lần phê duyệt.
        var clock = new Clock(Now.AddDays(1));
        var result = await ReprintAsync(database, studyId, runId, oldId, clock: clock);
        Assert.True(result.Succeeded, result.Message);
        Assert.Equal("Đã tạo tem QR-20261227-0002 thay cho tem QR-20261227-0001. Hãy gỡ tem cũ.", result.Message);
        Assert.Equal(before with { Decisions = before.Decisions + 1, Labels = 2, AuditSuccess = before.AuditSuccess + 2 }, await CountsAsync(database));
        Assert.Equal(studyBefore, await StudyAndRunsAsync(database));

        await using var check = database.Context();
        var labels = await check.Labels.AsNoTracking().ToListAsync();
        Assert.Equal(JsonSerializer.Serialize(old), JsonSerializer.Serialize(labels.Single(x => x.Id == oldId)));
        var label = labels.Single(x => x.Id == result.LabelId);
        Assert.Equal((oldId, old.ApprovalEventId, runId, "QR-20261227-0002", Engineer, clock.Now.UtcDateTime, "ĐẠT"),
            (label.SupersedesLabelId!.Value, label.ApprovalEventId, label.GrrRunId!.Value, label.DisplayNumber, label.CreatedByUserId, label.CreatedAtUtc, label.ResultText));
        Assert.NotEqual(old.LookupCode, label.LookupCode);
        Assert.True(QrLabelCode.IsWellFormed(label.LookupCode));
        Assert.Equal(Options.LookupUrl(label.LookupCode).ToUpperInvariant(), label.QrPayload);
        Assert.Equal("27/12/2026", LabelContentBuilder.ReadGrr(label.ContentJson)!.ApprovalDate);
        var decision = await check.QrEligibilityDecisions.AsNoTracking().SingleAsync(x => x.Id == label.EligibilityDecisionId);
        Assert.Equal(("Reprint", "Eligible", Engineer), (decision.Stage, decision.Outcome, decision.EvaluatedByUserId));

        var reprint = Json((await check.AuditEvents.AsNoTracking().SingleAsync(x => x.Action == AuditActions.LabelReprint)).Details);
        Assert.Equal((oldId.ToString(), label.Id.ToString(), Reason), (reprint.GetProperty("supersedesLabelId").GetString(), reprint.GetProperty("labelId").GetString(), reprint.GetProperty("reason").GetString()));
        Assert.DoesNotContain(label.LookupCode, reprint.GetRawText(), StringComparison.Ordinal);
        var create = Json((await check.AuditEvents.AsNoTracking().Where(x => x.Action == AuditActions.LabelCreate).ToListAsync()).Single(x => x.Details!.Contains(label.Id.ToString())).Details);
        Assert.Equal(label.LookupCode, create.GetProperty("lookupCode").GetString());

        // Tem cũ không mở được nữa; tem mới mở được.
        Assert.Equal([QrRuleCodes.ProcessLabelSuperseded], (await Render(database, check).RenderAsync(oldId, "Page", _ => "x", default)).RuleCodes);
        Assert.True((await Render(database, check).RenderAsync(label.Id, "Page", _ => "x", default)).Succeeded);
        // In lại từ tem đã thay thế bị từ chối.
        var again = await ReprintAsync(database, studyId, runId, oldId, clock: clock);
        Assert.Equal((QrActionStatus.NotAllowed, QrRuleCodes.ProcessLabelSuperseded), (again.Status, Assert.Single(again.RuleCodes)));
        database.AssertGateFree();
    }

    [Theory]
    [InlineData("reason", QrActionStatus.Invalid)]
    [InlineData("invisible", QrActionStatus.Invalid)]
    [InlineData("other-run", QrActionStatus.NotFound)]
    [InlineData("other-study", QrActionStatus.NotFound)]
    [InlineData("missing", QrActionStatus.NotFound)]
    [InlineData("revoked", QrActionStatus.NotAllowed)]
    [InlineData("archived", QrActionStatus.NotAllowed)]
    [InlineData("historical", QrActionStatus.NotAllowed)]
    [InlineData("criteria", QrActionStatus.NotAllowed)]
    public async Task Reprint_Refused_WritesNothing(string kind, QrActionStatus expected)
    {
        await using var database = await GateDb.CreateAsync();
        var (studyId, runId, labelId) = await LabelledAsync(database, "IL-TC", unit: kind == "criteria" ? QrEligibilityUnitTests.Grr(0.2, 10) : null,
            eligibility: kind == "criteria" ? Eligibility(allowConditional: true) : null, conditionalReason: kind == "criteria" ? "Khách hàng chấp nhận theo biên bản 12" : null);
        var (otherStudy, otherRun, _) = await LabelledAsync(database, "IL-KHAC");
        await using (var db = database.Context())
        {
            var study = await db.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == studyId);
            if (kind == "archived") await new StudyService(db).ArchiveAsync(studyId, study.ConcurrencyToken);
            if (kind == "historical") await new StudyService(db).UpdateAsync(studyId, Task031Db.GrrRequest("IL-TC", usl: 20m), study.ConcurrencyToken);
            if (kind == "revoked") Assert.True((await Service(database, db, Approver).RevokeLabelAsync(studyId, runId, labelId, Reason, default)).Succeeded);
        }
        var before = await CountsAsync(database);
        var result = kind switch
        {
            "reason" => await ReprintAsync(database, studyId, runId, labelId, reason: "ngắn quá"),
            "invisible" => await ReprintAsync(database, studyId, runId, labelId, reason: new string('\u200B', 30)),
            "other-run" => await ReprintAsync(database, otherStudy, otherRun, labelId),
            "other-study" => await ReprintAsync(database, otherStudy, runId, labelId),
            "missing" => await ReprintAsync(database, studyId, runId, Guid.NewGuid()),
            _ => await ReprintAsync(database, studyId, runId, labelId)
        };
        Assert.True(expected == result.Status, $"{result.Status}: {result.Message}");
        Assert.Equal(before, await CountsAsync(database));
        if (expected == QrActionStatus.NotAllowed)
        {
            Assert.Equal(kind switch
            {
                "revoked" => QrRuleCodes.ProcessLabelRevoked,
                "archived" => QrRuleCodes.Archived,
                "historical" => QrRuleCodes.Historical,
                _ => result.RuleCodes[0]
            }, result.RuleCodes[0]);
            Assert.Equal(result.RuleCodes.Count, result.Reasons.Count);
        }
        database.AssertGateFree();
    }

    [Fact]
    public async Task NoSignedInUser_IsForbidden_WritesNothing()
    {
        await using var database = await GateDb.CreateAsync();
        var (studyId, runId, labelId) = await LabelledAsync(database, "IL-AN");
        var before = await CountsAsync(database);
        await using var db = database.Context();
        var service = new QrApprovalService(db, Eligibility(), Options, TestAudit.Trail(new TestCurrentUser(null, null)));
        Assert.Equal(QrActionStatus.Forbidden, (await service.ReprintAsync(studyId, runId, labelId, Reason, default)).Status);
        Assert.Equal(QrActionStatus.Forbidden, (await service.RevokeLabelAsync(studyId, runId, labelId, Reason, default)).Status);
        Assert.Equal(QrActionStatus.Forbidden, (await service.RevokeApprovalAsync(studyId, runId, 2, Reason, default)).Status);
        Assert.Equal(before, await CountsAsync(database));
    }

    /// <summary>PO-QR-22: 3 lần/run/24 giờ; lần thứ tư báo nghiệp vụ (không phải 429), đúng mốc 24 giờ thì được.</summary>
    [Fact]
    public async Task Reprint_FourthOfRunIn24Hours_IsRefused_WindowSlides()
    {
        await using var database = await GateDb.CreateAsync();
        var (studyId, runId, labelId) = await LabelledAsync(database, "IL-3");
        for (var i = 0; i < 3; i++)
        {
            var ok = await ReprintAsync(database, studyId, runId, labelId, user: i % 2 == 0 ? Engineer : Engineer2, clock: new Clock(Now.AddHours(i)));
            Assert.True(ok.Succeeded, ok.Message);
            labelId = ok.LabelId!.Value;
        }
        var before = await CountsAsync(database);
        var fourth = await ReprintAsync(database, studyId, runId, labelId, clock: new Clock(Now.AddHours(24).AddSeconds(-1)));
        Assert.Equal((QrActionStatus.NotAllowed, (TimeSpan?)null), (fourth.Status, fourth.RetryAfter));
        await using (var db = database.Context())
        {
            // Từ chối trong pha 3 thì dừng ngay: không lưu, không commit.
            var phases = new List<string>();
            var service = Service(database, db, Engineer, clock: new Clock(Now.AddHours(3)));
            service.PhaseHook = phase => { phases.Add(phase); return Task.CompletedTask; };
            Assert.Equal(QrActionStatus.NotAllowed, (await service.ReprintAsync(studyId, runId, labelId, Reason, default)).Status);
            Assert.Equal(["evaluated", "prepared"], phases);
        }
        Assert.Contains("đã được in lại 3 lần trong 24 giờ", fourth.Message, StringComparison.Ordinal);
        Assert.Contains("28/12/2026 02:00:01 UTC", fourth.Message, StringComparison.Ordinal);
        Assert.Equal(before, await CountsAsync(database));
        // Run khác không bị ảnh hưởng.
        var (study2, run2, label2) = await LabelledAsync(database, "IL-3B");
        Assert.True((await ReprintAsync(database, study2, run2, label2)).Succeeded);
        Assert.True((await ReprintAsync(database, studyId, runId, labelId, clock: new Clock(Now.AddHours(24)))).Succeeded);
    }

    /// <summary>10 lần/giờ/người trên mọi run → 429 có thời gian chờ; người khác vẫn in lại được; đúng 60 phút thì được tiếp.</summary>
    [Fact]
    public async Task Reprint_EleventhOfUserInAnHour_IsRateLimited_PerUser()
    {
        await using var database = await GateDb.CreateAsync();
        for (var i = 0; i < 10; i++)
        {
            var (s, r, l) = await LabelledAsync(database, $"IL-N{i}");
            Assert.True((await ReprintAsync(database, s, r, l, clock: new Clock(Now.AddMinutes(i)))).Succeeded);
        }
        var (studyId, runId, labelId) = await LabelledAsync(database, "IL-N10");
        var before = await CountsAsync(database);
        var limited = await ReprintAsync(database, studyId, runId, labelId, clock: new Clock(Now.AddMinutes(59)));
        Assert.Equal((QrActionStatus.RateLimited, (TimeSpan?)TimeSpan.FromMinutes(1)), (limited.Status, limited.RetryAfter));
        Assert.Equal(QrApprovalService.ReprintUserLimitMessage(10), limited.Message);
        Assert.Equal(before, await CountsAsync(database));
        var other = await ReprintAsync(database, studyId, runId, labelId, user: Engineer2, clock: new Clock(Now.AddMinutes(59)));
        Assert.True(other.Succeeded, other.Message);
        Assert.True((await ReprintAsync(database, studyId, runId, other.LabelId!.Value, clock: new Clock(Now.AddMinutes(60)))).Succeeded);
    }

    /// <summary>Tem do phê duyệt tạo ra không tính vào giới hạn in lại của người phê duyệt.</summary>
    [Fact]
    public async Task ApprovedLabels_DoNotCountAsReprints()
    {
        await using var database = await GateDb.CreateAsync();
        await LabelledAsync(database, "IL-PD1");
        var (studyId, runId, labelId) = await LabelledAsync(database, "IL-PD2");
        var result = await ReprintAsync(database, studyId, runId, labelId, user: Approver,
            options: new QrOptions { Enabled = true, PublicBaseUrl = BaseUrl, ReprintMaxPerUserPerHour = 1, ReprintMaxPerRunPerDay = 1 });
        Assert.True(result.Succeeded, result.Message);
    }

    private static Task<T> OnThread<T>(Func<Task<T>> work)
    {
        using (ExecutionContext.SuppressFlow())
            return Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();
    }

    /// <summary>
    /// Đua: 8 người cùng in lại một tem và đều đã qua pha 1 → đúng một tem mới. Rồi 6 run khác nhau, một người, giới hạn 2/giờ → đúng 2.
    /// </summary>
    [Fact]
    public async Task ConcurrentReprints_OneSuccessor_AndUserLimitHolds()
    {
        await using var database = await GateDb.CreateAsync();
        var (studyId, runId, labelId) = await LabelledAsync(database, "IL-DUA");
        async Task<QrActionStatus> Race(Barrier barrier, Guid s, Guid r, Guid l, string user, QrOptions? options)
        {
            await using var db = database.Context();
            var service = Service(database, db, user, options: options);
            service.PhaseHook = phase => { if (phase == "prepared") barrier.SignalAndWait(TimeSpan.FromSeconds(60)); return Task.CompletedTask; };
            return (await service.ReprintAsync(s, r, l, Reason, default)).Status;
        }
        using (var all = new Barrier(8))
        {
            var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => OnThread(() => Race(all, studyId, runId, labelId, "u-" + i, null))));
            Assert.Equal((1, 7), (results.Count(x => x == QrActionStatus.Success), results.Count(x => x == QrActionStatus.Changed)));
            Assert.Equal(2, (await CountsAsync(database)).Labels);
        }
        var two = new QrOptions { Enabled = true, PublicBaseUrl = BaseUrl, ReprintMaxPerUserPerHour = 2 };
        var runs = new List<(Guid S, Guid R, Guid L)>();
        for (var i = 0; i < 6; i++) runs.Add(await LabelledAsync(database, $"IL-DUA{i}"));
        using (var all = new Barrier(6))
        {
            var results = await Task.WhenAll(runs.Select(x => OnThread(() => Race(all, x.S, x.R, x.L, Engineer, two))));
            Assert.Equal((2, 4), (results.Count(x => x == QrActionStatus.Success), results.Count(x => x == QrActionStatus.RateLimited)));
        }
        Assert.Equal(2 + 6 + 2, (await CountsAsync(database)).Labels);
        database.AssertGateFree();
    }

    /// <summary>
    /// Đua giới hạn 3/run/24 giờ: 8 người liên tục in lại tem mới nhất của cùng run (thua thì đọc lại) → đúng 3 tem in lại, chuỗi thay thế liền mạch.
    /// </summary>
    [Fact]
    public async Task ConcurrentReprintChains_NeverExceedThreePerRun()
    {
        await using var database = await GateDb.CreateAsync();
        var (studyId, runId, first) = await LabelledAsync(database, "IL-CHUOI");
        async Task<int> Chain(string user)
        {
            var made = 0;
            for (var i = 0; i < 40; i++)
            {
                Guid current;
                await using (var db = database.Context())
                    current = await db.Labels.AsNoTracking().Where(x => x.GrrRunId == runId && !db.Labels.Any(n => n.SupersedesLabelId == x.Id)).Select(x => x.Id).SingleAsync();
                var result = await ReprintAsync(database, studyId, runId, current, user);
                if (result.Succeeded) made++;
                else if (result.Message.Contains("24 giờ", StringComparison.Ordinal)) return made;
                else Assert.True(result.Status is QrActionStatus.Changed or QrActionStatus.NotAllowed, result.Message);
            }
            throw new Xunit.Sdk.XunitException("Không gặp giới hạn theo run.");
        }
        var made = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => OnThread(() => Chain("u-" + i))));
        Assert.Equal(3, made.Sum());
        await using var check = database.Context();
        var labels = await check.Labels.AsNoTracking().ToListAsync();
        Assert.Equal(4, labels.Count);
        var walk = 0;
        for (Guid? id = first; id is not null; id = labels.SingleOrDefault(x => x.SupersedesLabelId == id)?.Id) walk++;
        Assert.Equal(4, walk);
        Assert.Equal(4, labels.Select(x => x.DisplayNumber).Distinct().Count());
    }

    [Theory]
    [InlineData("archive")]
    [InlineData("edit")]
    [InlineData("revoke-label")]
    [InlineData("revoke-approval")]
    public async Task Reprint_ChangeBetweenPhases_IsChanged_WritesNothing(string change)
    {
        await using var database = await GateDb.CreateAsync();
        var (studyId, runId, labelId) = await LabelledAsync(database, "IL-P3");
        await using var context = database.Context();
        var service = Service(database, context, Engineer);
        Counts? before = null;
        service.PhaseHook = async phase =>
        {
            if (phase != "prepared") return;
            await using var other = database.Context();
            var token = (await other.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == studyId)).ConcurrencyToken;
            if (change == "archive") await new StudyService(other).ArchiveAsync(studyId, token);
            else if (change == "edit") await new StudyService(other).UpdateAsync(studyId, Task031Db.GrrRequest("IL-P3", usl: 20m), token);
            else Assert.True((change == "revoke-label"
                ? await Service(database, other, Approver).RevokeLabelAsync(studyId, runId, labelId, Reason, default)
                : await Service(database, other, Approver).RevokeApprovalAsync(studyId, runId, 2, Reason, default)).Succeeded);
            before = await CountsAsync(database);
        };
        var result = await service.ReprintAsync(studyId, runId, labelId, Reason, default);
        Assert.Equal((QrActionStatus.Changed, QrApprovalService.ChangedMessage), (result.Status, result.Message));
        Assert.Equal(before, await CountsAsync(database));
        database.AssertGateFree();
    }

    [Theory]
    [InlineData("reprint")]
    [InlineData("revoke-label")]
    [InlineData("revoke-approval")]
    public async Task FailureBeforeCommit_LeavesNoRow_AndPreparationHoldsNoLock(string action)
    {
        await using var database = await GateDb.CreateAsync();
        var (studyId, runId, labelId) = await LabelledAsync(database, "IL-LOI");
        var before = await CountsAsync(database);
        await using var context = database.Context();
        var service = Service(database, context, Approver);
        var phases = new List<string>();
        service.PhaseHook = phase =>
        {
            phases.Add(phase);
            if (phase is "evaluated" or "prepared") database.AssertGateFree();
            return phase == "before-commit" ? throw new InvalidOperationException("lỗi giả lập") : Task.CompletedTask;
        };
        await Assert.ThrowsAsync<InvalidOperationException>(() => action switch
        {
            "reprint" => service.ReprintAsync(studyId, runId, labelId, Reason, default),
            "revoke-label" => service.RevokeLabelAsync(studyId, runId, labelId, Reason, default),
            _ => service.RevokeApprovalAsync(studyId, runId, 2, Reason, default)
        });
        Assert.Equal(["evaluated", "prepared", "write", "before-commit"], phases);
        Assert.Equal(before, await CountsAsync(database));
        database.AssertGateFree();
    }

    [Fact]
    public async Task Reprint_CodeCollision_RetriesOnceWithNewCode()
    {
        await using var database = await GateDb.CreateAsync();
        var (studyId, runId, labelId) = await LabelledAsync(database, "IL-TRUNG");
        string existing;
        await using (var db = database.Context()) existing = (await db.Labels.AsNoTracking().SingleAsync()).LookupCode;
        byte[][] seeds = [Decode(existing), Enumerable.Repeat((byte)0x55, 16).ToArray()];
        var index = 0;
        var result = await ReprintAsync(database, studyId, runId, labelId, codes: new LabelCodeGenerator(span => seeds[Math.Min(index++, 1)].CopyTo(span)));
        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(2, index);
        Assert.Equal(2, (await CountsAsync(database)).Labels);

        static byte[] Decode(string code)
        {
            var bits = string.Concat(code.Select(c => Convert.ToString(QrLabelCode.Alphabet.IndexOf(c), 2).PadLeft(5, '0')));
            return Enumerable.Range(0, 16).Select(i => Convert.ToByte(bits.Substring(i * 8, 8), 2)).ToArray();
        }
    }

    // ───────────── Thu hồi (AC-QR-18) ─────────────

    [Fact]
    public async Task RevokeLabel_OnlyThatLabel_OnceOnly_ApprovalStays()
    {
        await using var database = await GateDb.CreateAsync();
        var (studyId, runId, oldId) = await LabelledAsync(database, "TH-1");
        var newId = (await ReprintAsync(database, studyId, runId, oldId)).LabelId!.Value;
        var before = await CountsAsync(database);
        await using var context = database.Context();
        var result = await Service(database, context, Approver).RevokeLabelAsync(studyId, runId, newId, Reason, default);
        Assert.True(result.Succeeded, result.Message);
        Assert.Equal("Đã thu hồi tem QR-20261227-0002. Hãy gỡ tem đã dán.", result.Message);
        Assert.Equal(before with { Revocations = 1, AuditSuccess = before.AuditSuccess + 1 }, await CountsAsync(database));
        var row = await context.LabelRevocations.AsNoTracking().SingleAsync();
        Assert.Equal((newId, "Label", (Guid?)null, Reason, Approver, Now.UtcDateTime), (row.LabelId, row.Scope, row.ApprovalEventId, row.Reason, row.RevokedByUserId, row.RevokedAtUtc));
        var audit = Json((await context.AuditEvents.AsNoTracking().SingleAsync(x => x.Action == AuditActions.LabelRevoke)).Details);
        Assert.Equal((newId.ToString(), Reason), (audit.GetProperty("labelId").GetString(), audit.GetProperty("reason").GetString()));

        var again = await Service(database, context, Approver).RevokeLabelAsync(studyId, runId, newId, Reason, default);
        Assert.Equal((QrActionStatus.NotAllowed, QrApprovalService.AlreadyRevokedMessage), (again.Status, again.Message));
        Assert.Equal(QrActionStatus.Invalid, (await Service(database, context, Approver).RevokeLabelAsync(studyId, runId, oldId, "ngắn", default)).Status);
        Assert.Equal(QrActionStatus.NotFound, (await Service(database, context, Approver).RevokeLabelAsync(studyId, Guid.NewGuid(), oldId, Reason, default)).Status);
        // Tem đã thay thế vẫn thu hồi được (tem giấy cũ có thể còn dán).
        Assert.True((await Service(database, context, Approver).RevokeLabelAsync(studyId, runId, oldId, Reason, default)).Succeeded);
        var panel = await Service(database, context, Approver).GetPanelAsync(studyId, runId, default);
        Assert.Equal(QrApprovalState.Approved, panel!.State);
        Assert.All(panel.Labels, x => Assert.Equal((true, false, false), (x.Revoked, x.CanOpen, x.CanReprint)));
    }

    [Theory]
    [InlineData("archive", false)]
    [InlineData("edit", false)]
    [InlineData("archive", true)]
    [InlineData("edit", true)]
    public async Task Revoke_WorksAtAnyTime_EvenArchivedOrHistorical(string change, bool between)
    {
        await using var database = await GateDb.CreateAsync();
        foreach (var approval in new[] { false, true })
        {
            var code = "TH-" + approval;
            var (studyId, runId, labelId) = await LabelledAsync(database, code);
            await using var context = database.Context();
            async Task Change()
            {
                var token = (await context.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == studyId)).ConcurrencyToken;
                if (change == "archive") await new StudyService(context).ArchiveAsync(studyId, token);
                else await new StudyService(context).UpdateAsync(studyId, Task031Db.GrrRequest(code, usl: 20m), token);
            }
            if (!between) await Change();
            await using var db = database.Context();
            var service = Service(database, db, Approver);
            if (between) service.PhaseHook = phase => phase == "prepared" ? Change() : Task.CompletedTask;
            var result = approval ? await service.RevokeApprovalAsync(studyId, runId, 2, Reason, default) : await service.RevokeLabelAsync(studyId, runId, labelId, Reason, default);
            Assert.True(result.Succeeded, result.Message);
        }
        Assert.Equal(2, (await CountsAsync(database)).Revocations);
    }

    /// <summary>Tem vừa được in lại sau khi trang được nạp: báo đã thay đổi, không báo thành công khi tem mới còn hiệu lực.</summary>
    [Fact]
    public async Task RevokeLabel_ReprintedMeanwhile_IsChanged()
    {
        await using var database = await GateDb.CreateAsync();
        var (studyId, runId, labelId) = await LabelledAsync(database, "TH-GIUA");
        await using var context = database.Context();
        var service = Service(database, context, Approver);
        service.PhaseHook = async phase => { if (phase == "prepared") Assert.True((await ReprintAsync(database, studyId, runId, labelId)).Succeeded); };
        Assert.Equal(QrActionStatus.Changed, (await service.RevokeLabelAsync(studyId, runId, labelId, Reason, default)).Status);
        Assert.Equal(0, (await CountsAsync(database)).Revocations);
    }

    /// <summary>
    /// Thu hồi phê duyệt: mọi tem chưa thu hồi trong cùng giao dịch, kể cả tem in lại vừa tạo giữa pha 1 và pha 3; một audit; sau đó đề nghị/phê duyệt lại
    /// được. Q12 (QS-45-7): sau phê duyệt lại, tem của lần cũ vẫn bị từ chối ngay ở pha 1 với QR-P-APPROVAL-REVOKED, kể cả khi thiếu dòng thu hồi.
    /// </summary>
    [Fact]
    public async Task RevokeApproval_RevokesEveryLabel_ThenNewApprovalDoesNotReviveOldLabels()
    {
        await using var database = await GateDb.CreateAsync();
        var (studyId, runId, first) = await LabelledAsync(database, "TH-PD");
        var second = (await ReprintAsync(database, studyId, runId, first)).LabelId!.Value;
        await using (var db = database.Context()) Assert.True((await Service(database, db, Approver).RevokeLabelAsync(studyId, runId, first, "Thu hồi riêng tem đầu", default)).Succeeded);
        Guid third = default;
        await using (var context = database.Context())
        {
            var service = Service(database, context, Approver);
            Assert.Equal(QrActionStatus.Changed, (await service.RevokeApprovalAsync(studyId, runId, 1, Reason, default)).Status);
            Assert.Equal(QrActionStatus.Invalid, (await service.RevokeApprovalAsync(studyId, runId, 2, "", default)).Status);
            service.PhaseHook = async phase => { if (phase == "prepared") third = (await ReprintAsync(database, studyId, runId, second)).LabelId!.Value; };
            var result = await service.RevokeApprovalAsync(studyId, runId, 2, Reason, default);
            Assert.True(result.Succeeded, result.Message);
            Assert.Equal("Đã thu hồi phê duyệt và 2 tem của lần phê duyệt này. Hãy gỡ các tem đã dán.", result.Message);
        }
        await using (var db = database.Context())
        {
            var last = await db.QrApprovalEvents.AsNoTracking().OrderByDescending(x => x.Sequence).FirstAsync();
            Assert.Equal(("Revoked", 3, Reason, Approver), (last.Action, last.Sequence, last.Reason, last.ActorUserId));
            var rows = await db.LabelRevocations.AsNoTracking().ToListAsync();
            Assert.Equal(new[] { first, second, third }.Order(), rows.Select(x => x.LabelId).Order());
            Assert.Equal("Thu hồi riêng tem đầu", rows.Single(x => x.LabelId == first).Reason);
            Assert.All(rows.Where(x => x.LabelId != first), x => Assert.Equal(("Approval", (Guid?)last.Id, Reason), (x.Scope, x.ApprovalEventId, x.Reason)));
            var audit = Json((await db.AuditEvents.AsNoTracking().SingleAsync(x => x.Action == AuditActions.QrApprovalRevoke)).Details);
            Assert.Equal(new[] { second, third }.Select(x => x.ToString()).Order(), audit.GetProperty("labels").EnumerateArray().Select(x => x.GetProperty("labelId").GetString()!).Order());
            Assert.Equal(QrActionStatus.NotAllowed, (await Service(database, db, Approver).RevokeApprovalAsync(studyId, runId, 3, Reason, default)).Status);
        }
        var again = await RequestAndApproveAsync(database, studyId, runId);
        Assert.True(again.Succeeded, again.Message);
        await using (var db = database.Context())
            Assert.True((await Render(database, db).RenderAsync(again.LabelId!.Value, "Page", _ => "x", default)).Succeeded);
        database.AssertGateFree();
    }

    [Fact]
    public async Task Q12_LabelOfRevokedApproval_StaysRefusedAfterNewApproval_InPhase1_AndHasNoButtons()
    {
        await using var database = await GateDb.CreateAsync();
        var (studyId, runId, old) = await LabelledAsync(database, "Q12");
        await using (var db = database.Context())
        {
            // Công cụ ngoài: chỉ có sự kiện thu hồi, thiếu dòng LabelRevocations.
            await using var transaction = await db.BeginWriteTransactionAsync();
            db.QrApprovalEvents.Add(new QrApprovalEvent
            {
                Id = Guid.NewGuid(), StudyId = studyId, GrrRunId = runId, Sequence = 3, Action = QrApprovalEvent.Revoked, ActorUserId = Approver,
                ActorUserName = Approver, Reason = Reason, OccurredAtUtc = Now.UtcDateTime, CorrelationId = "-"
            });
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        var again = await RequestAndApproveAsync(database, studyId, runId);
        await using var context = database.Context();
        var built = false;
        var result = await Render(database, context).RenderAsync(old, "Page", _ => { built = true; return "x"; }, default);
        Assert.Equal((QrActionStatus.NotAllowed, QrRuleCodes.ProcessApprovalNotInForce, false), (result.Status, Assert.Single(result.RuleCodes), built));
        Assert.Equal(QrRuleCodes.ProcessApprovalNotInForce, Assert.Single((await ReprintAsync(database, studyId, runId, old)).RuleCodes));
        // QS-45-3: khối "Tem QR" biết tem cũ không mở được, tem mới mở được.
        var panel = (await Service(database, context, Engineer).GetPanelAsync(studyId, runId, default))!;
        Assert.Equal((false, false), (panel.Labels.Single(x => x.Id == old).CanOpen, panel.Labels.Single(x => x.Id == old).CanReprint));
        Assert.Equal((true, true), (panel.Labels.Single(x => x.Id == again.LabelId).CanOpen, panel.Labels.Single(x => x.Id == again.LabelId).CanReprint));
    }

    /// <summary>AC-QR-18: nhiều người cùng thu hồi một tem, rồi cùng thu hồi một phê duyệt → đúng một dòng, một sự kiện, một audit.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentRevocations_ExactlyOneWins(bool approval)
    {
        await using var database = await GateDb.CreateAsync();
        var (studyId, runId, labelId) = await LabelledAsync(database, "TH-2LAN");
        using var all = new Barrier(6);
        var statuses = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => OnThread(async () =>
        {
            await using var db = database.Context();
            var service = Service(database, db, "u-" + i);
            service.PhaseHook = phase => { if (phase == "prepared") all.SignalAndWait(TimeSpan.FromSeconds(60)); return Task.CompletedTask; };
            return (approval ? await service.RevokeApprovalAsync(studyId, runId, 2, Reason, default) : await service.RevokeLabelAsync(studyId, runId, labelId, Reason, default)).Status;
        })));
        Assert.Equal((1, 5), (statuses.Count(x => x == QrActionStatus.Success), statuses.Count(x => x == QrActionStatus.Changed)));
        var counts = await CountsAsync(database);
        Assert.Equal((1L, approval ? 3L : 2L), (counts.Revocations, counts.Events));
        Assert.Single(await AuditActionsAsync(database, approval ? AuditActions.QrApprovalRevoke : AuditActions.LabelRevoke));
        database.AssertGateFree();
    }

    /// <summary>Đua thu hồi phê duyệt với 6 lần mở tem: mọi lần mở thành công được ghi trước khi thu hồi; sau thu hồi không còn lần nào.</summary>
    [Fact]
    public async Task ConcurrentRevokeAndRender_NoRenderAfterRevocation()
    {
        await using var database = await GateDb.CreateAsync();
        var (studyId, runId, labelId) = await LabelledAsync(database, "TH-DUA");
        using var all = new Barrier(7);
        Task Wait(string phase) { if (phase == "prepared" || phase == "built") all.SignalAndWait(TimeSpan.FromSeconds(60)); return Task.CompletedTask; }
        var renders = Enumerable.Range(0, 6).Select(i => OnThread(async () =>
        {
            await using var db = database.Context();
            var service = Render(database, db, "u-" + i);
            // Nội dung đã dựng (pha 2) thì chờ người thu hồi rồi cùng vào pha 3.
            return (await service.RenderAsync(labelId, "Page", _ => { all.SignalAndWait(TimeSpan.FromSeconds(60)); return "x"; }, default)).Status;
        })).ToList();
        var revoke = OnThread(async () =>
        {
            await using var db = database.Context();
            var service = Service(database, db, Approver);
            service.PhaseHook = Wait;
            return (await service.RevokeApprovalAsync(studyId, runId, 2, Reason, default)).Status;
        });
        var statuses = await Task.WhenAll(renders);
        Assert.Equal(QrActionStatus.Success, await revoke);
        Assert.All(statuses, s => Assert.True(s is QrActionStatus.Success or QrActionStatus.Changed, s.ToString()));
        Assert.Equal(statuses.Count(s => s == QrActionStatus.Success), (await CountsAsync(database)).Renders);
        var order = await AuditActionsAsync(database, "");
        Assert.True(order.LastIndexOf(AuditActions.LabelRender) < order.IndexOf(AuditActions.QrApprovalRevoke));
        await using var check = database.Context();
        Assert.Equal(QrActionStatus.NotAllowed, (await Render(database, check, "u-9").RenderAsync(labelId, "Page", _ => "x", default)).Status);
    }

    // ───────────── QS-45-3, QS-45-7 ─────────────

    [Fact]
    public async Task Panel_UnreadableContent_HidesOpen_ButReprintIsPossible()
    {
        await using var database = await GateDb.CreateAsync();
        var (studyId, runId, labelId) = await LabelledAsync(database, "ND-HONG");
        await SqlAsync(database, "DROP TRIGGER TR_Labels_NoUpdate; UPDATE Labels SET ContentJson = '{\"title\":1}'");
        await using var db = database.Context();
        var label = Assert.Single((await Service(database, db, Engineer).GetPanelAsync(studyId, runId, default))!.Labels);
        Assert.Equal((false, true, LabelRenderService.UnreadableContentMessage), (label.CanOpen, label.CanReprint, Assert.Single(label.OpenRefusalReasons)));
        Assert.Equal(QrActionStatus.NotAllowed, (await Render(database, db).RenderAsync(labelId, "Page", _ => "x", default)).Status);
        var reprint = await ReprintAsync(database, studyId, runId, labelId);
        Assert.True(reprint.Succeeded, reprint.Message);
        Assert.True((await Render(database, db).RenderAsync(reprint.LabelId!.Value, "Page", _ => "x", default)).Succeeded);
    }

    /// <summary>Q13: tem AR&amp;R (chỉ có thể do công cụ ngoài chèn) không mở/in lại được dù nhánh AR&amp;R bật và run đạt.</summary>
    [Fact]
    public async Task Q13_ArrLabel_IsRefused_EvenWhenArrBranchEnabledAndPassing()
    {
        await using var database = await GateDb.CreateAsync();
        var eligibility = new QrEligibilityService(QrCriteriaOptions.Default with { Arr = QrCriteriaOptions.Default.Arr with { Enabled = true } });
        Guid studyId, runId, labelId = Guid.NewGuid();
        await using (var db = database.Context()) studyId = await new StudyService(db).CreateAsync(Task031Db.ArrRequest("Q13"));
        await using (var db = database.Context())
        {
            await using var transaction = await db.BeginWriteTransactionAsync();
            var study = await db.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == studyId);
            var unit = QrEligibilityUnitTests.UnitArr(new AttributeConfusionMatrix(30, 0, 0, 30), system: new(90, 0, 0, 90)); // 3 người: hệ thống bằng tổng
            runId = Guid.NewGuid();
            db.ArrAnalysisRuns.Add(new ArrAnalysisRun
            {
                Id = runId, StudyId = studyId, DatasetVersion = study.DatasetVersion, SnapshotToken = StudyTokens.Effective(study), AlgorithmVersion = unit.AlgorithmVersion,
                ExecutedAtUtc = Now.UtcDateTime, Payload = JsonSerializer.Serialize(unit.Statistics), ExecutedByUserId = Engineer
            });
            var decision = new QrEligibilityDecision
            {
                Id = Guid.NewGuid(), StudyId = studyId, ArrRunId = runId, SnapshotToken = StudyTokens.Effective(study), AlgorithmVersion = unit.AlgorithmVersion, Stage = "Approve",
                Outcome = "Eligible", CriteriaVersion = "x", ConfigFingerprint = new string('a', 64), EvaluatedAtUtc = Now.UtcDateTime, EvaluatedByUserId = Approver
            };
            db.QrEligibilityDecisions.Add(decision);
            QrApprovalEvent Event(int sequence, string action, string actor, Guid? request) => new()
            {
                Id = Guid.NewGuid(), StudyId = studyId, ArrRunId = runId, Sequence = sequence, Action = action, ActorUserId = actor, ActorUserName = actor,
                EligibilityDecisionId = decision.Id, RequestEventId = request, OccurredAtUtc = Now.UtcDateTime, CorrelationId = "-"
            };
            var request = Event(1, QrApprovalEvent.Requested, Engineer2, null);
            var approved = Event(2, QrApprovalEvent.Approved, Approver, request.Id);
            db.QrApprovalEvents.AddRange(request, approved);
            db.Labels.Add(new Label
            {
                Id = labelId, StudyId = studyId, ArrRunId = runId, LookupCode = new string('A', 26), DisplayNumber = "QR-20261227-0001", ApprovalEventId = approved.Id,
                EligibilityDecisionId = decision.Id, Outcome = "Eligible", ResultText = "ĐẠT", QrPayload = "X", CreatedAtUtc = Now.UtcDateTime, CreatedByUserId = Approver,
                ContentJson = LabelContentBuilder.BuildGrr("Q13", runId, Now.UtcDateTime, Now, Vietnam, QrEligibilityOutcome.Eligible, 0.05, 20, null).ContentJson
            });
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        var before = await CountsAsync(database);
        await using var context = database.Context();
        var render = await Render(database, context, eligibility: eligibility).RenderAsync(labelId, "Page", _ => "x", default);
        Assert.Equal((QrActionStatus.NotAllowed, QrRuleCodes.ArrSpecMissing), (render.Status, Assert.Single(render.RuleCodes)));
        var reprint = await ReprintAsync(database, studyId, runId, labelId, eligibility: eligibility);
        Assert.Equal((QrActionStatus.NotAllowed, QrRuleCodes.ArrSpecMissing), (reprint.Status, Assert.Single(reprint.RuleCodes)));
        Assert.Equal(before, await CountsAsync(database));
        // Tra cứu tem AR&R không bao giờ báo "Hợp lệ" (chưa có trang chi tiết AR&R).
        Assert.Equal(LabelLookupState.Unreadable, (await new LabelLookupService(context).FindAsync(new string('A', 26), default))!.State);
    }

    /// <summary>Q43: dấu tổ hợp đứng một mình (sau khoảng trắng) không phải chữ, nên không đủ 10 ký tự.</summary>
    [Fact]
    public void Q43_LoneCombiningMarks_AreNotCounted()
    {
        Assert.NotNull(QrApprovalService.ReasonError("a" + string.Concat(Enumerable.Repeat(" \u0301", 12)) + "b", 10, out _));
        Assert.Null(QrApprovalService.ReasonError(string.Concat(Enumerable.Repeat("e\u0301", 10)), 10, out _)); // chữ có dấu tổ hợp vẫn được tính
    }

    private sealed class Logger : ILogger<QrApprovalService>
    {
        public List<string> Lines { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => Lines.Add(formatter(state, exception));
    }

    /// <summary>ADR-007 §29.4: log đối chiếu sau commit cho tem in lại.</summary>
    [Fact]
    public async Task Reprint_LogsReconciliationLine_AfterCommit()
    {
        await using var database = await GateDb.CreateAsync();
        var (studyId, runId, labelId) = await LabelledAsync(database, "IL-LOG");
        var logger = new Logger();
        await using var db = database.Context();
        var service = Service(database, db, Engineer, logger: logger);
        service.PhaseHook = phase => { if (phase == "before-commit") Assert.Empty(logger.Lines); return Task.CompletedTask; };
        var result = await service.ReprintAsync(studyId, runId, labelId, Reason, default);
        var label = await db.Labels.AsNoTracking().SingleAsync(x => x.Id == result.LabelId);
        var line = Assert.Single(logger.Lines);
        foreach (var part in new[] { label.Id.ToString(), label.DisplayNumber, label.LookupCode, runId.ToString(), "IL-LOG", "2026-12-27T02:00:00" })
            Assert.Contains(part, line, StringComparison.Ordinal);
    }
}
