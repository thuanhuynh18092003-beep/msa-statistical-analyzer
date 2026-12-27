using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Core.Auditing;
using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Qr;
using MSA.Analyzer.Tests.Http;
using MSA.Analyzer.Tests.Task034;
using MSA.Analyzer.Tests.Task035;
using MSA.Analyzer.Tests.Task036;
using static MSA.Analyzer.Tests.Task044.QrSupport;

namespace MSA.Analyzer.Tests.Task044;

/// <summary>
/// TASK-044 trên ứng dụng chạy thật (Kestrel, Production, CSDL tạm riêng): ma trận 5 vai trò × 4 handler tem QR, mã trạng thái 400/403/404/409,
/// trang tiếng Việt có dấu, CSP không <c>'unsafe-inline'</c>, <c>Qr:Enabled=false</c> → 404 không ghi gì, giới hạn tần suất chung.
/// </summary>
public sealed partial class QrHttpTests
{
    internal static readonly string[] EnabledArgs =
        ["--AllowedHosts", "127.0.0.1;msa.nhamay.local", "--Qr:Enabled", "true", "--Qr:PublicBaseUrl", BaseUrl];

    private const string Runner = "u-nguoi-chay";
    private const string Requester = "u-nguoi-de-nghi";
    private const string RejectReason = "Thiếu hồ sơ hiệu chuẩn thiết bị đo";

    private static readonly string[] Handlers = ["QrRequest", "QrWithdraw", "QrApprove", "QrReject"];

    private static string Key(string handler) => $"/Pages/GRR/Results.cshtml|OnPost{handler}Async";

    private static Func<AnalyzerDbContext> Db(WebAppProcess app) => app.CreateDbContext;

    private static QrApprovalService TestSide(WebAppProcess app, AnalyzerDbContext db, string user) =>
        new(db, Eligibility(), Options, TestAudit.Trail(user));

    private static FormUrlEncodedContent Form(string antiforgery, params (string Key, string Value)[] fields) =>
        new(new[] { new KeyValuePair<string, string>("__RequestVerificationToken", antiforgery) }
            .Concat(fields.Select(f => new KeyValuePair<string, string>(f.Key, f.Value))));

    private static string Url(Guid study, Guid run, string handler) => $"/GRR/{study}/Results/{run}?handler={handler}";

    private static async Task<(Guid Study, Guid Run)> RunForAsync(WebAppProcess app, string handler, string roleUserId, string code)
    {
        var (study, run) = await SeedGrrAsync(Db(app), code, executedBy: Runner);
        if (handler == "QrRequest") return (study, run);
        // Rút: đề nghị của chính người dùng vai trò đó. Phê duyệt/từ chối: đề nghị của người khác.
        await using var db = app.CreateDbContext();
        var result = await TestSide(app, db, handler == "QrWithdraw" ? roleUserId : Requester).RequestAsync(study, run, 0, default);
        Assert.True(result.Succeeded, result.Message);
        return (study, run);
    }

    private static string Html(string body) => WebUtility.HtmlDecode(body);

