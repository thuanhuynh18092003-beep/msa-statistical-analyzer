using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using MSA.Analyzer.Core.Auditing;
using MSA.Analyzer.Core.Qr;
using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Entities;
using MSA.Analyzer.Infrastructure.Qr;
using MSA.Analyzer.Tests.DevFix031a;
using MSA.Analyzer.Tests.Http;
using MSA.Analyzer.Tests.Reporting;
using MSA.Analyzer.Tests.Task034;
using MSA.Analyzer.Tests.Task035;
using MSA.Analyzer.Tests.Task036;
using MSA.Analyzer.Tests.Task044;
using MSA.Analyzer.Tests.Task045;
using MSA.Analyzer.Web.Hosting;
using MSA.Analyzer.Web.Pages.Labels;
using MSA.Analyzer.Web.Reporting;
using static MSA.Analyzer.Tests.Task044.QrSupport;

namespace MSA.Analyzer.Tests.Task046;

/// <summary>
/// TASK-046 trên ứng dụng chạy thật (Kestrel, Production, CSDL tạm riêng): in lại, thu hồi, tra cứu, khối "Tem QR", nhật ký (AC-QR-16, 17, 18, 22, 29, 32,
/// 34), BUG-083, QS-45-1, QS-45-3, và các ca bắt đột biến Q18, Q40, Q48 (QS-45-7).
/// </summary>
public sealed partial class QrManageHttpTests
{
    internal static readonly string[] Handlers = ["QrReprint", "QrRevokeLabel", "QrRevokeApproval"];
    private static readonly string[] EnabledArgs = QrHttpTests.EnabledArgs;
    private const string Reason = "Tem cũ bị rách, dán lại";

    private static QrApprovalService TestSide(AnalyzerDbContext db, string user) => new(db, Eligibility(), Options, TestAudit.Trail(user));

    private static async Task<(Guid Study, Guid Run, Label Label)> LabelledAsync(WebAppProcess app, string code)
    {
        var (study, run) = await SeedGrrAsync(app.CreateDbContext, code, executedBy: "u-nguoi-chay");
        return (study, run, await ApproveAsync(app, study, run, 0));
    }

    private static async Task<Label> ApproveAsync(WebAppProcess app, Guid study, Guid run, int sequence)
    {
        await using var db = app.CreateDbContext();
        Assert.True((await TestSide(db, "u-nguoi-de-nghi").RequestAsync(study, run, sequence, default)).Succeeded);
        var approved = await TestSide(db, "u-nguoi-duyet").ApproveAsync(study, run, sequence + 1, null, default);
        Assert.True(approved.Succeeded, approved.Message);
        return await db.Labels.AsNoTracking().SingleAsync(x => x.Id == approved.LabelId);
    }

    private static string Url(Guid study, Guid run, string handler) => $"/GRR/{study}/Results/{run}?handler={handler}";
    private static string Page(Guid study, Guid run) => $"/GRR/{study}/Results/{run}";
    private static string Text(string html) => WebUtility.HtmlDecode(html);
    private static async Task<string> TokenAsync(HttpClient client) => WebAppProcess.Antiforgery(await client.GetStringAsync("/Account/ChangePassword"));

    private static FormUrlEncodedContent Form(string? token, params (string Key, string Value)[] fields) =>
        new((token is null ? [] : new[] { new KeyValuePair<string, string>("__RequestVerificationToken", token) })
            .Concat(fields.Select(f => new KeyValuePair<string, string>(f.Key, f.Value))));

    private static FormUrlEncodedContent Fields(string handler, string? token, Guid label, string reason = Reason) => handler == "QrRevokeApproval"
        ? Form(token, ("expectedSequence", "2"), ("reason", reason)) : Form(token, ("labelId", label.ToString()), ("reason", reason));

