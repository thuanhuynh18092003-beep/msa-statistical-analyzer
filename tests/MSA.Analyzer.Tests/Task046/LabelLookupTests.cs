using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using MSA.Analyzer.Core.Qr;
using MSA.Analyzer.Infrastructure.Entities;
using MSA.Analyzer.Infrastructure.Qr;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Tests.DevFix031a;
using MSA.Analyzer.Tests.Task031;
using MSA.Analyzer.Tests.Task043;
using MSA.Analyzer.Tests.Task044;
using MSA.Analyzer.Web.Hosting;
using MSA.Analyzer.Web.Pages.Labels;
using static MSA.Analyzer.Tests.Task044.QrSupport;

namespace MSA.Analyzer.Tests.Task046;

/// <summary>TASK-046: dữ liệu và trạng thái của trang tra cứu (AC-QR-16, 32; [CRIT] E7, §7.2), log dò mã.</summary>
public sealed class LabelLookupTests
{
    private const string Reason = "Thu hồi để kiểm tra lại";

    private static async Task<LabelLookupView?> FindAsync(GateDb database, string? code)
    {
        await using var db = database.Context();
        return await new LabelLookupService(db).FindAsync(code, default);
    }

    private static async Task<string> CodeAsync(GateDb database, Guid labelId)
    {
        await using var db = database.Context();
        return (await db.Labels.AsNoTracking().SingleAsync(x => x.Id == labelId)).LookupCode;
    }

    [Fact]
    public async Task Valid_ShowsStoredFacts_LowerCaseAccepted_WritesNothing()
    {
        await using var database = await GateDb.CreateAsync();
        var (studyId, runId, labelId) = await LabelActionServiceTests.LabelledAsync(database, "TC-1");
        var code = await CodeAsync(database, labelId);
        var before = await CountsAsync(database);
        var studyBefore = await StudyAndRunsAsync(database);
        var view = (await FindAsync(database, code.ToLowerInvariant()))!;
        Assert.Equal([LabelLookupState.Valid], view.States);
        Assert.Equal((studyId, runId, "TC-1", Engineer, Approver, Now.UtcDateTime), (view.StudyId, view.RunId, view.StudyCode, view.ExecutedByUserId, view.ApprovedByUserId, view.ApprovedAtUtc!.Value));
        Assert.Equal([QrRuleCodes.GrrPass], view.RuleCodes);
        Assert.Equal((QrCriteriaFingerprint.CriteriaVersion, Eligibility().ConfigFingerprint), (view.CriteriaVersion, view.ConfigFingerprint));
        Assert.Equal(("27/12/2026", "26/12/2026", "UTC+7"), (view.Content!.ApprovalDate, view.Content.AnalysisDate, view.Content.TimeZone));
        Assert.Equal(("Passed", 0.05, 20, 10, 3, 3), (view.Figures!.Classification, view.Figures.GrrRatio!.Value, view.Figures.NdcInteger, view.Figures.Parts, view.Figures.Operators, view.Figures.Trials));
        Assert.Equal(0, view.Label.Renders.Count);
        Assert.Equal(before, await CountsAsync(database));
        Assert.Equal(studyBefore, await StudyAndRunsAsync(database));
    }

    /// <summary>[SPEC] §6: số lần mở/tải cộng mọi dạng, lần cuối theo thời điểm (không theo thứ tự dạng), tính riêng từng tem.</summary>
    [Fact]
    public async Task RenderCounts_SumFormats_AndUseLatest()
    {
        await using var database = await GateDb.CreateAsync();
        var (_, _, labelId) = await LabelActionServiceTests.LabelledAsync(database, "TC-DEM");
        await LabelActionServiceTests.LabelledAsync(database, "TC-DEM2");
        var minute = 0;
        foreach (var format in new[] { "PdfA4", "Page", "Page", "PdfLabel", "Page", "PdfA4", "PdfLabel" })
        {
            await using var db = database.Context();
            var clock = new Clock(Now.AddMinutes(++minute));
            var service = new LabelRenderService(db, Eligibility(), Options, Task035.TestAudit.Trail(new Task034.TestCurrentUser(Engineer, Engineer), clock), clock);
            Assert.True((await service.RenderAsync(labelId, format, _ => "x", default)).Succeeded);
        }
        var view = (await FindAsync(database, await CodeAsync(database, labelId)))!;
        Assert.Equal(new QrRenderSummary(7, Now.AddMinutes(7).UtcDateTime, "PdfLabel"), view.Label.Renders);
        Assert.Equal("7 lần; lần cuối 27/12/2026 02:07:00 UTC (PDF khổ tem)", MSA.Analyzer.Web.ViewModels.QrPanelBlock.RenderText(view.Label.Renders));
    }

