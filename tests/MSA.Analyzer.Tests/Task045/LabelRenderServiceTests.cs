using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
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
using MSA.Analyzer.Web.Reporting;
using static MSA.Analyzer.Tests.Task044.QrSupport;

namespace MSA.Analyzer.Tests.Task045;

/// <summary>
/// TASK-045: mở/tải tem qua <see cref="LabelRenderService"/> trên CSDL tạm có cổng ghi và bộ canh lệnh ghi (AC-QR-17, 22, 23, 41; OBS-5).
/// </summary>
public sealed class LabelRenderServiceTests
{
    private static LabelRenderService Render(AnalyzerDbContext db, string user = Engineer, QrEligibilityService? eligibility = null, TimeProvider? clock = null,
        QrOptions? options = null, ILogger<LabelRenderService>? logger = null)
    {
        var time = clock ?? new Clock(Now);
        return new LabelRenderService(db, eligibility ?? Eligibility(), options ?? Options, TestAudit.Trail(new TestCurrentUser(user, user), time), time, logger);
    }

    private static async Task<(Guid StudyId, Guid RunId, Guid LabelId)> LabelledAsync(GateDb database, string code, QrGrrRunInput? unit = null,
        QrEligibilityService? eligibility = null, string? conditionalReason = null, DateTime? executedAtUtc = null, TimeProvider? clock = null)
    {
        var (studyId, runId) = await SeedGrrAsync(database, code, unit, executedAtUtc: executedAtUtc);
        var approved = await RequestAndApproveAsync(database, studyId, runId, eligibility: eligibility, conditionalReason: conditionalReason, clock: clock);
        Assert.True(approved.Succeeded, approved.Message);
        return (studyId, runId, approved.LabelId!.Value);
    }

    private static async Task SqlAsync(GateDb database, string sql)
    {
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        await Task026Data.ExecuteAsync(connection, sql);
    }

    private static string Id(Guid id) => id.ToString().ToUpperInvariant();

    private static async Task RevokeLabelAsync(AnalyzerDbContext db, Guid labelId)
    {
        await using var transaction = await db.BeginWriteTransactionAsync();
        db.LabelRevocations.Add(new LabelRevocation { Id = Guid.NewGuid(), LabelId = labelId, Scope = "Label", Reason = "Lý do thu hồi thử", RevokedByUserId = Approver, RevokedAtUtc = Now.UtcDateTime });
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
    }

    private static async Task SupersedeAsync(AnalyzerDbContext db, Guid labelId)
    {
        await using var transaction = await db.BeginWriteTransactionAsync();
        var old = await db.Labels.AsNoTracking().SingleAsync(x => x.Id == labelId);
        db.Labels.Add(new Label
        {
            Id = Guid.NewGuid(), StudyId = old.StudyId, GrrRunId = old.GrrRunId, LookupCode = new string('Z', 26), DisplayNumber = "QR-20261227-0099",
            ApprovalEventId = old.ApprovalEventId, EligibilityDecisionId = old.EligibilityDecisionId, Outcome = old.Outcome, ResultText = old.ResultText,
            ContentJson = old.ContentJson, TemplateVersion = old.TemplateVersion, QrPayload = old.QrPayload, SupersedesLabelId = labelId,
            CreatedAtUtc = Now.UtcDateTime, CreatedByUserId = Engineer
        });
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
    }

    private static async Task RevokeApprovalAsync(AnalyzerDbContext db, Guid studyId, Guid runId)
    {
        await using var transaction = await db.BeginWriteTransactionAsync();
        var sequence = await db.QrApprovalEvents.Where(x => x.GrrRunId == runId).MaxAsync(x => x.Sequence);
        db.QrApprovalEvents.Add(new QrApprovalEvent
        {
            Id = Guid.NewGuid(), StudyId = studyId, GrrRunId = runId, Sequence = sequence + 1, Action = QrApprovalEvent.Revoked, ActorUserId = Approver,
            ActorUserName = Approver, Reason = "Lý do thu hồi phê duyệt", OccurredAtUtc = Now.UtcDateTime, CorrelationId = "-"
        });
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
    }