    /// <summary>ADR-002 §9 mục 3 cho bốn handler mới: ô "–" → 403 tiếng Việt, CSDL không đổi, đúng một Access.Denied; ô "✓" → 302 và đúng sự kiện.</summary>
    [Fact]
    public async Task EveryRole_TimesEveryQrHandler_Forbidden403WithoutDbChange_OrSucceeds()
    {
        await using var app = await WebAppProcess.StartAsync(EnabledArgs);
        Assert.Equal(RoleMatrixHttpTests.QrHandlers.Where(h => h.StartsWith("/Pages/GRR/", StringComparison.Ordinal)).Order(StringComparer.Ordinal), Handlers.Concat(Task046.QrManageHttpTests.Handlers).Select(Key).Order(StringComparer.Ordinal));
        var failures = new List<string>();
        var cells = 0;
        var n = 0;
        foreach (var role in Roles.All)
        {
            var user = TestUser.ForRole(role);
            var userId = await TestAuth.EnsureUserAsync(app.DatabasePath, user);
            using var client = app.CreateClient(user);
            var antiforgery = WebAppProcess.Antiforgery(await client.GetStringAsync("/Account/ChangePassword"));
            foreach (var handler in Handlers)
            {
                var permission = PermissionDeclarationTests.Expected[Key(handler)];
                Assert.Equal(handler is "QrRequest" or "QrWithdraw" ? Permissions.AnalysisRun : Permissions.ResultApprove, permission);
                var allowed = RolePermissions.Of(role).Contains(permission);
                var (study, run) = await RunForAsync(app, handler, userId, $"QR-M{++n:D3}");
                var fields = new List<(string, string)> { ("expectedSequence", handler == "QrRequest" ? "0" : "1") };
                if (handler == "QrReject") fields.Add(("reason", RejectReason));
                var before = await RoleMatrixHttpTests.SnapshotAsync(app.DatabasePath);
                var mark = await RoleMatrixHttpTests.AuditMarkAsync(app.DatabasePath);
                using var response = await client.PostAsync(Url(study, run, handler), Form(antiforgery, [.. fields]));
                var after = await RoleMatrixHttpTests.SnapshotAsync(app.DatabasePath);
                var events = await RoleMatrixHttpTests.AuditSinceAsync(app.DatabasePath, mark);
                cells++;
                var what = $"{role} × {handler}";
                string[] expected = !allowed ? [AuditActions.AccessDenied] : handler switch
                {
                    "QrRequest" => [AuditActions.QrApprovalRequest],
                    "QrWithdraw" => [AuditActions.QrApprovalWithdraw],
                    "QrApprove" => [AuditActions.LabelCreate, AuditActions.QrApprove],
                    _ => [AuditActions.QrReject]
                };
                var actual = events.Select(e => e.Action).Order(StringComparer.Ordinal).ToArray();
                if (!expected.Order(StringComparer.Ordinal).SequenceEqual(actual)) failures.Add($"{what}: kiểm toán [{string.Join(", ", actual)}]");
                if (events.Any(e => e.UserName != user.UserName || e.UserId != userId)) failures.Add($"{what}: sự kiện không gắn {user.UserName}");
                if (allowed)
                {
                    if (response.StatusCode != HttpStatusCode.Redirect) failures.Add($"{what}: mong đợi 302, thực tế {(int)response.StatusCode}");
                    else if (response.Headers.Location?.OriginalString != $"/GRR/{study}/Results/{run}") failures.Add($"{what}: chuyển tới {response.Headers.Location}");
                    if (before == after) failures.Add($"{what}: thành công nhưng CSDL không đổi");
                }
                else
                {
                    if (response.StatusCode != HttpStatusCode.Forbidden) failures.Add($"{what}: mong đợi 403, thực tế {(int)response.StatusCode}");
                    else if (!Html(await response.Content.ReadAsStringAsync()).Contains("Không có quyền thực hiện thao tác này", StringComparison.Ordinal))
                        failures.Add($"{what}: 403 không có trang tiếng Việt");
                    if (before != after) failures.Add($"{what}: bị từ chối nhưng CSDL đã đổi");
                    if (events.Count == 1 && events[0].Outcome != AuditOutcomes.Denied) failures.Add($"{what}: Access.Denied có kết quả {events[0].Outcome}");
                }
            }
        }
        Assert.True(failures.Count == 0, $"{failures.Count}/{cells} ô sai:\n" + string.Join("\n", failures));
        Assert.Equal(Roles.All.Count * Handlers.Length, cells);
    }

    [GeneratedRegex("<section[^>]*id=\"qr-panel\"[\\s\\S]*?</section>")]
    private static partial Regex PanelSection();

    private static string Panel(string html) => PanelSection().Match(html) is { Success: true } m ? m.Value : throw new Xunit.Sdk.XunitException("Không thấy khối #qr-panel.");

