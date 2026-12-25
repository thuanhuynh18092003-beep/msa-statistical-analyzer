using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using MSA.Analyzer.Core.Auditing;
using MSA.Analyzer.Infrastructure.Auditing;
using MSA.Analyzer.Tests.Http;
using MSA.Analyzer.Tests.Task026;
using MSA.Analyzer.Tests.Task034;
using MSA.Analyzer.Tests.Task035;
using MSA.Analyzer.Web.ViewModels;

namespace MSA.Analyzer.Tests.DevFix035a;

/// <summary>
/// DEV-FIX-035A: khoảng trống test do đột biến sống của QC-TASK-035 (MT6: giới hạn đúng 30 sự kiện thất bại/phút/khóa; MT10: tải lại báo cáo
/// và xuất bảng phải chờ ghi sự kiện, không ghi được thì không trả tệp) và nhãn "Hệ thống" chỉ cho sự kiện hệ thống thật (QS-2).
/// </summary>
public sealed class DevFix035aTests
{
    // ---------- MT6: ngưỡng là số 30 (không suy ra từ chính hằng số) ----------

    [Fact]
    public void FailureThrottle_LimitIsExactly30EventsPerKeyPer60Seconds()
    {
        Assert.Equal(30, AuditFailureThrottle.MaxEventsPerWindow);
        Assert.Equal(TimeSpan.FromSeconds(60), AuditFailureThrottle.Window);
        var clock = new FixedClock(Task026Data.Now);
        var throttle = new AuditFailureThrottle(clock);
        for (var i = 1; i <= 30; i++) Assert.True(throttle.TryEnter("Auth.LoginFailed|ip:10.0.0.9", out _), $"lần {i}");
        for (var i = 31; i <= 45; i++) Assert.False(throttle.TryEnter("Auth.LoginFailed|ip:10.0.0.9", out _), $"lần {i}");
        clock.Now += TimeSpan.FromSeconds(59.999);
        Assert.False(throttle.TryEnter("Auth.LoginFailed|ip:10.0.0.9", out _)); // vẫn trong cửa sổ 60 s
        clock.Now += TimeSpan.FromMilliseconds(1);
        Assert.True(throttle.TryEnter("Auth.LoginFailed|ip:10.0.0.9", out var suppressed));
        Assert.Equal(16, suppressed);
    }

    [Fact]
    public async Task AuditLog_WritesExactly30FailedEventsPerKey_AndReportsSuppressedCount()
    {
        await using var database = await Task026Database.CreateAsync();
        var clock = new FixedClock(Task026Data.Now);
        var log = new AuditLog(new TestScopeFactory(database), TestAudit.Trail("u-thr", "gioi.han"), new AuditFailureThrottle(clock),
            NullLogger<AuditLog>.Instance);
        var written = 0;
        for (var i = 0; i < 40; i++)
            if (await log.TryRecordSecurityAsync(AuditActions.AuthLoginFailed, AuditOutcomes.Failed, "ip:10.0.0.9", overrideUser: true, userName: "ai.do"))
                written++;
        Assert.Equal(30, written);
        clock.Now += TimeSpan.FromSeconds(60);
        Assert.True(await log.TryRecordSecurityAsync(AuditActions.AuthLoginFailed, AuditOutcomes.Failed, "ip:10.0.0.9", overrideUser: true, userName: "ai.do"));
        await using var db = database.Context();
        var events = await db.AuditEvents.AsNoTracking().Where(x => x.Action == AuditActions.AuthLoginFailed).ToListAsync();
        Assert.Equal(31, events.Count);
        Assert.Single(events, e => e.Details.Contains("\"suppressedSinceLast\":10", StringComparison.Ordinal));
    }

    // ---------- MT10: tải lại báo cáo / xuất bảng chờ ghi sự kiện (fail closed) ----------

    private const string BlockMessage = "DEV-FIX-035A: giả lập lỗi ghi nhật ký";

    private static async Task SqlAsync(string databasePath, string sql)
    {
        await using var connection = new SqliteConnection($"Data Source={databasePath};Default Timeout=30;Pooling=False");
        await connection.OpenAsync();
        await Task026Data.ExecuteAsync(connection, sql);
    }

    private static Task BlockAsync(string databasePath, string action) => SqlAsync(databasePath,
        $"CREATE TRIGGER \"TR_Test_Block\" BEFORE INSERT ON \"AuditEvents\" WHEN NEW.\"Action\" = '{action}' BEGIN SELECT RAISE(ABORT, '{BlockMessage}'); END;");