    // ───────────── Thành công ─────────────

    [Theory]
    [InlineData("Page")]
    [InlineData("PdfLabel")]
    [InlineData("PdfA4")]
    public async Task Render_WritesExactlyOneEventAndOneAudit_NoLookupCodeOrFigures_StudyAndRunsUnchanged(string format)
    {
        await using var database = await GateDb.CreateAsync();
        var (studyId, runId, labelId) = await LabelledAsync(database, "TEM-1");
        var before = await CountsAsync(database);
        var studyBefore = await StudyAndRunsAsync(database);
        await using var context = database.Context();
        var result = await Render(context).RenderAsync(labelId, format, s => s.QrPayload, default);
        Assert.True(result.Succeeded, result.Message);
        Assert.Equal((studyId, runId), (result.StudyId!.Value, result.RunId!.Value));
        Assert.Equal(before with { Renders = 1, AuditSuccess = before.AuditSuccess + 1 }, await CountsAsync(database));
        Assert.Equal(studyBefore, await StudyAndRunsAsync(database));

        await using var db = database.Context();
        var label = await db.Labels.AsNoTracking().SingleAsync();
        Assert.Equal(label.QrPayload, result.Content);
        Assert.Equal((label.DisplayNumber, label.QrPayload), (result.Source!.DisplayNumber, result.Source.QrPayload));
        var row = await db.LabelRenderEvents.AsNoTracking().SingleAsync();
        Assert.Equal((labelId, format, Engineer, Engineer, Now.UtcDateTime, "Eligible", 50m, 30m),
            (row.LabelId, row.Format, row.RenderedByUserId, row.RenderedByUserName, row.RenderedAtUtc, row.EligibilityOutcome, row.LabelWidthMm, row.LabelHeightMm));
        Assert.Equal((QrCriteriaFingerprint.CriteriaVersion, Eligibility().ConfigFingerprint), (row.CriteriaVersion, row.ConfigFingerprint));
        var audit = await db.AuditEvents.AsNoTracking().SingleAsync(x => x.Action == AuditActions.LabelRender);
        Assert.Equal((AuditOutcomes.Success, Engineer, studyId, runId), (audit.Outcome, audit.UserId, audit.StudyId!.Value, audit.RunId!.Value));
        Assert.Equal($"{{\"labelId\":\"{labelId}\",\"displayNumber\":\"{label.DisplayNumber}\",\"format\":\"{format}\",\"outcome\":\"Eligible\",\"ruleCodes\":[\"QR-G-PASS\"],\"widthMm\":50,\"heightMm\":30}}",
            audit.Details);
        Assert.DoesNotContain(label.LookupCode, audit.Details!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Mở hoặc tải tem QR", AuditActions.DisplayName(AuditActions.LabelRender));
        Assert.Contains(AuditActions.LabelRender, AuditActions.All);
    }

    /// <summary>OBS-5: run chạy 17:30Z = 00:30 hôm sau giờ Việt Nam; hai ngày cùng giờ địa phương, có nhãn; ngày phân tích không muộn hơn ngày phê duyệt.</summary>
    [Fact]
    public async Task Dates_UseServerLocalTime_WithTimeZoneLabel_AcrossMidnight()
    {
        await using var database = await GateDb.CreateAsync();
        var clock = new Clock(new DateTimeOffset(2026, 12, 26, 17, 45, 0, TimeSpan.Zero));
        var (_, _, labelId) = await LabelledAsync(database, "TEM-TZ", executedAtUtc: new DateTime(2026, 12, 26, 17, 30, 0, DateTimeKind.Utc), clock: clock);
        await using var context = database.Context();
        // Mở tem khi máy chủ đã đổi múi giờ: chữ trên tem lấy từ bản chụp, không tính lại.
        var opened = await Render(context, clock: new Clock(clock.Now, TimeZoneInfo.Utc)).RenderAsync(labelId, "Page", LabelSvg.Render, default);
        var texts = LabelRendererTests.Texts(opened.Content!);
        Assert.Contains("Phân tích 27/12/2026", texts);
        Assert.Contains("Phê duyệt 27/12/2026", texts);
        Assert.Contains("Giờ UTC+7", texts);
        Assert.Contains("QR-20261227-0001", texts);
    }

    [Fact]
    public void TimeZoneLabel_UsesOffsetAtEachDisplayedMoment()
    {
        static DateTime At(int month) => new(2026, month, 15, 12, 0, 0, DateTimeKind.Utc);
        Assert.Equal("UTC+7", LabelContentBuilder.TimeZoneLabel(At(1), At(7), Vietnam));
        Assert.Equal("UTC+0", LabelContentBuilder.TimeZoneLabel(At(1), At(7), TimeZoneInfo.Utc));
        Assert.Equal("UTC-3:30", LabelContentBuilder.TimeZoneLabel(At(1), At(7), TimeZoneInfo.CreateCustomTimeZone("n", new TimeSpan(-3, -30, 0), "n", "n")));
        var summer = TimeZoneInfo.CreateCustomTimeZone("dst", TimeSpan.FromHours(1), "dst", "std", "dst",
        [
            TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(DateTime.MinValue.Date, DateTime.MaxValue.Date, TimeSpan.FromHours(1),
                TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 2, 0, 0), 4, 1), TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 3, 0, 0), 10, 1))
        ]);
        Assert.Equal("UTC+1 / UTC+2", LabelContentBuilder.TimeZoneLabel(At(1), At(7), summer));
        Assert.Equal("UTC+2", LabelContentBuilder.TimeZoneLabel(At(6), At(7), summer));
    }

    /// <summary>Tem tạo bằng bản TASK-044 (ContentJson không có timeZone): vẫn mở được, không có nhãn, bản ghi cũ không bị sửa.</summary>
    [Fact]
    public async Task LabelWithoutTimeZone_StillOpens_WithoutInventedLabel_RowUntouched()
    {
        await using var database = await GateDb.CreateAsync();
        var (_, _, labelId) = await LabelledAsync(database, "TEM-CU");
        await SqlAsync(database, "DROP TRIGGER \"TR_Labels_NoUpdate\"; UPDATE Labels SET ContentJson = json_remove(ContentJson, '$.timeZone')");
        string stored;
        await using (var db = database.Context()) stored = (await db.Labels.AsNoTracking().SingleAsync()).ContentJson;
        Assert.DoesNotContain("timeZone", stored, StringComparison.Ordinal);
        await using var context = database.Context();
        var opened = await Render(context).RenderAsync(labelId, "Page", LabelSvg.Render, default);
        Assert.True(opened.Succeeded, opened.Message);
        Assert.Null(opened.Source!.Content.TimeZone);
        Assert.DoesNotContain(LabelRendererTests.Texts(opened.Content!), t => t.Contains("UTC", StringComparison.Ordinal) || t.Contains("Giờ", StringComparison.Ordinal));
        await using (var db = database.Context()) Assert.Equal(stored, (await db.Labels.AsNoTracking().SingleAsync()).ContentJson);
    }

    // ───────────── AC-QR-23, AC-QR-41: từ chối ─────────────

    public static TheoryData<string, string> Refusals => new()
    {
        { "label-revoked", QrRuleCodes.ProcessLabelRevoked }, { "superseded", QrRuleCodes.ProcessLabelSuperseded },
        { "approval-revoked", QrRuleCodes.ProcessApprovalNotInForce }, { "archived", QrRuleCodes.Archived }, { "historical", QrRuleCodes.Historical },
        { "no-executor-config", QrRuleCodes.ProcessNoExecutor }, { "conditional-off", QrRuleCodes.GrrConditionalDisabled }, { "content", QrRuleCodes.Integrity }
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task Render_NoLongerAllowed_ReturnsRuleCode_NeverBuildsContent_WritesNothing(string change, string code)
    {
        await using var database = await GateDb.CreateAsync();
        var conditional = change == "conditional-off";
        var allow = Eligibility(allowConditional: conditional);
        var (studyId, runId, labelId) = await LabelledAsync(database, "TEM-X", conditional ? QrEligibilityUnitTests.Grr(0.15, 8) : null, allow,
            conditional ? "Khách hàng chấp nhận có điều kiện theo biên bản" : null);
        if (conditional) // cùng cấu hình thì mở được
            await using (var ok = database.Context())
                Assert.True((await Render(ok, eligibility: allow).RenderAsync(labelId, "Page", _ => "x", default)).Succeeded);
        await using (var db = database.Context())
        {
            var study = await db.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == studyId);
            switch (change)
            {
                case "label-revoked": await RevokeLabelAsync(db, labelId); break;
                case "superseded": await SupersedeAsync(db, labelId); break;
                case "approval-revoked": await RevokeApprovalAsync(db, studyId, runId); break;
                case "archived": await new StudyService(db).ArchiveAsync(studyId, study.ConcurrencyToken); break;
                case "historical": await new StudyService(db).UpdateAsync(studyId, Task031Db.GrrRequest("TEM-X", usl: 20m), study.ConcurrencyToken); break;
                case "no-executor-config": await SqlAsync(database, $"DROP TRIGGER \"TR_GrrAnalysisRuns_NoUpdate\"; UPDATE GrrAnalysisRuns SET ExecutedByUserId = NULL"); break;
                case "content": await SqlAsync(database, "DROP TRIGGER \"TR_Labels_NoUpdate\"; UPDATE Labels SET ContentJson = '{\"title\":\"MSA GR&R\"}'"); break;
            }
        }
        var before = await CountsAsync(database);
        foreach (var format in LabelRenderEvent.Formats)
        {
            await using var context = database.Context();
            var built = false;
            var result = await Render(context).RenderAsync(labelId, format, _ => { built = true; return "nội dung tem"; }, default);
            Assert.Equal(QrActionStatus.NotAllowed, result.Status);
            Assert.Contains(code, result.RuleCodes);
            Assert.Equal(result.RuleCodes.Count, result.Reasons.Count);
            Assert.All(result.Reasons, r => Assert.False(string.IsNullOrWhiteSpace(r)));
            Assert.False(built);
            Assert.Null(result.Content);
            Assert.Null(result.Source);
        }
        Assert.Equal(before, await CountsAsync(database));
    }

    /// <summary>Kết quả đạt lúc phê duyệt, nhưng theo cấu hình mới chỉ đạt có điều kiện mà không có lý do → QR-P-NO-COND-REASON.</summary>
    [Fact]
    public async Task Render_NowConditional_WithoutReason_IsRefused()
    {
        await using var database = await GateDb.CreateAsync();
        var allow = Eligibility(allowConditional: true);
        var (_, _, labelId) = await LabelledAsync(database, "TEM-CR", QrEligibilityUnitTests.Grr(0.15, 8), allow, "Khách hàng chấp nhận có điều kiện theo biên bản");
        await SqlAsync(database, "DROP TRIGGER \"TR_QrApprovalEvents_NoUpdate\"; UPDATE QrApprovalEvents SET ConditionalReason = NULL WHERE Action = 'Approved'");
        await using var context = database.Context();
        var result = await Render(context, eligibility: allow).RenderAsync(labelId, "Page", _ => "x", default);
        Assert.Equal(QrActionStatus.NotAllowed, result.Status);
        Assert.Equal([QrRuleCodes.ProcessNoConditionalReason], result.RuleCodes);
    }

    [Fact]
    public async Task Render_UnknownLabel_NoUser_UnknownFormat_WriteNothing()
    {
        await using var database = await GateDb.CreateAsync();
        var (_, _, labelId) = await LabelledAsync(database, "TEM-404");
        var before = await CountsAsync(database);
        await using var context = database.Context();
        var missing = await Render(context).RenderAsync(Guid.NewGuid(), "Page", _ => "x", default);
        Assert.Equal((QrActionStatus.NotFound, LabelRenderService.NotFoundMessage), (missing.Status, missing.Message));
        var anonymous = new LabelRenderService(context, Eligibility(), Options, TestAudit.Trail(new TestCurrentUser(null, null)));
        Assert.Equal(QrActionStatus.Forbidden, (await anonymous.RenderAsync(labelId, "Page", _ => "x", default)).Status);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Render(context).RenderAsync(labelId, "Zpl", _ => "x", default));
        Assert.Equal(before, await CountsAsync(database));
        Assert.Null(await Render(context).LocateAsync(Guid.NewGuid(), default));
    }

    // ───────────── Pha 3 ─────────────

    [Theory]
    [InlineData("label-revoked")]
    [InlineData("superseded")]
    [InlineData("approval-revoked")]
    [InlineData("archived")]
    [InlineData("data")]
    [InlineData("type")]
    public async Task ChangeBetweenPhase1AndPhase3_IsChanged_WritesNothing_ReturnsNoContent(string change)
    {
        await using var database = await GateDb.CreateAsync();
        var (studyId, runId, labelId) = await LabelledAsync(database, "TEM-P3");
        await using var context = database.Context();
        var service = Render(context);
        Counts? before = null;
        service.PhaseHook = async phase =>
        {
            if (phase != "prepared") return;
            await using (var other = database.Context())
            {
                var study = await other.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == studyId);
                switch (change)
                {
                    case "label-revoked": await RevokeLabelAsync(other, labelId); break;
                    case "superseded": await SupersedeAsync(other, labelId); break;
                    case "approval-revoked": await RevokeApprovalAsync(other, studyId, runId); break;
                    case "archived": await new StudyService(other).ArchiveAsync(studyId, study.ConcurrencyToken); break;
                    case "data": await new StudyService(other).UpdateAsync(studyId, Task031Db.GrrRequest("TEM-P3", usl: 20m), study.ConcurrencyToken); break;
                    default: await SqlAsync(database, $"UPDATE AnalysisStudies SET Type = 'Arr' WHERE Id = '{Id(studyId)}'"); break;
                }
            }
            before = await CountsAsync(database);
        };
        var result = await service.RenderAsync(labelId, "PdfA4", _ => "nội dung tem", default);
        Assert.Equal((QrActionStatus.Changed, QrApprovalService.ChangedMessage), (result.Status, result.Message));
        Assert.Null(result.Content);
        Assert.Equal(before, await CountsAsync(database));
        Assert.Equal(0, before!.Renders);
    }

    [Theory]
    [InlineData("render")]
    [InlineData("before-commit")]
    public async Task Failure_WhileBuildingOrBeforeCommit_LeavesNoRow(string where)
    {
        await using var database = await GateDb.CreateAsync();
        var (_, _, labelId) = await LabelledAsync(database, "TEM-LOI");
        var before = await CountsAsync(database);
        await using var context = database.Context();
        var service = Render(context);
        service.PhaseHook = phase => phase == where ? throw new InvalidOperationException("lỗi giả lập") : Task.CompletedTask;
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RenderAsync<string>(labelId, "Page",
            _ => where == "render" ? throw new InvalidOperationException("lỗi giả lập") : "x", default));
        Assert.Equal(before, await CountsAsync(database));
        database.AssertGateFree();
    }

    /// <summary>AC-QR-22: hàm dựng tem, đánh giá chạy khi không giữ khóa ghi; pha 3 mới giữ.</summary>
    [Fact]
    public async Task BuildingContent_HoldsNoWriteLock_OnlyPhase3Does()
    {
        await using var database = await GateDb.CreateAsync();
        var (_, _, labelId) = await LabelledAsync(database, "TEM-KHOA");
        var seen = new List<(string Phase, bool Locked)>();
        void Probe(string phase) => seen.Add((phase, WriteLockProbe.TryBeginImmediateNoWait(database.ConnectionString) != SQLitePCL.raw.SQLITE_OK));
        await using var context = database.Context();
        var service = Render(context);
        service.PhaseHook = phase => { Probe(phase); return Task.CompletedTask; };
        var result = await service.RenderAsync(labelId, "PdfLabel", s => { Probe("render"); return LabelSvg.Render(s); }, default);
        Assert.True(result.Succeeded, result.Message);
        Assert.Equal([("evaluated", false), ("render", false), ("prepared", false), ("write", true), ("before-commit", true)], seen);
        database.AssertGateFree();
    }

    // ───────────── Giới hạn ─────────────

    [Fact]
    public async Task EleventhRenderInAnHour_IsRateLimited_PerUser_AcrossLabelsAndFormats_WindowSlides()
    {
        await using var database = await GateDb.CreateAsync();
        var (_, _, first) = await LabelledAsync(database, "TEM-GH1");
        var (_, _, second) = await LabelledAsync(database, "TEM-GH2");
        var clock = new Clock(Now);
        async Task<LabelRenderResult<string>> Open(string user, int i)
        {
            await using var context = database.Context();
            return await Render(context, user, clock: clock).RenderAsync(i % 2 == 0 ? first : second, LabelRenderEvent.Formats[i % 3], _ => "x", default);
        }
        for (var i = 0; i < 10; i++)
        {
            Assert.True((await Open(Engineer, i)).Succeeded);
            clock.Now = clock.Now.AddMinutes(1);
        }
        var before = await CountsAsync(database);
        var limited = await Open(Engineer, 10);
        Assert.Equal((QrActionStatus.RateLimited, LabelRenderService.LimitMessage(10)), (limited.Status, limited.Message));
        Assert.Null(limited.Content);
        Assert.Equal(TimeSpan.FromMinutes(50), limited.RetryAfter); // lần đầu rời cửa sổ sau 60 phút
        Assert.Equal(before, await CountsAsync(database));
        Assert.True((await Open(Approver, 0)).Succeeded); // người khác không bị ảnh hưởng
        clock.Now = Now.AddMinutes(60).AddTicks(-1);
        Assert.False((await Open(Engineer, 0)).Succeeded);
        clock.Now = Now.AddMinutes(60);
        Assert.True((await Open(Engineer, 0)).Succeeded);
        Assert.False((await Open(Engineer, 0)).Succeeded); // chỉ thêm được một lần
    }

    /// <summary>Đếm trong giao dịch ghi: nhiều yêu cầu cùng lúc không vượt được giới hạn.</summary>
    [Fact]
    public async Task ConcurrentRenders_DoNotExceedLimit()
    {
        await using var database = await GateDb.CreateAsync();
        var (_, _, labelId) = await LabelledAsync(database, "TEM-DT");
        var options = Options with { Label = new QrLabelOptions { RenderMaxPerUserPerHour = 3 } };
        Task<QrActionStatus> Start()
        {
            using (ExecutionContext.SuppressFlow())
                return Task.Factory.StartNew(async () =>
                {
                    await using var context = database.Context();
                    return (await Render(context, options: options).RenderAsync(labelId, "Page", _ => "x", default)).Status;
                }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();
        }
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Start()));
        Assert.Equal(3, results.Count(s => s == QrActionStatus.Success));
        Assert.Equal(5, results.Count(s => s == QrActionStatus.RateLimited));
        Assert.Equal(3, (await CountsAsync(database)).Renders);
    }

    // ───────────── Log đối chiếu (ADR-007 §29.4) ─────────────

    private sealed class ListLogger : ILogger<LabelRenderService>
    {
        public List<string> Lines { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Add(formatter(state, exception));
    }

    [Fact]
    public async Task Success_LogsOneReconciliationLine_AfterCommit()
    {
        await using var database = await GateDb.CreateAsync();
        var (_, runId, labelId) = await LabelledAsync(database, "TEM-LOG");
        var logger = new ListLogger();
        await using var context = database.Context();
        var service = Render(context, logger: logger);
        service.PhaseHook = phase => { if (phase == "before-commit") Assert.Empty(logger.Lines); return Task.CompletedTask; };
        Assert.True((await service.RenderAsync(labelId, "PdfA4", _ => "x", default)).Succeeded);
        var line = Assert.Single(logger.Lines);
        var label = await context.Labels.AsNoTracking().SingleAsync();
        foreach (var part in new[] { labelId.ToString(), label.DisplayNumber, label.LookupCode, runId.ToString(), "TEM-LOG", "PdfA4", "2026-12-27T02:00:00" })
            Assert.Contains(part, line, StringComparison.Ordinal);
    }
}