    [Fact]
    public async Task MalformedAndUnknownCodes_AreTheSame()
    {
        await using var database = await GateDb.CreateAsync();
        var (_, _, labelId) = await LabelActionServiceTests.LabelledAsync(database, "TC-404");
        var code = await CodeAsync(database, labelId);
        foreach (var bad in new[] { null, "", " ", code[..25], code + "A", code[..25] + "1", " " + code[1..], code[..25] + "Ａ", "ı" + code[1..], new string('A', 26), "a/b", labelId.ToString(), "QR-20261227-0001" })
            Assert.Null(await FindAsync(database, bad));
    }

    /// <summary>[SPEC] §6: đủ các trạng thái, đúng ưu tiên; các dòng khác khớp vẫn được liệt kê.</summary>
    [Fact]
    public async Task States_AreListedByPriority()
    {
        await using var database = await GateDb.CreateAsync();
        var (studyId, runId, first) = await LabelActionServiceTests.LabelledAsync(database, "TC-TT");
        Guid second;
        await using (var db = database.Context())
        {
            var reprinted = await Service(database, db, Engineer).ReprintAsync(studyId, runId, first, Reason, default);
            Assert.True(reprinted.Succeeded, reprinted.Message);
            second = reprinted.LabelId!.Value;
        }
        var (codeA, codeB) = (await CodeAsync(database, first), await CodeAsync(database, second));
        var old = (await FindAsync(database, codeA))!;
        Assert.Equal([LabelLookupState.Superseded], old.States);
        Assert.Equal((codeB, "QR-20261227-0002"), (old.Successor!.LookupCode, old.Successor.Label.DisplayNumber));
        Assert.Equal([codeA, codeB], old.RunLabels.Select(x => x.LookupCode));
        Assert.Equal([LabelLookupState.Valid], (await FindAsync(database, codeB))!.States);

        await using (var db = database.Context())
        {
            var token = (await db.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == studyId)).ConcurrencyToken;
            await new StudyService(db).UpdateAsync(studyId, Task031Db.GrrRequest("TC-TT", usl: 20m), token);
        }
        Assert.Equal([LabelLookupState.Historical], (await FindAsync(database, codeB))!.States);
        await using (var db = database.Context())
        {
            var token = (await db.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == studyId)).ConcurrencyToken;
            await new StudyService(db).ArchiveAsync(studyId, token);
        }
        Assert.Equal([LabelLookupState.StudyArchived, LabelLookupState.Historical], (await FindAsync(database, codeB))!.States);
        await using (var db = database.Context())
            Assert.True((await Service(database, db, Approver).RevokeApprovalAsync(studyId, runId, 2, Reason, default)).Succeeded);
        old = (await FindAsync(database, codeA))!;
        Assert.Equal([LabelLookupState.Revoked, LabelLookupState.Superseded, LabelLookupState.StudyArchived, LabelLookupState.Historical], old.States);
        Assert.Equal((Now.UtcDateTime, Reason), (old.RevokedAtUtc!.Value, old.RevocationReason));
    }

    [Theory]
    [InlineData("UPDATE GrrAnalysisRuns SET Payload = '{}'")]
    [InlineData("UPDATE GrrAnalysisRuns SET Payload = 'null'")]
    [InlineData("UPDATE GrrAnalysisRuns SET Payload = 'x'")]
    [InlineData("UPDATE GrrAnalysisRuns SET Payload = '{\"Statistics\":{\"Components\":null},\"Classification\":{}}'")]
    [InlineData("UPDATE GrrAnalysisRuns SET Payload = '{\"Statistics\":{\"Components\":[null]},\"Classification\":{}}'")]
    [InlineData("UPDATE GrrAnalysisRuns SET Payload = json_remove(Payload, '$.Statistics.Full[0].F')")] // DEV-FIX-086 (P-G1)
    [InlineData("UPDATE Labels SET ContentJson = '[]'")]
    public async Task TamperedData_IsNeverValid_NeverThrows(string sql)
    {
        await using var database = await GateDb.CreateAsync();
        var (_, _, labelId) = await LabelActionServiceTests.LabelledAsync(database, "TC-HONG");
        var code = await CodeAsync(database, labelId);
        await DropUpdateGuardsAsync(database);
        await LabelActionServiceTests.SqlAsync(database, sql);
        Assert.Equal([LabelLookupState.Unreadable], (await FindAsync(database, code))!.States);
    }

    internal static async Task DropUpdateGuardsAsync(GateDb database)
    {
        await using var db = database.Context();
        var triggers = await db.Database.SqlQueryRaw<string>("SELECT name AS Value FROM sqlite_master WHERE type = 'trigger' AND tbl_name IN ('GrrAnalysisRuns', 'Labels')").ToListAsync();
        await LabelActionServiceTests.SqlAsync(database, string.Join(";", triggers.Select(x => $"DROP TRIGGER \"{x}\"")));
    }

    /// <summary>Công cụ ngoài thêm sự kiện thu hồi phê duyệt mà thiếu dòng thu hồi tem: tem vẫn là đã thu hồi.</summary>
    [Fact]
    public async Task RevokedApprovalWithoutRevocationRow_IsRevoked()
    {
        await using var database = await GateDb.CreateAsync();
        var (studyId, runId, labelId) = await LabelActionServiceTests.LabelledAsync(database, "TC-SK");
        await using (var db = database.Context())
        {
            await using var transaction = await db.BeginWriteTransactionAsync();
            db.QrApprovalEvents.Add(new QrApprovalEvent { Id = Guid.NewGuid(), StudyId = studyId, GrrRunId = runId, Sequence = 3, Action = "Revoked", ActorUserId = Approver, ActorUserName = Approver, Reason = Reason, OccurredAtUtc = Now.UtcDateTime, CorrelationId = "-" });
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        var view = (await FindAsync(database, await CodeAsync(database, labelId)))!;
        Assert.Equal([LabelLookupState.Revoked], view.States);
        Assert.Equal(Reason, view.RevocationReason);
    }

    [Theory]
    [InlineData(0.05, "5,0000%")]
    [InlineData(0.1, "10,0000% (giá trị thô 0,1)")]
    [InlineData(0.10000004, "10,0000% (giá trị thô 0,10000004)")]
    [InlineData(0.29999996, "30,0000% (giá trị thô 0,29999996)")]
    [InlineData(0.100001, "10,0001%")]
    [InlineData(null, "N/A")]
    public void Percent_ShowsRawValueWhenRoundedToThreshold(double? value, string expected)
    {
        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            Assert.Equal(expected, LookupModel.Percent(value).Replace("\u00A0", "", StringComparison.Ordinal).Replace(" %", "%", StringComparison.Ordinal));
        }
        finally { CultureInfo.CurrentCulture = culture; }
    }

    [Fact]
    public void LabelDate_UsesStoredZoneOnly()
    {
        Assert.Equal("27/12/2026 (UTC+7)", LookupModel.LabelDate("27/12/2026", "UTC+7", approval: false));
        Assert.Equal("27/12/2026 (UTC+1)", LookupModel.LabelDate("27/12/2026", "UTC+1 / UTC+2", approval: false));
        Assert.Equal("27/12/2026 (UTC+2)", LookupModel.LabelDate("27/12/2026", "UTC+1 / UTC+2", approval: true));
        Assert.Equal("27/12/2026 (tem không ghi múi giờ)", LookupModel.LabelDate("27/12/2026", null, approval: true));
    }

    private sealed class Logger : ILogger<LabelLookupLogger>
    {
        public List<string> Lines { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => Lines.Add(formatter(state, exception));
    }

    [Fact]
    public void ProbeLog_IsLimited_ReportsSuppressed_AndSanitizesCode()
    {
        var clock = new Clock(Now);
        var logger = new Logger();
        var log = new LabelLookupLogger(logger, clock);
        for (var i = 0; i < 100; i++) log.NotFound(new DefaultHttpContext(), "x\r\nGia mao" + new string('A', 500));
        Assert.Equal(30, logger.Lines.Count);
        Assert.All(logger.Lines, x => Assert.False(x.Contains('\n') || x.Length > 300));
        Assert.Contains("Code=x??Gia?mao", logger.Lines[0], StringComparison.Ordinal);
        clock.Now = Now.AddSeconds(59);
        log.NotFound(new DefaultHttpContext(), null);
        Assert.Equal(30, logger.Lines.Count);
        clock.Now = Now.AddSeconds(60);
        log.NotFound(new DefaultHttpContext(), "ABC");
        Assert.EndsWith("SuppressedSinceLast=71", logger.Lines[30], StringComparison.Ordinal);
    }
}
