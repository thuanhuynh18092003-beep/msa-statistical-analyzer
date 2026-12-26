using System.Globalization;
using System.Net;
using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Core.Auditing;
using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Infrastructure.Entities;
using MSA.Analyzer.Infrastructure.Migrations;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Tests.Http;
using MSA.Analyzer.Tests.Task026;
using MSA.Analyzer.Tests.Task034;

namespace MSA.Analyzer.Tests.Task035;

/// <summary>
/// TASK-035 (ADR-002 §4.6, §9 mục 8–10) trên ứng dụng chạy thật (Kestrel, Production, CSDL tạm riêng): sự kiện đăng nhập/khóa/đăng xuất,
/// truy cập bị từ chối, trang Nhật ký kiểm toán (quyền, bộ lọc, chỉ đọc), thẻ Lịch sử thao tác, hiển thị người thực hiện và dữ liệu cũ.
/// </summary>
public sealed class AuditHttpTests
{
    private static HttpClient Anonymous(WebAppProcess app) => new(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = true, CookieContainer = new CookieContainer()
    })
    { BaseAddress = app.BaseAddress, Timeout = TimeSpan.FromMinutes(2) };

    private static string Text(string html) => WebUtility.HtmlDecode(html);

    [Fact]
    public async Task LoginFailures_Lockout_DeniedWhileLocked_Unlock_Login_Logout_AreAudited_WithoutPasswords()
    {
        await using var app = await WebAppProcess.StartAsync();
        var user = new TestUser("kiem.toan", Roles.MsaEngineer);
        var userId = await TestAuth.EnsureUserAsync(app.DatabasePath, user);
        var mark = await RoleMatrixHttpTests.AuditMarkAsync(app.DatabasePath);
        using var client = Anonymous(app);
        (await TestAuth.PostLoginAsync(client, "khong.ton.tai", "sai-mat-khau-0")).Dispose();
        for (var i = 1; i <= 5; i++) (await TestAuth.PostLoginAsync(client, user.UserName, "sai-mat-khau-" + i)).Dispose();
        using (var locked = await TestAuth.PostLoginAsync(client, user.UserName, TestUser.Password))
            Assert.Contains("Tài khoản đang tạm khóa", Text(await locked.Content.ReadAsStringAsync()));
        var events = await RoleMatrixHttpTests.AuditSinceAsync(app.DatabasePath, mark);
        Assert.Equal(
            [(AuditActions.AuthLoginFailed, AuditOutcomes.Failed, (string?)null, "khong.ton.tai"),
             (AuditActions.AuthLoginFailed, AuditOutcomes.Failed, userId, user.UserName), (AuditActions.AuthLoginFailed, AuditOutcomes.Failed, userId, user.UserName),
             (AuditActions.AuthLoginFailed, AuditOutcomes.Failed, userId, user.UserName), (AuditActions.AuthLoginFailed, AuditOutcomes.Failed, userId, user.UserName),
             (AuditActions.AuthLockout, AuditOutcomes.Failed, userId, user.UserName),
             (AuditActions.AuthLoginFailed, AuditOutcomes.Denied, userId, user.UserName)],
            events.Select(e => (e.Action, e.Outcome, e.UserId, e.UserName)).ToArray());

        // Quản trị mở khóa, đăng nhập lại thành công rồi đăng xuất.
        using var admin = app.CreateClient(TestUser.Admin);
        var adminId = await TestAuth.EnsureUserAsync(app.DatabasePath, TestUser.Admin);
        var edit = await admin.GetStringAsync($"/Admin/Users/{userId}/Edit");
        mark = await RoleMatrixHttpTests.AuditMarkAsync(app.DatabasePath);
        using (var unlock = await admin.PostAsync($"/Admin/Users/{userId}/Edit?handler=Unlock", new FormUrlEncodedContent([
                   new("__RequestVerificationToken", WebAppProcess.Antiforgery(edit)), new("ConcurrencyStamp", Hidden(edit, "ConcurrencyStamp"))])))
            Assert.Equal(HttpStatusCode.Redirect, unlock.StatusCode);
        using (var ok = await TestAuth.PostLoginAsync(client, user.UserName, TestUser.Password)) Assert.Equal(HttpStatusCode.Redirect, ok.StatusCode);
        var logoutPage = await client.GetStringAsync("/Account/Logout");
        using (var logout = await client.PostAsync("/Account/Logout", new FormUrlEncodedContent([new("__RequestVerificationToken", WebAppProcess.Antiforgery(logoutPage))])))
            Assert.Equal(HttpStatusCode.Redirect, logout.StatusCode);
        events = await RoleMatrixHttpTests.AuditSinceAsync(app.DatabasePath, mark);
        Assert.Equal([(AuditActions.UserUnlock, adminId), (AuditActions.AuthLogin, userId), (AuditActions.AuthLogout, userId)],
            events.Select(e => (e.Action, e.UserId!)).ToArray());

        await using (var db = app.CreateDbContext())
        {
            var all = await db.AuditEvents.AsNoTracking().Where(e => e.Action.StartsWith("Auth.")).ToListAsync();
            Assert.All(all, e => Assert.DoesNotContain("mat-khau", e.Details));
            Assert.All(all, e => Assert.DoesNotContain(TestUser.Password, e.Details));
            Assert.All(all, e => Assert.False(string.IsNullOrEmpty(e.CorrelationId)));
            Assert.All(all, e => Assert.True(e.ClientIp is "127.0.0.1" or "::1" or "::ffff:127.0.0.1", e.ClientIp));
        }
    }

    [Fact]
    public async Task AuditPage_RequiresAuditRead_Filters_IsReadOnly_AndStudyTab_AndExecutorDisplay_IncludingLegacyRuns()
    {
        await using var app = await WebAppProcess.StartAsync();
        Guid legacy, legacyRun;
        await using (var db = app.CreateDbContext()) (legacy, legacyRun) = await Task026Data.GrrWithRunAsync(db, "AUD-LEGACY");
        // Dữ liệu "trước khi có đăng nhập": run và Study không có người thực hiện.
        await using (var db = app.CreateDbContext())
        {
            // TASK-041: run chỉ thêm (trigger chặn UPDATE). Dựng run kiểu cũ bằng cách tạm gỡ trigger UPDATE rồi dựng lại ngay (chỉ trong test).
            var noUpdate = AnalysisRunTriggers.NoUpdateName("GrrAnalysisRuns");
            await db.ExecuteSqlRawInWriteTransactionAsync($"DROP TRIGGER \"{noUpdate}\"");
            await db.ExecuteSqlRawInWriteTransactionAsync("UPDATE GrrAnalysisRuns SET ExecutedByUserId = NULL WHERE StudyId = {0}", legacy);
            await db.ExecuteSqlRawInWriteTransactionAsync(AnalysisRunTriggers.CreateRunNoUpdate("GrrAnalysisRuns"));
            await db.ExecuteSqlRawInWriteTransactionAsync("UPDATE AnalysisStudies SET CreatedByUserId = NULL, UpdatedByUserId = NULL WHERE Id = {0}", legacy);
        }
        using var engineer = app.CreateClient(TestUser.Engineer);
        using var approver = app.CreateClient(TestUser.Approver);
        using var viewer = app.CreateClient(TestUser.Viewer);
        // Đăng nhập trước (phiên được tạo ở lần gọi đầu), để các mốc nhật ký dưới đây chỉ chứa sự kiện của thao tác được kiểm.
        foreach (var warm in new[] { engineer, approver, viewer }) (await warm.GetAsync("/Dashboard")).Dispose();
        var engineerId = await TestAuth.EnsureUserAsync(app.DatabasePath, TestUser.Engineer);
        var engineerLabel = $"Người thử {TestUser.Engineer.UserName} ({TestUser.Engineer.UserName})";

        // Dữ liệu cũ: "Không xác định (trước khi có đăng nhập)" trên Kết quả, Lịch sử, Chi tiết Study.
        var results = Text(await engineer.GetStringAsync($"/GRR/{legacy}/Results/{legacyRun}"));
        Assert.Contains("Người thực hiện: Không xác định (trước khi có đăng nhập)", results);
        var history = Text(await engineer.GetStringAsync($"/GRR/{legacy}/History"));
        Assert.Contains("<th scope=\"col\">Người thực hiện</th>", history);
        Assert.Contains("<td>Không xác định (trước khi có đăng nhập)</td>", history);
        var details = Text(await engineer.GetStringAsync($"/Studies/{legacy}"));
        Assert.Contains("<dd id=\"study-created-by\">Không xác định (trước khi có đăng nhập)</dd>", details);
        Assert.DoesNotContain("id=\"study-audit\"", details); // Kỹ sư không có audit.read
        Assert.DoesNotContain("id=\"nav-audit\"", details);

        // Thao tác mới qua giao diện: Kỹ sư tạo Study, nhập dữ liệu, phân tích → người thực hiện là Kỹ sư.
        Guid id;
        await using (var db = app.CreateDbContext())
        {
            id = await new StudyService(db).CreateAsync(Task026Data.GrrRequest("AUD-HTTP"));
            var service = new GrrWorksheetService(db);
            var (study, rows) = await service.LoadAsync(id);
            await service.SaveAsync(id, study.ConcurrencyToken, rows.Select((r, i) => r with { Measurement = Task031.Task031Db.Benchmark[i] }).ToList());
        }
        var worksheet = await engineer.GetStringAsync($"/GRR/{id}/Worksheet");
        long version;
        await using (var db = app.CreateDbContext()) version = (await db.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == id)).DatasetVersion;
        using (var analyze = await engineer.PostAsync($"/GRR/{id}/Worksheet?handler=Analyze", new FormUrlEncodedContent([
                   new("__RequestVerificationToken", WebAppProcess.Antiforgery(worksheet)), new("Token", WebAppProcess.StudyToken(worksheet)),
                   new("DatasetVersion", version.ToString(CultureInfo.InvariantCulture))])))
            Assert.Equal(HttpStatusCode.Redirect, analyze.StatusCode);
        Guid runId;
        await using (var db = app.CreateDbContext())
        {
            var run = await db.GrrAnalysisRuns.AsNoTracking().SingleAsync(x => x.StudyId == id);
            runId = run.Id;
            Assert.Equal(engineerId, run.ExecutedByUserId);
            Assert.Equal(1, await db.AuditEvents.CountAsync(x => x.Action == AuditActions.AnalysisRun && x.RunId == runId && x.UserId == engineerId && x.StudyId == id));
        }
        Assert.Contains($"Người thực hiện: {engineerLabel}", Text(await engineer.GetStringAsync($"/GRR/{id}/Results/{runId}")));
        Assert.Contains($"<td>{engineerLabel}</td>", Text(await engineer.GetStringAsync($"/GRR/{id}/History")));

        // Kỹ sư, Người xem: 403 và đúng một Access.Denied (của người đó, có đường dẫn); không đọc được nhật ký.
        foreach (var (client, who) in new[] { (engineer, TestUser.Engineer), (viewer, TestUser.Viewer) })
        {
            var mark = await RoleMatrixHttpTests.AuditMarkAsync(app.DatabasePath);
            using var forbidden = await client.GetAsync("/Audit?actionCode=Auth.Login");
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
            Assert.DoesNotContain("Auth.Login", await forbidden.Content.ReadAsStringAsync());
            var denied = Assert.Single(await RoleMatrixHttpTests.AuditSinceAsync(app.DatabasePath, mark));
            Assert.Equal((AuditActions.AccessDenied, AuditOutcomes.Denied, who.UserName), (denied.Action, denied.Outcome, denied.UserName));
            await using var db = app.CreateDbContext();
            var entry = await db.AuditEvents.AsNoTracking().OrderByDescending(x => x.OccurredAtUtc).FirstAsync(x => x.Action == AuditActions.AccessDenied && x.UserName == who.UserName);
            Assert.Contains("\"path\":\"/Audit\"", entry.Details);
            Assert.Contains("\"required\":[\"audit.read\"]", entry.Details);
        }

        // Người phê duyệt: đọc được; đọc không ghi gì (kể cả nhật ký).
        var before = await RoleMatrixHttpTests.AuditMarkAsync(app.DatabasePath);
        var snapshot = await RoleMatrixHttpTests.SnapshotAsync(app.DatabasePath);
        using (var page = await approver.GetAsync("/Audit"))
        {
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
            Assert.True(page.Headers.CacheControl?.NoStore);
            var html = Text(await page.Content.ReadAsStringAsync());
            Assert.Contains("<title>Nhật ký kiểm toán - MSA Phân tích thống kê</title>", html);
            Assert.Contains("id=\"nav-audit\"", html);
            Assert.Contains("data-audit-action=\"Analysis.Run\"", html);
            Assert.Contains("data-audit-action=\"Access.Denied\"", html);
            Assert.Contains("data-audit-action=\"System.AuthEnabled\"", html);
            Assert.Contains(engineerLabel, html);
            Assert.Contains("Hệ thống", html);
            Assert.Matches(@"<td class=""text-nowrap"">\d{2}/\d{2}/\d{4} \d{2}:\d{2}:\d{2}</td>", html);
            // Biểu mẫu POST duy nhất là Đăng xuất trên thanh trên cùng; trang nhật ký chỉ có form GET (lọc).
            Assert.Equal(1, System.Text.RegularExpressions.Regex.Count(html, "method=\"post\""));
            Assert.Contains("<form method=\"get\" class=\"filter-bar mb-3 flex-wrap\" id=\"audit-filter\">", html);
        }
        foreach (var (query, expected, absent) in new[]
                 {
                     ("actionCode=Analysis.Run", "data-audit-action=\"Analysis.Run\"", "data-audit-action=\"Access.Denied\""),
                     ("outcome=Denied", "data-audit-action=\"Access.Denied\"", "data-audit-action=\"Analysis.Run\""),
                     ($"userName={TestUser.Viewer.UserName}", "data-audit-action=\"Access.Denied\"", "data-audit-action=\"Analysis.Run\""),
                     ("study=AUD-HTTP", "data-audit-action=\"Analysis.Run\"", "data-audit-action=\"System.AuthEnabled\""),
                     ($"studyId={id}", "id=\"audit-scope\"", "data-audit-action=\"System.AuthEnabled\""),
                     ("fromDate=2000-01-01&toDate=2000-01-02", "id=\"audit-empty\"", "data-audit-id="),
                     ("fromDate=sai", "id=\"audit-filter-error\"", "data-audit-id="),
                     ("fromDate=2030-01-02&toDate=2030-01-01", "Từ ngày phải trước hoặc bằng Đến ngày.", "data-audit-id="),
                     ("actionCode=Khong.Co", "Hành động không hợp lệ.", "data-audit-id="),
                     ("pageNumber=999", "Trang 1 / 1", "id=\"audit-empty\""),
                 })
        {
            using var response = await approver.GetAsync("/Audit?" + query);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var html = Text(await response.Content.ReadAsStringAsync());
            Assert.True(html.Contains(expected, StringComparison.Ordinal), $"{query}: thiếu {expected}");
            Assert.False(html.Contains(absent, StringComparison.Ordinal), $"{query}: không được có {absent}");
        }
        // Thẻ Lịch sử thao tác của Study (audit.read) và người tạo/cập nhật.
        var tab = Text(await approver.GetStringAsync($"/Studies/{id}"));
        Assert.Contains("id=\"study-audit\"", tab);
        Assert.Contains("data-audit-action=\"Analysis.Run\"", tab);
        Assert.Contains($"href=\"/Audit?StudyId={id}\"", tab);
        Assert.Contains("id=\"nav-audit\"", tab);
        Assert.Equal(before, await RoleMatrixHttpTests.AuditMarkAsync(app.DatabasePath));
        Assert.Equal(snapshot, await RoleMatrixHttpTests.SnapshotAsync(app.DatabasePath));

        // POST tới trang chỉ đọc: 405 (không có thao tác sửa/xóa nhật ký).
        var token = WebAppProcess.Antiforgery(await approver.GetStringAsync("/Audit"));
        using (var post = await approver.PostAsync("/Audit", new FormUrlEncodedContent([new("__RequestVerificationToken", token)])))
            Assert.Equal(HttpStatusCode.MethodNotAllowed, post.StatusCode);
    }

    private static string Hidden(string html, string name) =>
        System.Text.RegularExpressions.Regex.Match(html, $"name=\"{name}\"[^>]*value=\"([^\"]*)\"|value=\"([^\"]*)\"[^>]*name=\"{name}\"") is { Success: true } m
            ? WebUtility.HtmlDecode(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value)
            : throw new InvalidOperationException($"Không thấy trường {name}.");
}