    private static Task UnblockAsync(string databasePath) => SqlAsync(databasePath, "DROP TRIGGER \"TR_Test_Block\";");

    private static async Task<long> CountAsync(WebAppProcess app, string action)
    {
        await using var db = app.CreateDbContext();
        return await db.AuditEvents.CountAsync(x => x.Action == action);
    }

    /// <summary>Không ghi được sự kiện: 500 trang HTML, không có tệp (không Content-Disposition, không đúng loại tệp).</summary>
    private static async Task AssertNoFileAsync(HttpResponseMessage response, string what)
    {
        Assert.True(response.StatusCode == HttpStatusCode.InternalServerError, $"{what}: {(int)response.StatusCode}");
        Assert.True(response.Content.Headers.ContentDisposition is null, $"{what}: vẫn trả tệp");
        Assert.StartsWith("text/html", response.Content.Headers.ContentType?.MediaType ?? "", StringComparison.Ordinal);
        Assert.Contains("<html", await response.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ReportDownload_AndWorksheetExports_FailClosed_WhenAuditEventCannotBeWritten_AndWaitForTheEvent()
    {
        await using var app = await WebAppProcess.StartAsync();
        Guid grr, arr, reportId;
        byte[] issued;
        await using (var db = app.CreateDbContext())
        {
            Guid run;
            (grr, run) = await Task026Data.GrrWithRunAsync(db, "MT10-GRR");
            (arr, _) = await Task026Data.ArrWithRunAsync(db, "MT10-ARR");
            var report = (await Task026Data.Service(db).IssueAsync("grr", grr, run, "xlsx", default))!;
            (reportId, issued) = (report.Id, report.Content);
        }
        using var engineer = app.CreateClient(TestUser.Engineer);
        (await engineer.GetAsync("/Dashboard")).Dispose(); // đăng nhập trước

        // Tải lại báo cáo: ghi Report.Download lỗi → 500, không gửi tệp, không có sự kiện.
        await BlockAsync(app.DatabasePath, AuditActions.ReportDownload);
        using (var blocked = await engineer.GetAsync($"/Reports/Versions/{reportId}/Download"))
            await AssertNoFileAsync(blocked, "Tải lại báo cáo");
        Assert.Equal(0, await CountAsync(app, AuditActions.ReportDownload));
        Assert.Contains(BlockMessage, await app.WaitForLogAsync(BlockMessage));
        await UnblockAsync(app.DatabasePath);
        // Ghi được: tệp đúng byte đã phát hành, và sự kiện đã có ngay khi nhận phản hồi (thao tác chờ ghi xong mới trả tệp).
        using (var ok = await engineer.GetAsync($"/Reports/Versions/{reportId}/Download"))
        {
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
            Assert.Equal(issued, await ok.Content.ReadAsByteArrayAsync());
            Assert.Equal(1, await CountAsync(app, AuditActions.ReportDownload));
        }

        // Xuất bảng GR&R (CSV, XLSX, mẫu) và AR&R (CSV, mẫu XLSX): ghi Worksheet.Export lỗi → 500, không tệp.
        var exports = new[]
        {
            ("Xuất GR&R CSV", $"/GRR/{grr}/Worksheet?handler=Export&format=csv"),
            ("Xuất GR&R XLSX", $"/GRR/{grr}/Worksheet?handler=Export&format=xlsx"),
            ("Mẫu GR&R", $"/GRR/{grr}/Worksheet?handler=Template"),
            ("Xuất AR&R CSV", $"/ARR/{arr}/Worksheet?handler=Download&format=csv&template=false"),
            ("Mẫu AR&R XLSX", $"/ARR/{arr}/Worksheet?handler=Download&format=xlsx&template=true"),
        };
        await BlockAsync(app.DatabasePath, AuditActions.WorksheetExport);
        foreach (var (what, url) in exports)
        {
            using var blocked = await engineer.GetAsync(url);
            await AssertNoFileAsync(blocked, what);
        }
        Assert.Equal(0, await CountAsync(app, AuditActions.WorksheetExport));
        await UnblockAsync(app.DatabasePath);
        var expected = 0;
        foreach (var (what, url) in exports)
        {
            using var ok = await engineer.GetAsync(url);
            Assert.True(ok.StatusCode == HttpStatusCode.OK, $"{what}: {(int)ok.StatusCode}");
            Assert.NotNull(ok.Content.Headers.ContentDisposition);
            Assert.Equal(++expected, await CountAsync(app, AuditActions.WorksheetExport));
        }
    }

    // ---------- QS-2: "Hệ thống" chỉ cho sự kiện hệ thống thật ----------

    private static AuditEventRow Row(string action, string userName, string? clientIp, string? userId = null) =>
        new(Guid.NewGuid(), Task026Data.Now.UtcDateTime, userId, userName, null, action, AuditOutcomes.Failed, null, null, null, null, "{}",
            clientIp, "c");

    [Theory]
    [InlineData(AuditActions.AuthLoginFailed, "system", "127.0.0.1", "system (không có tài khoản)")]
    [InlineData(AuditActions.AuthLoginFailed, "system", null, "system (không có tài khoản)")]
    [InlineData(AuditActions.AuthLoginFailed, "System", "127.0.0.1", "System (không có tài khoản)")]
    [InlineData(AuditActions.AuthLoginFailed, "SYSTEM", "127.0.0.1", "SYSTEM (không có tài khoản)")]
    [InlineData(AuditActions.AuthLoginFailed, " system ", "127.0.0.1", " system  (không có tài khoản)")]
    [InlineData(AuditActions.AuthLockout, "system", "127.0.0.1", "system (không có tài khoản)")]
    [InlineData(AuditActions.AuthLogin, "system", "127.0.0.1", "system (không có tài khoản)")]
    [InlineData(AuditActions.AccessDenied, "system", "127.0.0.1", "system (không có tài khoản)")] // có yêu cầu HTTP: không phải hệ thống
    [InlineData(AuditActions.SystemAuthEnabled, "system", null, "Hệ thống")]
    [InlineData(AuditActions.UserCreate, "system", null, "Hệ thống")] // create-admin (dòng lệnh)
    [InlineData(AuditActions.UserCreate, "System", null, "System (không có tài khoản)")]
    public void ActorDisplay_SystemLabel_OnlyForRealSystemEvents(string action, string userName, string? clientIp, string expected) =>
        Assert.Equal(expected, ActorDisplay.Of(Row(action, userName, clientIp)));

    [Fact]
    public void ActorDisplay_AccountUser_NamedSystem_ShowsAccountLabel() =>
        Assert.Equal("Tài khoản hệ thống (system)",
            ActorDisplay.Of(Row(AuditActions.AuthLogin, "system", "127.0.0.1", userId: "u-1") with { DisplayName = "Tài khoản hệ thống" }));

    [Fact]
    public async Task AuditPage_LoginFailedWithTypedSystemName_IsNotLabeledSystem_ButMigrationEventIs()
    {
        await using var app = await WebAppProcess.StartAsync();
        using (var anonymous = app.CreateAnonymousClient())
            foreach (var name in new[] { "system", " System ", "SYSTEM" })
                (await TestAuth.PostLoginAsync(anonymous, name, "sai-mat-khau")).Dispose();
        await using (var db = app.CreateDbContext())
            Assert.Equal(["SYSTEM", "System", "system"], (await db.AuditEvents.AsNoTracking().Where(x => x.Action == AuditActions.AuthLoginFailed)
                .Select(x => x.UserName).ToListAsync()).Order(StringComparer.Ordinal).ToArray()); // tên đã gõ (trang đăng nhập bỏ khoảng trắng đầu/cuối)
        using var approver = app.CreateClient(TestUser.Approver);
        var html = WebUtility.HtmlDecode(await approver.GetStringAsync($"/Audit?actionCode={AuditActions.AuthLoginFailed}"));
        var actors = Regex.Matches(html, @"data-audit-action=""Auth\.LoginFailed"">\s*<td[^>]*>[^<]*</td>\s*<td>([^<]*)</td>")
            .Select(m => m.Groups[1].Value).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(["SYSTEM (không có tài khoản)", "System (không có tài khoản)", "system (không có tài khoản)"], actors);
        var system = WebUtility.HtmlDecode(await approver.GetStringAsync($"/Audit?actionCode={AuditActions.SystemAuthEnabled}"));
        Assert.Matches(@"data-audit-action=""System\.AuthEnabled"">\s*<td[^>]*>[^<]*</td>\s*<td>Hệ thống</td>", system);
    }
}