    /// <summary>
    /// [SPEC] §2: 5 vai trò × 3 handler ghi + tra cứu. Ô cấm → 403, một Access.Denied, CSDL không đổi; ô được → 302 và đúng sự kiện. Ẩn danh → trang đăng
    /// nhập, không ghi. Thiếu antiforgery → 400, không ghi nghiệp vụ.
    /// </summary>
    [Fact]
    public async Task EveryRoleAndAnonymous_TimesEveryHandler()
    {
        await using var app = await WebAppProcess.StartAsync(EnabledArgs);
        var failures = new List<string>();
        var n = 0;
        foreach (var role in Roles.All)
        {
            var user = TestUser.ForRole(role);
            var userId = await TestAuth.EnsureUserAsync(app.DatabasePath, user);
            using var client = app.CreateClient(user);
            var token = await TokenAsync(client);
            foreach (var handler in Handlers)
            {
                var permission = PermissionDeclarationTests.Expected[$"/Pages/GRR/Results.cshtml|OnPost{handler}Async"];
                Assert.Equal(handler == "QrReprint" ? Permissions.QrPrint : Permissions.QrRevoke, permission);
                var allowed = RolePermissions.Of(role).Contains(permission);
                Assert.Equal(role == Roles.Approver || role == Roles.MsaEngineer && handler == "QrReprint", allowed);
                var (study, run, label) = await LabelledAsync(app, $"QL-{++n:D2}");
                var what = $"{role} × {handler}";
                var before = await RoleMatrixHttpTests.SnapshotAsync(app.DatabasePath);
                var mark = await RoleMatrixHttpTests.AuditMarkAsync(app.DatabasePath);
                using (var noToken = await client.PostAsync(Url(study, run, handler), Fields(handler, null, label.Id)))
                    if (noToken.StatusCode != (allowed ? HttpStatusCode.BadRequest : HttpStatusCode.Forbidden)) failures.Add($"{what} thiếu antiforgery: {(int)noToken.StatusCode}");
                if (before != await RoleMatrixHttpTests.SnapshotAsync(app.DatabasePath)) failures.Add($"{what} thiếu antiforgery: CSDL đổi");
                mark = await RoleMatrixHttpTests.AuditMarkAsync(app.DatabasePath);
                using var response = await client.PostAsync(Url(study, run, handler), Fields(handler, token, label.Id));
                var events = await RoleMatrixHttpTests.AuditSinceAsync(app.DatabasePath, mark);
                string[] expected = !allowed ? [AuditActions.AccessDenied] : handler switch
                {
                    "QrReprint" => [AuditActions.LabelCreate, AuditActions.LabelReprint],
                    "QrRevokeLabel" => [AuditActions.LabelRevoke],
                    _ => [AuditActions.QrApprovalRevoke]
                };
                if (!expected.SequenceEqual(events.Select(e => e.Action).Order(StringComparer.Ordinal))) failures.Add($"{what}: kiểm toán [{string.Join(", ", events.Select(e => e.Action))}]");
                if (events.Any(e => e.UserId != userId)) failures.Add($"{what}: sai người thực hiện");
                if (response.StatusCode != (allowed ? HttpStatusCode.Redirect : HttpStatusCode.Forbidden)) failures.Add($"{what}: {(int)response.StatusCode}");
                if (allowed == (before == await RoleMatrixHttpTests.SnapshotAsync(app.DatabasePath))) failures.Add($"{what}: CSDL sai kỳ vọng");
            }
            // Tra cứu: mọi vai trò đọc được, không ghi gì.
            var (_, _, seen) = await LabelledAsync(app, $"QL-TC{n}");
            var beforeLookup = await RoleMatrixHttpTests.SnapshotAsync(app.DatabasePath);
            var lookupMark = await RoleMatrixHttpTests.AuditMarkAsync(app.DatabasePath);
            using (var lookup = await client.GetAsync("/q/" + seen.LookupCode))
                if (lookup.StatusCode != HttpStatusCode.OK) failures.Add($"{role} × tra cứu: {(int)lookup.StatusCode}");
            if (beforeLookup != await RoleMatrixHttpTests.SnapshotAsync(app.DatabasePath) || (await RoleMatrixHttpTests.AuditSinceAsync(app.DatabasePath, lookupMark)).Count > 0)
                failures.Add($"{role} × tra cứu: có ghi CSDL");
        }
        var (aStudy, aRun, aLabel) = await LabelledAsync(app, "QL-AN");
        var anonymousBefore = await RoleMatrixHttpTests.SnapshotAsync(app.DatabasePath);
        using (var anonymous = app.CreateAnonymousClient())
        {
            foreach (var handler in Handlers)
                using (var response = await anonymous.PostAsync(Url(aStudy, aRun, handler), Fields(handler, null, aLabel.Id)))
                    if (response.StatusCode != HttpStatusCode.Redirect || !response.Headers.Location!.ToString().Contains("/Account/Login", StringComparison.Ordinal))
                        failures.Add($"ẩn danh × {handler}: {(int)response.StatusCode}");
            foreach (var code in new[] { aLabel.LookupCode, "sai-mau", new string('A', 26) })
                using (var response = await anonymous.GetAsync("/q/" + code))
                {
                    if (response.StatusCode != HttpStatusCode.Redirect) failures.Add($"ẩn danh × /q: {(int)response.StatusCode}");
                    // Quay lại đúng URL sau khi đăng nhập; không để lộ tem có tồn tại hay không.
                    Assert.EndsWith("/Account/Login?ReturnUrl=%2Fq%2F" + code, response.Headers.Location!.ToString(), StringComparison.OrdinalIgnoreCase);
                }
        }
        Assert.Equal(anonymousBefore, await RoleMatrixHttpTests.SnapshotAsync(app.DatabasePath));
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    /// <summary>AC-QR-16: quét QR khi chưa đăng nhập → đăng nhập → đúng trang tem.</summary>
    [Fact]
    public async Task Lookup_AnonymousSignsIn_ReturnsToLabel()
    {
        await using var app = await WebAppProcess.StartAsync(EnabledArgs);
        var (_, _, label) = await LabelledAsync(app, "TC-DN");
        await TestAuth.EnsureUserAsync(app.DatabasePath, TestUser.Viewer);
        using var client = app.CreateAnonymousClient();
        var path = new Uri(label.QrPayload).AbsolutePath; // /Q/… chữ hoa như trong QR
        Assert.StartsWith("/Q/", path, StringComparison.Ordinal);
        using var first = await client.GetAsync(path);
        var login = first.Headers.Location!.IsAbsoluteUri ? first.Headers.Location.PathAndQuery : first.Headers.Location.ToString();
        var form = await client.GetStringAsync(login);
        using var signedIn = await client.PostAsync(login, Form(WebAppProcess.Antiforgery(form), ("UserName", TestUser.Viewer.UserName), ("Password", TestUser.Password)));
        Assert.Equal((HttpStatusCode.Redirect, path), (signedIn.StatusCode, signedIn.Headers.Location!.ToString()));
        Assert.Contains(label.DisplayNumber, await client.GetStringAsync(path), StringComparison.Ordinal);
    }

    [GeneratedRegex("<section[^>]*id=\"qr-panel\"[\\s\\S]*?</section>")]
    private static partial Regex PanelSection();
    private static string Panel(string html) => Text(PanelSection().Match(html).Value);
    private static string Row(string html, Guid label) => Text(Regex.Match(html, $"<tr data-label-id=\"{label}\">[\\s\\S]*?</tr>").Value);

    /// <summary>Mã sai mẫu và mã không có: cùng một trang 404 (từng byte trừ token), không lặp lại mã, một dòng log mỗi lần, không ghi CSDL.</summary>
    [Fact]
    public async Task Lookup_NotFound_IsOneIdenticalPage_Logged_NotAudited()
    {
        await using var app = await WebAppProcess.StartAsync(EnabledArgs);
        await LabelledAsync(app, "TC-404");
        using var client = app.CreateClient(TestUser.Viewer);
        await client.GetStringAsync("/Account/ChangePassword");
        var before = await RoleMatrixHttpTests.SnapshotAsync(app.DatabasePath);
        var bodies = new HashSet<string>();
        foreach (var path in new[] { "/q", "/q/", "/q/ABC", "/q/" + new string('A', 26), "/q/" + new string('a', 26), "/q/" + new string('1', 26), "/q/a/b/c", "/q/%3Cb%3Edau-hieu-ma-la", "/q/" + new string('Z', 500) })
        {
            using var response = await client.GetAsync(path);
            Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{path}: {(int)response.StatusCode}");
            Task036CspHttpTests.AssertSecurityHeaders(response, path);
            Assert.True(response.Headers.CacheControl!.NoStore);
            var html = await response.Content.ReadAsStringAsync();
            Assert.Contains("Không tìm thấy tem", Text(html), StringComparison.Ordinal);
            Assert.DoesNotContain("dau-hieu-ma-la", html, StringComparison.Ordinal);
            bodies.Add(Regex.Replace(html, "name=\"__RequestVerificationToken\"[^>]*>", ""));
        }
        Assert.Single(bodies);
        Assert.Equal(before, await RoleMatrixHttpTests.SnapshotAsync(app.DatabasePath));
        const string Logged = "Tra cuu tem khong thay: Code=ABC CodeLength=3 User=";
        Assert.Contains(Logged + TestUser.Viewer.UserName, await app.WaitForLogAsync(Logged), StringComparison.Ordinal);
    }

    /// <summary>
    /// Luồng qua HTTP: mở tem → in lại (lỗi 400 giữ chữ đã gõ, biểu mẫu mở sẵn; 409; thành công) → tra cứu → thu hồi tem → thu hồi phê duyệt; nút theo vai
    /// trò; ngày trên trang tra cứu trùng tem; không mã nội tuyến; nhật ký lọc được từng hành động (AC-QR-34).
    /// </summary>
    [Fact]
    public async Task Flow_ReprintLookupRevoke_PanelPerRole_AuditFilter()
    {
        await using var app = await WebAppProcess.StartAsync(EnabledArgs);
        var (study, run, label) = await LabelledAsync(app, "LUONG");
        using var engineer = app.CreateClient(TestUser.Engineer);
        using var approver = app.CreateClient(TestUser.Approver);
        using var viewer = app.CreateClient(TestUser.Viewer);
        var page = Page(study, run);
        var engineerHtml = await engineer.GetStringAsync(page);
        var (engineerToken, approverToken) = (WebAppProcess.Antiforgery(engineerHtml), WebAppProcess.Antiforgery(await approver.GetStringAsync(page)));
        Assert.Empty(InlineCodeScanner.Find(engineerHtml));
        Assert.Contains(">In lại</summary>", Row(engineerHtml, label.Id), StringComparison.Ordinal);
        Assert.DoesNotContain("Thu hồi", Panel(engineerHtml), StringComparison.Ordinal);
        Assert.DoesNotContain(label.LookupCode, engineerHtml, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Chưa mở", Row(engineerHtml, label.Id), StringComparison.Ordinal);
        var approverHtml = await approver.GetStringAsync(page);
        Assert.Contains("Thu hồi tem</summary>", Row(approverHtml, label.Id), StringComparison.Ordinal);
        Assert.Contains("Thu hồi phê duyệt</summary>", Panel(approverHtml), StringComparison.Ordinal);
        var viewerPanel = Panel(await viewer.GetStringAsync(page));
        Assert.DoesNotContain("<form", viewerPanel, StringComparison.Ordinal);
        Assert.DoesNotContain("<details", viewerPanel, StringComparison.Ordinal);

        // Chưa mở lần nào.
        var lookupPath = "/q/" + label.LookupCode;
        var lookup = await viewer.GetStringAsync(lookupPath);
        Assert.Contains("Tem này chưa từng được mở để in.", Text(lookup), StringComparison.Ordinal);
        Assert.Contains("data-state=\"Valid\"", lookup, StringComparison.Ordinal);
        using (var open = await engineer.PostAsync($"/Labels/{label.Id}?handler=Open", Form(engineerToken)))
        {
            Assert.Equal(HttpStatusCode.OK, open.StatusCode);
            var texts = LabelRendererTests.Texts(await open.Content.ReadAsStringAsync());
            // OBS-5: hai ngày trên trang tra cứu trùng ngày trên tem, có nhãn múi giờ.
            var content = LabelContentBuilder.ReadGrr(label.ContentJson)!;
            Assert.Contains("Phân tích " + content.AnalysisDate, texts);
            Assert.Contains($"id=\"lookup-analysis-date\">{content.AnalysisDate} ({content.TimeZone})<", Text(lookup), StringComparison.Ordinal);
            Assert.Contains($"id=\"lookup-approval-date\">{content.ApprovalDate} ({content.TimeZone})<", Text(lookup), StringComparison.Ordinal);
        }
        using (var response = await viewer.GetAsync(lookupPath))
        {
            Task036CspHttpTests.AssertSecurityHeaders(response, "tra cứu");
            Assert.True(response.Headers.CacheControl!.NoStore);
            lookup = await response.Content.ReadAsStringAsync();
        }
        Assert.Empty(InlineCodeScanner.Find(lookup));
        Assert.DoesNotContain("chưa từng được mở", Text(lookup), StringComparison.Ordinal);
        Assert.Contains("1 lần; lần cuối", Row(lookup, label.Id), StringComparison.Ordinal);
        Assert.Contains("(trang tem)", Row(lookup, label.Id), StringComparison.Ordinal);
        foreach (var part in new[] { run.ToString(), "LUONG", "Hợp lệ", "QR-G-PASS", Eligibility().ConfigFingerprint, "26/12/2026 09:00:00 UTC", "10 × 3 × 3", "5,0000" })
            Assert.Contains(part, Text(lookup), StringComparison.Ordinal);
        Assert.DoesNotContain("/Labels/", lookup, StringComparison.Ordinal);
        Assert.DoesNotContain("qr-matrix", lookup, StringComparison.Ordinal);
        Assert.Contains("không", await (await engineer.GetAsync("/q/" + new string('B', 26))).Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);

        async Task<string> Post(HttpClient client, string token, string handler, Guid target, string reason, HttpStatusCode status)
        {
            using var response = await client.PostAsync(Url(study, run, handler), Fields(handler, token, target, reason));
            Assert.True(response.StatusCode == status, $"{handler}: {(int)response.StatusCode}");
            return await response.Content.ReadAsStringAsync();
        }
        var shortReason = Row(await Post(engineer, engineerToken, "QrReprint", label.Id, "ngắn <b>", HttpStatusCode.BadRequest), label.Id);
        Assert.Matches("<details class=\"qr-action qr-reprint\" open", shortReason);
        Assert.Contains("ngắn <b></textarea>", shortReason, StringComparison.Ordinal);
        shortReason = Row(await Post(approver, approverToken, "QrRevokeLabel", label.Id, "ngắn", HttpStatusCode.BadRequest), label.Id);
        Assert.Matches("<details class=\"qr-action qr-revoke\" open", shortReason);
        Assert.DoesNotMatch("<details class=\"qr-action qr-reprint\" open", shortReason);
        Assert.Matches("id=\"qr-revoke-approval\" open", Panel(await Post(approver, approverToken, "QrRevokeApproval", label.Id, "ngắn", HttpStatusCode.BadRequest)));
        using (var missing = await engineer.PostAsync(Url(study, run, "QrReprint"), Form(engineerToken, ("labelId", "x"), ("reason", Reason)))) Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Contains(QrApprovalService.LabelNotFoundMessage, Text(await Post(engineer, engineerToken, "QrReprint", Guid.NewGuid(), Reason, HttpStatusCode.NotFound)), StringComparison.Ordinal);

        await Post(engineer, engineerToken, "QrReprint", label.Id, Reason, HttpStatusCode.Redirect);
        await using var db = app.CreateDbContext();
        var next = await db.Labels.AsNoTracking().SingleAsync(x => x.SupersedesLabelId == label.Id);
        var after = await engineer.GetStringAsync(page);
        Assert.Contains($"Đã tạo tem {next.DisplayNumber} thay cho tem {label.DisplayNumber}.", Text(after), StringComparison.Ordinal);
        Assert.Contains($"Đã thay thế bởi {next.DisplayNumber}", Row(after, label.Id), StringComparison.Ordinal);
        Assert.DoesNotContain("<form", Row(after, label.Id), StringComparison.Ordinal);
        Assert.Contains("Mở tem", Row(after, next.Id), StringComparison.Ordinal);
        Assert.Contains(QrRuleCodes.ProcessLabelSuperseded, await Post(engineer, engineerToken, "QrReprint", label.Id, Reason, HttpStatusCode.Conflict), StringComparison.Ordinal);
        lookup = await viewer.GetStringAsync(lookupPath);
        Assert.Contains("data-state=\"Superseded\"", lookup, StringComparison.Ordinal);
        Assert.Contains($"href=\"/q/{next.LookupCode}\"", lookup, StringComparison.Ordinal);

        // Q48 (QS-45-7): thu hồi riêng một tem trong khi phê duyệt còn hiệu lực → không còn nút nào của tem đó.
        await Post(approver, approverToken, "QrRevokeLabel", next.Id, Reason, HttpStatusCode.Redirect);
        after = await approver.GetStringAsync(page);
        var revoked = Row(after, next.Id);
        Assert.Contains("Đã thu hồi", revoked, StringComparison.Ordinal);
        Assert.DoesNotContain("<form", revoked, StringComparison.Ordinal);
        Assert.DoesNotContain("Mở tem", revoked, StringComparison.Ordinal);
        Assert.Contains("id=\"qr-no-live-label\"", after, StringComparison.Ordinal);
        lookup = Text(await viewer.GetStringAsync("/q/" + next.LookupCode));
        Assert.Contains("data-state=\"Revoked\"", lookup, StringComparison.Ordinal);
        Assert.Contains("Lý do: " + Reason, lookup, StringComparison.Ordinal);

        await Post(approver, approverToken, "QrRevokeApproval", next.Id, Reason, HttpStatusCode.Redirect);
        after = Text(await approver.GetStringAsync(page));
        Assert.Contains("Đã thu hồi phê duyệt và 1 tem của lần phê duyệt này.", after, StringComparison.Ordinal);
        Assert.Contains("data-qr-state=\"Revoked\"", after, StringComparison.Ordinal);

        // AC-QR-34: người có audit.read lọc được từng hành động; người khác 403.
        foreach (var action in new[] { AuditActions.LabelReprint, AuditActions.LabelRevoke, AuditActions.QrApprovalRevoke })
        {
            var html = Text(await approver.GetStringAsync("/Audit?actionCode=" + action));
            Assert.Contains($"<option value=\"{action}\" selected", html, StringComparison.Ordinal);
            Assert.Contains(AuditActions.DisplayName(action), html, StringComparison.Ordinal);
            Assert.NotEqual(action, AuditActions.DisplayName(action));
            Assert.Contains(Reason, html, StringComparison.Ordinal);
            Assert.DoesNotContain(next.LookupCode, html, StringComparison.Ordinal);
        }
        using (var denied = await engineer.GetAsync("/Audit")) Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
    }

    [Fact]
    public async Task ReprintOverUserLimit_Is429_WithRetryAfter_KeepsText()
    {
        await using var app = await WebAppProcess.StartAsync([.. EnabledArgs, "--Qr:Reprint:MaxPerUserPerHour", "1"]);
        var (study, run, label) = await LabelledAsync(app, "IL-429");
        using var client = app.CreateClient(TestUser.Engineer);
        var token = await TokenAsync(client);
        using (var first = await client.PostAsync(Url(study, run, "QrReprint"), Fields("QrReprint", token, label.Id))) Assert.Equal(HttpStatusCode.Redirect, first.StatusCode);
        await using var db = app.CreateDbContext();
        var next = await db.Labels.AsNoTracking().SingleAsync(x => x.SupersedesLabelId == label.Id);
        using var second = await client.PostAsync(Url(study, run, "QrReprint"), Fields("QrReprint", token, next.Id));
        Assert.Equal(HttpStatusCode.TooManyRequests, second.StatusCode);
        Assert.InRange(second.Headers.RetryAfter!.Delta!.Value.TotalSeconds, 3000, 3600);
        var html = await second.Content.ReadAsStringAsync();
        Assert.Contains(QrApprovalService.ReprintUserLimitMessage(1), Text(html), StringComparison.Ordinal);
        Assert.Contains(Reason + "</textarea>", Row(html, next.Id), StringComparison.Ordinal);
        Assert.Equal(2, await db.Labels.CountAsync());
    }

    /// <summary>
    /// BUG-083: <c>Qr:Enabled=false</c> → mọi đường dẫn QR (kể cả GET với tên handler POST, HEAD, tên lạ) trả 404, không ghi kiểm toán. Tra cứu tem đã có và
    /// trang Kết quả vẫn chạy.
    /// </summary>
    [Fact]
    public async Task Disabled_EveryQrRouteIs404_NoAudit_LookupAndResultsStillWork()
    {
        await using var app = await WebAppProcess.StartAsync();
        var (study, run, label) = await LabelledAsync(app, "TAT");
        foreach (var role in Roles.All)
        {
            using var client = app.CreateClient(TestUser.ForRole(role));
            var token = await TokenAsync(client);
            var before = await RoleMatrixHttpTests.SnapshotAsync(app.DatabasePath);
            var mark = await RoleMatrixHttpTests.AuditMarkAsync(app.DatabasePath);
            foreach (var query in new[] { "", "?handler=Open", "?handler=open", "?handler=PdfLabel", "?handler=PdfA4", "?handler=La", "?handler=", "?handler=Open&handler=PdfA4" })
                foreach (var method in new[] { HttpMethod.Get, HttpMethod.Head, HttpMethod.Post })
                {
                    using var request = new HttpRequestMessage(method, $"/Labels/{label.Id}{query}") { Content = method == HttpMethod.Post ? Form(token) : null };
                    using var response = await client.SendAsync(request);
                    Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{role} {method} {query}: {(int)response.StatusCode}");
                }
            foreach (var handler in Handlers)
                using (var response = await client.PostAsync(Url(study, run, handler), Fields(handler, token, label.Id)))
                    Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{role} {handler}: {(int)response.StatusCode}");
            Assert.Contains(label.DisplayNumber, await client.GetStringAsync("/q/" + label.LookupCode), StringComparison.Ordinal);
            Assert.DoesNotContain("qr-panel", await client.GetStringAsync(Page(study, run)), StringComparison.Ordinal);
            Assert.Equal(before, await RoleMatrixHttpTests.SnapshotAsync(app.DatabasePath));
            Assert.Empty(await RoleMatrixHttpTests.AuditSinceAsync(app.DatabasePath, mark));
        }
    }

    // ───────────── QS-45-1: Qr:* ─────────────

    private static QrOptions Read(params (string Key, string? Value)[] values) => QrOptions.FromConfiguration(new ConfigurationBuilder()
        .AddInMemoryCollection(new[] { ("Qr:Enabled", (string?)"true"), ("Qr:PublicBaseUrl", BaseUrl), ("AllowedHosts", "msa.nhamay.local") }
            .Concat(values).GroupBy(v => v.Item1).Select(g => new KeyValuePair<string, string?>(g.Key, g.Last().Item2))).Build());

    [Theory]
    [InlineData("Qr:Label:MarginMm:Zzz", false)]
    [InlineData("Qr:Label:MarginMm:Zzz:Sau", false)]
    [InlineData("Qr:Label:La:Sau", false)]
    [InlineData("Qr:Enabled:Zzz", true)]
    [InlineData("Qr:PublicBaseUrl:Zzz", true)]
    [InlineData("Qr:Approval:ReasonMinLength:Zzz", true)]
    [InlineData("Qr:Approval:La:Sau", true)]
    [InlineData("Qr:Reprint:MaxPerRunPerDay:Zzz", true)]
    [InlineData("Qr:Reprint:La", true)]
    [InlineData("Qr:Zzz", true)]
    [InlineData("Qr:Zzz:A", true)]
    [InlineData("Qr:Zzz:A:B", true)] // DEV-FIX-085 (QS-46-2): nhóm lạ
    [InlineData("Qr:Zzz:A:B:C", true)]
    public void UnknownNestedKey_StopsStartup_NamingFullKey(string key, bool alsoWhenDisabled)
    {
        var error = Assert.Throws<InvalidOperationException>(() => Read((key, "bi-mat-77")));
        Assert.Contains($"'{key}'", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("bi-mat-77", error.Message, StringComparison.Ordinal);
        if (alsoWhenDisabled) Assert.Throws<InvalidOperationException>(() => Read((key, "1"), ("Qr:Enabled", "false")));
        else Assert.False(Read((key, "1"), ("Qr:Enabled", "false")).Enabled);
    }

    /// <summary>DEV-FIX-085 (QS-46-2): một nhóm lạ có nhiều khóa và một khóa nhóm có giá trị → nêu đủ, mỗi khóa một lần, không lộ giá trị.</summary>
    [Fact]
    public void UnknownGroup_NamesEveryKeyOnce()
    {
        var message = Assert.Throws<InvalidOperationException>(() => Read(("Qr:Zzz:A:B", "bi-mat-77"), ("Qr:Zzz:A:C", "bi-mat-77"), ("Qr:Zzz:D", ""),
            ("Qr:Yyy", "bi-mat-77"), ("Qr:Yyy:E", "bi-mat-77"), ("Qr:Reprint", "bi-mat-77"))).Message;
        foreach (var key in new[] { "Qr:Zzz:A:B", "Qr:Zzz:A:C", "Qr:Zzz:D", "Qr:Yyy", "Qr:Yyy:E", "Qr:Reprint" })
            Assert.Equal(2, message.Split($"'{key}'").Length);
        Assert.Equal(7, message.Split("Cấu hình '").Length);
        Assert.DoesNotContain("bi-mat-77", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Qr:Criteria:Grr:MinParts:Zzz")]
    [InlineData("Qr:Criteria:Arr:Enabled:Zzz")]
    public void UnknownNestedCriteriaKey_StopsStartup(string key) => Assert.Throws<QrCriteriaConfigurationException>(() => QrCriteriaOptions.FromConfiguration(
        new ConfigurationBuilder().AddInMemoryCollection([new(key, "1")]).Build().GetSection("Qr:Criteria").AsEnumerable(makePathsRelative: true)));

    [Fact]
    public void ReprintOptions_DefaultsAndLimits()
    {
        var options = Read();
        Assert.Equal((10, 10, 3), (options.ReprintReasonMinLength, options.ReprintMaxPerUserPerHour, options.ReprintMaxPerRunPerDay));
        options = Read(("Qr:Reprint:ReasonMinLength", "15"), ("Qr:Reprint:MaxPerUserPerHour", "1000"), ("Qr:Reprint:MaxPerRunPerDay", "1"));
        Assert.Equal((15, 1000, 1), (options.ReprintReasonMinLength, options.ReprintMaxPerUserPerHour, options.ReprintMaxPerRunPerDay));
        foreach (var (key, value) in new[] { ("Qr:Reprint:ReasonMinLength", "501"), ("Qr:Reprint:MaxPerUserPerHour", "1001"), ("Qr:Reprint:MaxPerRunPerDay", "0"), ("Qr:Reprint:MaxPerRunPerDay", "-3"), ("Qr:Reprint:MaxPerRunPerDay", "3,5") })
            Assert.Contains($"'{key}'", Assert.Throws<InvalidOperationException>(() => Read((key, value))).Message, StringComparison.Ordinal);
    }

    // ───────────── QS-45-7: Q18, Q40 ─────────────

    /// <summary>
    /// Q18: chữ mà phông thật rộng hơn bảng ước lượng của bố cục (Ǆ của Arial rộng khoảng 1,3 em, bảng tính 1,04 em) → PDF thu nhỏ, dòng nằm trong lề tem.
    /// </summary>
    [Fact]
    public void Q18_TextWiderThanEstimate_IsShrunkInPdf_InsideLabel()
    {
        ReportFixtures.EnsurePdfFont();
        var wide = new string('\u01C4', 20);
        var content = new GrrLabelContent("web-v1", "MSA GR&R", "ĐẠT", wide, "1a2b3c4d", "27/12/2026", "28/12/2026", "5,0000%", "20", "N/A", "UTC+7");
        var source = LabelRendererTests.Source(content: content);
        var planned = Assert.Single(LabelLayout.Create(source, 29).Lines, l => l.Text == wide);
        var drawn = Assert.Single(PdfLayoutInspector.Read(LabelPdfRenderer.RenderLabel(source))[0].Texts, t => t.Text == wide);
        const double Mm = 25.4 / 72;
        using var graphics = PdfSharp.Drawing.XGraphics.CreateMeasureContext(new PdfSharp.Drawing.XSize(1000, 1000), PdfSharp.Drawing.XGraphicsUnit.Point, PdfSharp.Drawing.XPageDirection.Downwards);
        double Right(double size) => (drawn.X + graphics.MeasureString(wide, new PdfSharp.Drawing.XFont("MSA Report", size,
            planned.Bold ? PdfSharp.Drawing.XFontStyleEx.Bold : PdfSharp.Drawing.XFontStyleEx.Regular)).Width) * Mm;
        Assert.True(Right(planned.SizeMm / Mm) > 50 - 2 + 0.5, "ca thử không còn làm chữ tràn, cần đổi ký tự");
        Assert.InRange(Right(drawn.Size), 40, 50 - 2 + 0.05);
    }

    /// <summary>Q40: chính trang tem đặt no-store; gọi thẳng handler vì antiforgery của form trên trang cũng đặt header này và che lỗi.</summary>
    [Fact]
    public async Task Q40_LabelPage_SetsNoStoreItself()
    {
        ReportFixtures.EnsurePdfFont();
        await using var database = await GateDb.CreateAsync();
        var (_, _, labelId) = await LabelActionServiceTests.LabelledAsync(database, "Q40");
        await using var db = database.Context();
        var time = new Clock(Now);
        var service = new LabelRenderService(db, Eligibility(), Options, TestAudit.Trail(new TestCurrentUser(Engineer, Engineer), time), time);
        foreach (var handler in new Func<LabelModel, Task>[] { m => m.OnPostOpenAsync(labelId, default), m => m.OnPostPdfLabelAsync(labelId, default), m => m.OnPostOpenAsync(Guid.NewGuid(), default) })
        {
            var http = new DefaultHttpContext();
            await handler(new LabelModel(service, Options, new ConfigurationBuilder().Build()) { PageContext = new PageContext { HttpContext = http } });
            Assert.Equal((NoCacheHeaders.CacheControl, NoCacheHeaders.Pragma), (http.Response.Headers.CacheControl.ToString(), http.Response.Headers.Pragma.ToString()));
        }
    }
}
