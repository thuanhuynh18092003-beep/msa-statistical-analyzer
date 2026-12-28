using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using MSA.Analyzer.Core.Auditing;
using MSA.Analyzer.Core.Qr;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Entities;
using MSA.Analyzer.Infrastructure.Qr;
using MSA.Analyzer.Tests.DevFix031a;
using MSA.Analyzer.Tests.Http;
using MSA.Analyzer.Tests.Task034;
using MSA.Analyzer.Tests.Task035;
using MSA.Analyzer.Tests.Task043;
using MSA.Analyzer.Tests.Task044;
using MSA.Analyzer.Tests.Task046;
using MSA.Analyzer.Web.Hosting;
using static MSA.Analyzer.Tests.Task044.QrSupport;

namespace MSA.Analyzer.Tests.DevFix085;

/// <summary>
/// DEV-FIX-085 (QS-46-1): các hành vi đúng của TASK-046 mà bộ test cũ không giữ. Mã trong ngoặc là đột biến của QC-TASK-046 mà ca đó bắt.
/// </summary>
public sealed class DevFix085QrTests
{
    private const string Reason = "Tem cũ bị rách, dán lại";
    private const string Conditional = "Khách hàng chấp nhận theo biên bản 12";

    private static async Task<QrActionResult> ReprintAsync(GateDb database, Guid studyId, Guid runId, Guid labelId, string? reason = Reason,
        QrOptions? options = null, string user = Engineer)
    {
        await using var db = database.Context();
        return await Service(database, db, user, options: options).ReprintAsync(studyId, runId, labelId, reason, default);
    }

    private static async Task<QrActionResult> RevokeAsync(GateDb database, Guid studyId, Guid runId, Guid labelId, string? reason = Reason, QrOptions? options = null)
    {
        await using var db = database.Context();
        return await Service(database, db, Approver, options: options).RevokeLabelAsync(studyId, runId, labelId, reason, default);
    }

    private static async Task<string> CodeAsync(GateDb database, Guid labelId)
    {
        await using var db = database.Context();
        return (await db.Labels.AsNoTracking().SingleAsync(x => x.Id == labelId)).LookupCode;
    }

    /// <summary>
    /// T11: tem phải thuộc đúng run nêu trong yêu cầu, kể cả khi hai run cùng một Study và cả hai đều đang có tem hiệu lực. T23: tra cứu chỉ liệt kê tem
    /// của run đó.
    /// </summary>
    [Fact]
    public async Task LabelOfAnotherRunInSameStudy_IsNotFound_AndNotListed()
    {
        await using var database = await GateDb.CreateAsync();
        var (studyId, runA, labelA) = await LabelActionServiceTests.LabelledAsync(database, "HAI-RUN");
        // Run thứ hai của cùng Study: dữ liệu đổi rồi chạy lại nên run A thành lịch sử, run B hiện hành và có tem riêng.
        await using (var db = database.Context())
        {
            var token = (await db.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == studyId)).ConcurrencyToken;
            await new MSA.Analyzer.Infrastructure.Services.StudyService(db).UpdateAsync(studyId, Task031.Task031Db.GrrRequest("HAI-RUN", usl: 20m), token);
        }
        var runB = await AddRunAsync(() => database.Context(), studyId, Eligible);
        var approved = await RequestAndApproveAsync(database, studyId, runB);
        Assert.True(approved.Succeeded, approved.Message);
        var labelB = approved.LabelId!.Value;

        var before = await CountsAsync(database);
        foreach (var (run, label) in new[] { (runA, labelB), (runB, labelA) })
        {
            var revoke = await RevokeAsync(database, studyId, run, label);
            Assert.Equal((QrActionStatus.NotFound, QrApprovalService.LabelNotFoundMessage), (revoke.Status, revoke.Message));
            var reprint = await ReprintAsync(database, studyId, run, label);
            Assert.Equal((QrActionStatus.NotFound, QrApprovalService.LabelNotFoundMessage), (reprint.Status, reprint.Message));
        }
        Assert.Equal(before, await CountsAsync(database));