    /// <summary>Luồng đầy đủ qua HTTP: đề nghị → các lỗi 400/403/404/409 → phê duyệt tạo tem; trang tiếng Việt; CSP; Người xem không thấy nút.</summary>
    [Fact]
    public async Task Flow_RequestErrorsApprove_VietnamesePage_CspWithoutInline()
    {
        await using var app = await WebAppProcess.StartAsync(EnabledArgs);
        var approverId = await TestAuth.EnsureUserAsync(app.DatabasePath, TestUser.Approver);
        var (study, run) = await SeedGrrAsync(Db(app), "QR-HTTP", executedBy: Runner);
        var (otherStudy, otherRun) = await SeedGrrAsync(Db(app), "QR-HTTP2", executedBy: approverId);
        using var engineer = app.CreateClient(TestUser.Engineer);
        using var approver = app.CreateClient(TestUser.Approver);
        using var viewer = app.CreateClient(TestUser.Viewer);
        var page = $"/GRR/{study}/Results/{run}";

        // Trang có khối Tem QR, tiếng Việt có dấu, không style/script nội tuyến; header CSP đích.
        using (var get = await engineer.GetAsync(page))
        {
            Assert.Equal(HttpStatusCode.OK, get.StatusCode);
            Task036CspHttpTests.AssertSecurityHeaders(get, "GET Results");
            var panel = Panel(await get.Content.ReadAsStringAsync());
            Assert.DoesNotContain("style=", panel, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("<script", panel, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(" on", Regex.Replace(panel, "\"[^\"]*\"", "\"\""), StringComparison.OrdinalIgnoreCase); // không thuộc tính onclick…
            var text = Html(panel);
            Assert.Contains("Tem QR", text, StringComparison.Ordinal);
            Assert.Contains("Đề nghị phê duyệt tem QR", text, StringComparison.Ordinal);
            Assert.Contains("Chưa có tem nào cho lần phân tích này.", text, StringComparison.Ordinal);
            Assert.DoesNotContain("qr-approve-form", panel, StringComparison.Ordinal);
        }
        var engineerToken = WebAppProcess.Antiforgery(await engineer.GetStringAsync(page));
        var approverToken = WebAppProcess.Antiforgery(await approver.GetStringAsync(page));

        using (var request = await engineer.PostAsync(Url(study, run, "QrRequest"), Form(engineerToken, ("expectedSequence", "0"))))
            Assert.Equal(HttpStatusCode.Redirect, request.StatusCode);
        var afterRequest = Html(await engineer.GetStringAsync(page));
        Assert.Contains("Đã gửi đề nghị phê duyệt tem QR.", afterRequest, StringComparison.Ordinal);
        Assert.Contains("Chờ phê duyệt", afterRequest, StringComparison.Ordinal);

        async Task<string> Expect(HttpClient client, string url, HttpContent content, HttpStatusCode status)
        {
            using var response = await client.PostAsync(url, content);
            var body = Html(await response.Content.ReadAsStringAsync());
            Assert.True(response.StatusCode == status, $"{url}: {(int)response.StatusCode}\n{body[..Math.Min(body.Length, 500)]}");
            Task036CspHttpTests.AssertSecurityHeaders(response, url);
            return body;
        }
        var counts = await Db(app)().QrApprovalEvents.CountAsync();
        Assert.Contains("Không thể đề nghị phê duyệt khi trạng thái phê duyệt là \"Chờ phê duyệt\".",
            await Expect(engineer, Url(study, run, "QrRequest"), Form(engineerToken, ("expectedSequence", "1")), HttpStatusCode.Conflict), StringComparison.Ordinal);
        Assert.Contains(QrApprovalService.ChangedMessage,
            await Expect(approver, Url(study, run, "QrApprove"), Form(approverToken, ("expectedSequence", "0")), HttpStatusCode.Conflict), StringComparison.Ordinal);
        Assert.Contains("Yêu cầu thiếu thông tin trạng thái phê duyệt. Hãy tải lại trang.",
            await Expect(approver, Url(study, run, "QrApprove"), Form(approverToken), HttpStatusCode.BadRequest), StringComparison.Ordinal);
        Assert.Contains("Lý do phải có ít nhất 10 ký tự.",
            await Expect(approver, Url(study, run, "QrReject"), Form(approverToken, ("expectedSequence", "1"), ("reason", "ngắn")), HttpStatusCode.BadRequest),
            StringComparison.Ordinal);
        // Run của Study khác → 404 (QR-C-RUN-MISMATCH), trang 404 tiếng Việt.
        await Expect(approver, Url(study, otherRun, "QrApprove"), Form(approverToken, ("expectedSequence", "1")), HttpStatusCode.NotFound);
        await using (var db = app.CreateDbContext()) Assert.Equal(counts, await db.QrApprovalEvents.CountAsync());

        // Bốn mắt: người phê duyệt chính là người chạy → 403 + đúng một Access.Denied, không dòng nghiệp vụ.
        await using (var db = app.CreateDbContext())
            Assert.True((await TestSide(app, db, Requester).RequestAsync(otherStudy, otherRun, 0, default)).Succeeded);
        var before = await RoleMatrixHttpTests.SnapshotAsync(app.DatabasePath);
        var mark = await RoleMatrixHttpTests.AuditMarkAsync(app.DatabasePath);
        Assert.Contains(QrApprovalService.FourEyesExecutorMessage, await Expect(approver, Url(otherStudy, otherRun, "QrApprove"),
            Form(WebAppProcess.Antiforgery(await approver.GetStringAsync($"/GRR/{otherStudy}/Results/{otherRun}")), ("expectedSequence", "1")),
            HttpStatusCode.Forbidden), StringComparison.Ordinal);
        Assert.Equal(before, await RoleMatrixHttpTests.SnapshotAsync(app.DatabasePath));
        var denied = Assert.Single(await RoleMatrixHttpTests.AuditSinceAsync(app.DatabasePath, mark));
        Assert.Equal((AuditActions.AccessDenied, AuditOutcomes.Denied), (denied.Action, denied.Outcome));
        Assert.Contains("Bạn là người chạy phân tích hoặc người đề nghị", Html(await approver.GetStringAsync($"/GRR/{otherStudy}/Results/{otherRun}")),
            StringComparison.Ordinal);

        // Phê duyệt tạo tem.
        using (var approve = await approver.PostAsync(Url(study, run, "QrApprove"), Form(approverToken, ("expectedSequence", "1"))))
            Assert.Equal(HttpStatusCode.Redirect, approve.StatusCode);
        await using var check = app.CreateDbContext();
        var label = await check.Labels.AsNoTracking().SingleAsync();
        Assert.StartsWith("HTTPS://MSA.NHAMAY.LOCAL/Q/", label.QrPayload, StringComparison.Ordinal);
        Assert.Equal("HTTPS://MSA.NHAMAY.LOCAL/Q/" + label.LookupCode, label.QrPayload);
        // Số tem theo ngày giờ địa phương của máy chủ (cùng máy với test).
        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(label.CreatedAtUtc, DateTimeKind.Utc), TimeZoneInfo.Local);
        Assert.Equal($"QR-{local:yyyyMMdd}-0001", label.DisplayNumber);
        var approvedPage = Html(await approver.GetStringAsync(page));
        Assert.Contains($"Đã phê duyệt và tạo tem {label.DisplayNumber}.", approvedPage, StringComparison.Ordinal);
        var approvedPanel = Html(Panel(await approver.GetStringAsync(page)));
        Assert.Contains(label.DisplayNumber, approvedPanel, StringComparison.Ordinal);
        Assert.Contains("ĐẠT", approvedPanel, StringComparison.Ordinal);
        Assert.Contains("Hiệu lực", approvedPanel, StringComparison.Ordinal);
        Assert.Contains("Đã phê duyệt", approvedPanel, StringComparison.Ordinal);
        Assert.DoesNotContain(label.LookupCode, approvedPanel, StringComparison.Ordinal); // mã tra cứu chưa hiện ở TASK-044 (tem in ở TASK-045)

        // Người xem: thấy khối (chỉ đọc), không có form.
        var viewerPanel = Panel(await viewer.GetStringAsync(page));
        Assert.DoesNotContain("<form", viewerPanel, StringComparison.Ordinal);
        Assert.Contains(label.DisplayNumber, viewerPanel, StringComparison.Ordinal);
    }

    /// <summary>[SPEC] §3.4: <c>Qr:Enabled=false</c> (mặc định) → không có khối Tem QR; mọi handler QR trả 404 với mọi vai trò, không ghi dòng nào, không Access.Denied.</summary>
    [Fact]
    public async Task Disabled_PanelHidden_HandlersAre404_ForEveryRole_NoRowsNoAudit()
    {
        await using var app = await WebAppProcess.StartAsync();
        var (study, run) = await SeedGrrAsync(Db(app), "QR-OFF", executedBy: Runner);
        using (var client = app.CreateClient(TestUser.Engineer))
        {
            var html = await client.GetStringAsync($"/GRR/{study}/Results/{run}");
            Assert.DoesNotContain("qr-panel", html, StringComparison.Ordinal);
        }
        foreach (var role in Roles.All)
        {
            using var client = app.CreateClient(TestUser.ForRole(role));
            var token = WebAppProcess.Antiforgery(await client.GetStringAsync("/Account/ChangePassword"));
            foreach (var handler in Handlers)
            {
                var before = await RoleMatrixHttpTests.SnapshotAsync(app.DatabasePath);
                var mark = await RoleMatrixHttpTests.AuditMarkAsync(app.DatabasePath);
                using var response = await client.PostAsync(Url(study, run, handler), Form(token, ("expectedSequence", "0"), ("reason", RejectReason)));
                Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{role} × {handler}: {(int)response.StatusCode}");
                Assert.Equal(before, await RoleMatrixHttpTests.SnapshotAsync(app.DatabasePath));
                Assert.Empty(await RoleMatrixHttpTests.AuditSinceAsync(app.DatabasePath, mark));
            }
        }
        await using var db = app.CreateDbContext();
        Assert.Equal(0, await db.QrApprovalEvents.CountAsync() + await db.QrEligibilityDecisions.CountAsync() + await db.Labels.CountAsync());
    }

    /// <summary>ADR-002 §4.7: handler QR nằm dưới giới hạn tần suất chung theo người dùng (vượt → 429 tiếng Việt, không ghi).</summary>
    [Fact]
    public async Task QrPosts_AreUnderGlobalRateLimit()
    {
        await using var app = await WebAppProcess.StartAsync([.. EnabledArgs, "--RateLimiting:GlobalPermitsPerMinute", "15"]);
        var (study, run) = await SeedGrrAsync(Db(app), "QR-RL", executedBy: Runner);
        using var client = app.CreateClient(TestUser.Engineer);
        var token = WebAppProcess.Antiforgery(await client.GetStringAsync($"/GRR/{study}/Results/{run}"));
        HttpResponseMessage? limited = null;
        var conflicts = 0;
        for (var i = 0; i < 25 && limited is null; i++)
        {
            var response = await client.PostAsync(Url(study, run, "QrRequest"), Form(token, ("expectedSequence", "7")));
            if (response.StatusCode == HttpStatusCode.Conflict) { conflicts++; response.Dispose(); }
            else limited = response;
        }
        Assert.NotNull(limited);
        using (limited)
        {
            Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
            Assert.Contains("Thao tác quá nhiều lần trong thời gian ngắn", Html(await limited.Content.ReadAsStringAsync()), StringComparison.Ordinal);
        }
        Assert.InRange(conflicts, 1, 15);
        await using var db = app.CreateDbContext();
        Assert.Equal(0, await db.QrApprovalEvents.CountAsync());
    }
}