        await using var context = database.Context();
        foreach (var (run, label) in new[] { (runA, labelA), (runB, labelB) })
        {
            var view = (await new LabelLookupService(context).FindAsync(await CodeAsync(database, label), default))!;
            Assert.Equal(label, Assert.Single(view.RunLabels).Label.Id);
            Assert.Equal(label, Assert.Single((await Service(database, context, Approver).GetPanelAsync(studyId, run, default))!.Labels).Id);
        }
        // Đối chứng: đúng cặp run và tem thì làm được.
        Assert.True((await ReprintAsync(database, studyId, runB, labelB)).Succeeded);
        Assert.True((await RevokeAsync(database, studyId, runA, labelA)).Succeeded);
    }

    /// <summary>T09, T10: in lại theo <c>Qr:Reprint:ReasonMinLength</c>, thu hồi theo <c>Qr:Approval:ReasonMinLength</c>; hai khóa không thay nhau.</summary>
    [Theory]
    [InlineData(5, 30)]
    [InlineData(30, 5)]
    public async Task ReprintAndRevoke_UseTheirOwnReasonMinimum(int reprintMin, int approvalMin)
    {
        const string text = "Lý do mười hai"; // 14 ký tự: giữa 5 và 30
        await using var database = await GateDb.CreateAsync();
        var (studyId, runId, labelId) = await LabelActionServiceTests.LabelledAsync(database, "LY-DO");
        var options = new QrOptions { Enabled = true, PublicBaseUrl = BaseUrl, ReprintReasonMinLength = reprintMin, ReasonMinLength = approvalMin };
        var reprint = await ReprintAsync(database, studyId, runId, labelId, text, options);
        var revoke = await RevokeAsync(database, studyId, runId, labelId, text, options);
        Assert.Equal((reprintMin < 30, approvalMin < 30), (reprint.Succeeded, revoke.Succeeded));
        var refused = reprint.Succeeded ? revoke : reprint;
        Assert.Equal((QrActionStatus.Invalid, "Lý do phải có ít nhất 30 ký tự."), (refused.Status, refused.Message));
        await using var db = database.Context();
        if (approvalMin == 30)
            Assert.Equal(QrActionStatus.Invalid, (await Service(database, db, Approver, options: options).RevokeApprovalAsync(studyId, runId, 2, text, default)).Status);
    }

    /// <summary>T08: nhật ký ghi lý do đã chuẩn hóa (bỏ khoảng trắng đầu và cuối), như hai thao tác thu hồi.</summary>
    [Fact]
    public async Task ReprintAudit_StoresNormalizedReason()
    {
        await using var database = await GateDb.CreateAsync();
        var (studyId, runId, labelId) = await LabelActionServiceTests.LabelledAsync(database, "CHUAN-HOA");
        Assert.True((await ReprintAsync(database, studyId, runId, labelId, $" \t{Reason}\r\n ")).Succeeded);
        await using var db = database.Context();
        var details = (await db.AuditEvents.AsNoTracking().SingleAsync(x => x.Action == AuditActions.LabelReprint)).Details!;
        Assert.Equal(Reason, JsonDocument.Parse(details).RootElement.GetProperty("reason").GetString());
    }

    /// <summary>
    /// N02 ([SPEC] §3.4): hai người cùng in lại một tem, người thắng dùng lượt thứ ba của run. Tem của người thua đã bị thay thế trong lúc thao tác nên
    /// phải báo "vừa thay đổi", không báo hết lượt.
    /// </summary>
    [Fact]
    public async Task ThirdReprintRace_LoserIsToldThatDataChanged_NotTheLimit()
    {
        await using var database = await GateDb.CreateAsync();
        var (studyId, runId, labelId) = await LabelActionServiceTests.LabelledAsync(database, "LUOT-3");
        for (var i = 0; i < 2; i++) labelId = (await ReprintAsync(database, studyId, runId, labelId)).LabelId!.Value;
        await using var context = database.Context();
        var loser = Service(database, context, Engineer2);
        Counts? before = null;
        loser.PhaseHook = async phase =>
        {
            if (phase != "prepared") return;
            Assert.True((await ReprintAsync(database, studyId, runId, labelId)).Succeeded);
            before = await CountsAsync(database);
        };
        var result = await loser.ReprintAsync(studyId, runId, labelId, Reason, default);
        Assert.Equal((QrActionStatus.Changed, QrApprovalService.ChangedMessage), (result.Status, result.Message));
        Assert.Equal(before, await CountsAsync(database));
        // Lượt kế tiếp từ tem mới nhất mới gặp giới hạn.
        Guid latest;
        await using (var db = database.Context()) latest = (await db.Labels.AsNoTracking().SingleAsync(x => x.SupersedesLabelId == labelId)).Id;
        Assert.Contains("24 giờ", (await ReprintAsync(database, studyId, runId, latest, user: Engineer2)).Message, StringComparison.Ordinal);
    }

    /// <summary>T25, T27: lý do chấp nhận có điều kiện trên trang tra cứu; lý do thu hồi trong danh sách tem của khối "Tem QR" và của trang tra cứu.</summary>
    [Fact]
    public async Task ConditionalReason_AndRevocationReason_AreShown()
    {
        await using var database = await GateDb.CreateAsync();
        var (studyId, runId, labelId) = await LabelActionServiceTests.LabelledAsync(database, "LY-DO-DK", unit: QrEligibilityUnitTests.Grr(0.2, 10),
            eligibility: Eligibility(allowConditional: true), conditionalReason: Conditional);
        Assert.True((await RevokeAsync(database, studyId, runId, labelId)).Succeeded);
        await using var db = database.Context();
        var view = (await new LabelLookupService(db).FindAsync(await CodeAsync(database, labelId), default))!;
        Assert.Equal(Conditional, view.ConditionalReason);
        var panel = (await Service(database, db, Approver, Eligibility(allowConditional: true)).GetPanelAsync(studyId, runId, default))!;
        foreach (var label in new[] { Assert.Single(view.RunLabels).Label, Assert.Single(panel.Labels) })
            Assert.EndsWith("Lý do: " + Reason, MSA.Analyzer.Web.ViewModels.QrPanelBlock.LabelStatus(label), StringComparison.Ordinal);
    }

    private sealed class Lines : ILogger<LabelLookupLogger>
    {
        public List<string> All { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => All.Add(formatter(state, exception));
    }

    /// <summary>T50: số dòng bị bỏ chỉ được báo một lần, dòng sau đếm lại từ 0.</summary>
    [Fact]
    public void ProbeLog_SuppressedCount_IsReportedOnce()
    {
        var clock = new Clock(Now);
        var lines = new Lines();
        var log = new LabelLookupLogger(lines, clock);
        for (var i = 0; i < LabelLookupLogger.MaxEntriesPerWindow + 4; i++) log.NotFound(new DefaultHttpContext(), "A");
        clock.Now += LabelLookupLogger.Window;
        for (var i = 0; i < 2; i++) log.NotFound(new DefaultHttpContext(), "A");
        Assert.EndsWith("SuppressedSinceLast=4", lines.All[^2], StringComparison.Ordinal);
        Assert.EndsWith("SuppressedSinceLast=0", lines.All[^1], StringComparison.Ordinal);
    }

    // ───────────── Giao diện (ứng dụng chạy thật) ─────────────

    private static string Text(string html) => WebUtility.HtmlDecode(html);
    private static string Row(string html, Guid label) => Regex.Match(html, $"<tr data-label-id=\"{label}\">[\\s\\S]*?</tr>").Value;

    /// <summary>
    /// Gửi đúng biểu mẫu mà trang hiện ra (địa chỉ và ô ẩn lấy từ HTML, kể cả antiforgery), chỉ thêm lý do. Test tự dựng URL thì không thấy được biểu mẫu
    /// trỏ nhầm handler (T55).
    /// </summary>
    private static async Task<HttpResponseMessage> SubmitAsync(HttpClient client, string scope, string marker, string reason)
    {
        var form = Assert.Single(Regex.Matches(scope, "<details[^>]*?" + marker + "[\\s\\S]*?</details>")).Value;
        var action = Text(Regex.Match(form, "<form[^>]*\\baction=\"([^\"]+)\"").Groups[1].Value);
        var fields = Regex.Matches(form, "<input[^>]*type=\"hidden\"[^>]*>")
            .Select(m => new KeyValuePair<string, string>(Regex.Match(m.Value, "name=\"([^\"]+)\"").Groups[1].Value, Text(Regex.Match(m.Value, "value=\"([^\"]*)\"").Groups[1].Value)));
        return await client.PostAsync(action, new FormUrlEncodedContent([.. fields, new("reason", reason)]));
    }

    private static QrApprovalService TestSide(AnalyzerDbContext db, string user, bool conditional) => new(db, Eligibility(conditional), Options, TestAudit.Trail(user));

    private static async Task<(Guid Study, Guid Run, Label Label)> LabelledAsync(WebAppProcess app, string code, bool conditional = false)
    {
        var (study, run) = await SeedGrrAsync(app.CreateDbContext, code, conditional ? QrEligibilityUnitTests.Grr(0.2, 10) : null, executedBy: "u-nguoi-chay");
        await using var db = app.CreateDbContext();
        Assert.True((await TestSide(db, "u-nguoi-de-nghi", conditional).RequestAsync(study, run, 0, default)).Succeeded);
        var approved = await TestSide(db, "u-nguoi-duyet", conditional).ApproveAsync(study, run, 1, conditional ? Conditional : null, default);
        Assert.True(approved.Succeeded, approved.Message);
        return (study, run, await db.Labels.AsNoTracking().SingleAsync(x => x.Id == approved.LabelId));
    }

    /// <summary>T55, T52: ba biểu mẫu của khối "Tem QR" gọi đúng handler; trang tra cứu của tem giữa chuỗi dẫn tới tem thay thế trực tiếp.</summary>
    [Fact]
    public async Task RenderedForms_CallTheirOwnHandler_AndSuccessorLinkIsDirect()
    {
        await using var app = await WebAppProcess.StartAsync(QrHttpTests.EnabledArgs);
        var (study, run, first) = await LabelledAsync(app, "NUT-BAM");
        using var engineer = app.CreateClient(TestUser.Engineer);
        using var approver = app.CreateClient(TestUser.Approver);
        var page = $"/GRR/{study}/Results/{run}";
        await using var db = app.CreateDbContext();
        Task<int> EventsAsync(string action) => db.AuditEvents.AsNoTracking().CountAsync(x => x.RunId == run && x.Action == action);

        var chain = new List<Label> { first };
        for (var i = 0; i < 2; i++)
        {
            var current = chain[^1];
            using var reprint = await SubmitAsync(engineer, Row(await engineer.GetStringAsync(page), current.Id), "qr-reprint", Reason);
            Assert.Equal(HttpStatusCode.Redirect, reprint.StatusCode);
            chain.Add(await db.Labels.AsNoTracking().SingleAsync(x => x.SupersedesLabelId == current.Id));
        }
        Assert.Equal(2, await EventsAsync(AuditActions.LabelReprint));
        // Tem đầu chuỗi: tem thay thế là tem thứ hai, không phải tem mới nhất.
        for (var i = 0; i < 2; i++)
        {
            var link = Regex.Match(await approver.GetStringAsync("/q/" + chain[i].LookupCode), "<a[^>]*id=\"lookup-successor\"[^>]*>([^<]*)</a>");
            Assert.Contains($"href=\"/q/{chain[i + 1].LookupCode}\"", link.Value, StringComparison.Ordinal);
            Assert.Equal(chain[i + 1].DisplayNumber, link.Groups[1].Value);
        }

        using (var revoke = await SubmitAsync(approver, Row(await approver.GetStringAsync(page), chain[2].Id), "qr-revoke", Reason))
            Assert.Equal(HttpStatusCode.Redirect, revoke.StatusCode);
        Assert.Equal(chain[2].Id, (await db.LabelRevocations.AsNoTracking().SingleAsync()).LabelId);
        Assert.Equal(2, await db.QrApprovalEvents.CountAsync());
        Assert.Equal((1, 0), (await EventsAsync(AuditActions.LabelRevoke), await EventsAsync(AuditActions.QrApprovalRevoke)));

        using (var revoke = await SubmitAsync(approver, await approver.GetStringAsync(page), "id=\"qr-revoke-approval\"", Reason))
            Assert.Equal(HttpStatusCode.Redirect, revoke.StatusCode);
        Assert.Equal("Revoked", (await db.QrApprovalEvents.AsNoTracking().OrderByDescending(x => x.Sequence).FirstAsync()).Action);
        Assert.Equal(1, await EventsAsync(AuditActions.QrApprovalRevoke));
    }

    /// <summary>T41, T42, T25: lý do thay cho nút khi tem không mở được; Người xem không có cột "Thao tác"; tra cứu hiện lý do có điều kiện.</summary>
    [Fact]
    public async Task Panel_ShowsReasonInsteadOfButton_ViewerHasNoActionColumn_LookupShowsConditionalReason()
    {
        await using var app = await WebAppProcess.StartAsync(QrHttpTests.EnabledArgs);
        var (study, run, label) = await LabelledAsync(app, "THAY-NUT");
        var (_, _, conditional) = await LabelledAsync(app, "DIEU-KIEN", conditional: true);
        await using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={app.DatabasePath};Pooling=False"))
        {
            await connection.OpenAsync(); // ngoài ứng dụng, như một công cụ SQL sửa hỏng tem
            Assert.Equal(1, await Task026.Task026Data.ExecuteAsync(connection, $"DROP TRIGGER TR_Labels_NoUpdate; UPDATE Labels SET ContentJson = '[]' WHERE LookupCode = '{label.LookupCode}'"));
        }
        using var engineer = app.CreateClient(TestUser.Engineer);
        using var viewer = app.CreateClient(TestUser.Viewer);
        var page = $"/GRR/{study}/Results/{run}";
        const string Column = "<th scope=\"col\">Thao tác</th>";

        var html = Text(await engineer.GetStringAsync(page));
        Assert.Contains(Column, html, StringComparison.Ordinal);
        Assert.Contains($"qr-not-openable\">Không mở được tem này: {LabelRenderService.UnreadableContentMessage}</p>", Row(html, label.Id), StringComparison.Ordinal);
        Assert.DoesNotContain("Mở tem</button>", Row(html, label.Id), StringComparison.Ordinal);

        html = Text(await viewer.GetStringAsync(page));
        Assert.Contains(label.DisplayNumber, Row(html, label.Id), StringComparison.Ordinal);
        Assert.DoesNotContain(Column, html, StringComparison.Ordinal);
        Assert.DoesNotContain("data-label=\"Thao tác\"", html, StringComparison.Ordinal);

        html = Text(await viewer.GetStringAsync("/q/" + conditional.LookupCode));
        Assert.Contains($"id=\"lookup-conditional\">{Conditional}</dd>", html, StringComparison.Ordinal);
    }
}
