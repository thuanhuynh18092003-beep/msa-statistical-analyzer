using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Core.Auditing;
using MSA.Analyzer.Core.Qr;
using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Entities;
using MSA.Analyzer.Infrastructure.Qr;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Tests.Http;
using MSA.Analyzer.Tests.Task034;
using MSA.Analyzer.Tests.Task035;
using MSA.Analyzer.Tests.Task036;
using MSA.Analyzer.Tests.Task044;
using MSA.Analyzer.Web.Pages.Labels;
using static MSA.Analyzer.Tests.Task044.QrSupport;

namespace MSA.Analyzer.Tests.Task045;

/// <summary>
/// TASK-045 trên ứng dụng chạy thật (Kestrel, Production, CSDL tạm riêng): trang tem, PDF, stylesheet khổ giấy, quyền, giới hạn, từ chối
/// (AC-QR-17, 23, 31, 39, 40, 41, 43), BUG-081, QS-44-2, QS-44-3.
/// </summary>
public sealed partial class LabelHttpTests
{
    private static readonly string[] EnabledArgs = QrHttpTests.EnabledArgs;

    private static readonly (string Handler, string? Format)[] Handlers = [("", null), ("Open", "Page"), ("PdfLabel", "PdfLabel"), ("PdfA4", "PdfA4")];

    private static QrApprovalService TestSide(AnalyzerDbContext db, string user) => new(db, Eligibility(), Options, TestAudit.Trail(user));

    private static async Task<(Guid StudyId, Guid RunId, Label Label)> LabelledAsync(WebAppProcess app, string code)
    {
        var (study, run) = await SeedGrrAsync(app.CreateDbContext, code, executedBy: "u-nguoi-chay");
        await using var db = app.CreateDbContext();
        Assert.True((await TestSide(db, "u-nguoi-de-nghi").RequestAsync(study, run, 0, default)).Succeeded);
        var approved = await TestSide(db, "u-nguoi-duyet").ApproveAsync(study, run, 1, null, default);
        Assert.True(approved.Succeeded, approved.Message);
        return (study, run, await db.Labels.AsNoTracking().SingleAsync(x => x.Id == approved.LabelId));
    }

    private static string Url(Guid label, string handler) => $"/Labels/{label}" + (handler.Length == 0 ? "" : "?handler=" + handler);

    private static FormUrlEncodedContent Form(string? token, params (string Key, string Value)[] fields) =>
        new((token is null ? [] : new[] { new KeyValuePair<string, string>("__RequestVerificationToken", token) })
            .Concat(fields.Select(f => new KeyValuePair<string, string>(f.Key, f.Value))));

    private static async Task<string> TokenAsync(HttpClient client) => WebAppProcess.Antiforgery(await client.GetStringAsync("/Account/ChangePassword"));

    private static string Text(string html) => WebUtility.HtmlDecode(html);

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, Guid label, string handler, string? token) =>
        handler.Length == 0 ? client.GetAsync(Url(label, "")) : client.PostAsync(Url(label, handler), Form(token));

    /// <summary>[SPEC] §2: 5 vai trò × 4 handler. Ô "–" → 403, CSDL không đổi, một Access.Denied; ô "✓" → đúng một LabelRenderEvents và một Label.Render.</summary>
    [Fact]
    public async Task EveryRole_TimesEveryLabelHandler()
    {
        await using var app = await WebAppProcess.StartAsync(EnabledArgs);
        var (study, run, label) = await LabelledAsync(app, "TEM-VT");
        var failures = new List<string>();
        foreach (var role in Roles.All)
        {
            var user = TestUser.ForRole(role);
            var userId = await TestAuth.EnsureUserAsync(app.DatabasePath, user);
            using var client = app.CreateClient(user);
            var token = await TokenAsync(client);
            var allowed = RolePermissions.Of(role).Contains(Permissions.QrPrint);
            Assert.Equal(role is Roles.MsaEngineer or Roles.Approver, allowed);
            foreach (var (handler, format) in Handlers)
            {
                var what = $"{role} × {(handler.Length == 0 ? "GET" : handler)}";
                var before = await RoleMatrixHttpTests.SnapshotAsync(app.DatabasePath);
                var mark = await RoleMatrixHttpTests.AuditMarkAsync(app.DatabasePath);
                using var response = await SendAsync(client, label.Id, handler, token);
                var events = await RoleMatrixHttpTests.AuditSinceAsync(app.DatabasePath, mark);
                var unchanged = before == await RoleMatrixHttpTests.SnapshotAsync(app.DatabasePath);
                var expected = !allowed ? HttpStatusCode.Forbidden : format is null ? HttpStatusCode.Redirect : HttpStatusCode.OK;
                if (response.StatusCode != expected) failures.Add($"{what}: mong đợi {(int)expected}, thực tế {(int)response.StatusCode}");
                string[] audit = !allowed ? [AuditActions.AccessDenied] : format is null ? [] : [AuditActions.LabelRender];
                if (!audit.SequenceEqual(events.Select(e => e.Action))) failures.Add($"{what}: kiểm toán [{string.Join(", ", events.Select(e => e.Action))}]");
                if (events.Any(e => e.UserId != userId)) failures.Add($"{what}: sai người thực hiện");
                if (unchanged != (audit is not [AuditActions.LabelRender])) failures.Add($"{what}: CSDL {(unchanged ? "không " : "")}đổi");
                var bytes = await response.Content.ReadAsByteArrayAsync();
                if (expected != HttpStatusCode.OK && System.Text.Encoding.UTF8.GetString(bytes).Contains("qr-matrix", StringComparison.Ordinal)) failures.Add($"{what}: lộ nội dung tem");
                if (allowed && format is null && response.Headers.Location?.OriginalString != $"/GRR/{study}/Results/{run}") failures.Add($"{what}: chuyển tới {response.Headers.Location}");
            }
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures));
        await using var db = app.CreateDbContext();
        var rows = await db.LabelRenderEvents.AsNoTracking().Where(x => x.LabelId == label.Id).Select(x => x.Format).ToListAsync();
        Assert.Equal(["Page", "Page", "PdfA4", "PdfA4", "PdfLabel", "PdfLabel"], rows.Order(StringComparer.Ordinal));
    }

    [GeneratedRegex("<link[^>]*rel=\"stylesheet\"[^>]*href=\"([^\"]+)\"")]
    private static partial Regex StylesheetLink();

    /// <summary>AC-QR-39, 40, 31: từ khối "Tem QR" mở trang tem, tải hai PDF; QR giải mã đúng; CSP, no-store, không mã nội tuyến; không tệp nào trên đĩa.</summary>
    [Fact]
    public async Task Flow_OpenPage_DownloadBothPdfs_DecodeQr_CspNoStore()
    {
        await using var app = await WebAppProcess.StartAsync([.. EnabledArgs, "--Qr:Label:WidthMm", "62.5", "--Qr:Label:HeightMm", "40"]);
        var (study, run, label) = await LabelledAsync(app, "TEM-HTTP");
        using var client = app.CreateClient(TestUser.Engineer);
        using var viewer = app.CreateClient(TestUser.Viewer);
        var results = await client.GetStringAsync($"/GRR/{study}/Results/{run}");
        foreach (var handler in new[] { "Open", "PdfLabel", "PdfA4" })
            Assert.Contains($"formaction=\"/Labels/{label.Id}?handler={handler}\"", Text(results), StringComparison.Ordinal);
        Assert.DoesNotContain("/Labels/", await viewer.GetStringAsync($"/GRR/{study}/Results/{run}"), StringComparison.Ordinal);
        Assert.DoesNotContain("qr-matrix", results, StringComparison.Ordinal); // mã QR không hiện ở trang Kết quả
        var token = WebAppProcess.Antiforgery(results);

        using var page = await client.PostAsync(Url(label.Id, "Open"), Form(token));
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Task036CspHttpTests.AssertSecurityHeaders(page, "trang tem");
        Assert.True(page.Headers.CacheControl!.NoStore);
        var html = await page.Content.ReadAsStringAsync();
        Assert.Empty(InlineCodeScanner.Find(html));
        Assert.Equal(label.QrPayload, QrReader.Decode(QrReader.FromSvg(html).Modules).Text);
        Assert.Contains("width=\"62.5mm\" height=\"40mm\"", html, StringComparison.Ordinal);
        var texts = LabelRendererTests.Texts(html);
        Assert.Contains(label.DisplayNumber, texts);
        Assert.Contains("ĐẠT", texts);
        Assert.Contains("TEM-HTTP", texts);
        Assert.Contains(texts, t => t.StartsWith("Giờ UTC", StringComparison.Ordinal));
        Assert.Contains("Khi in: chọn tỉ lệ 100 % (không \"Vừa trang\"), tắt đầu trang và chân trang của trình duyệt.", Text(html), StringComparison.Ordinal);
        Assert.Matches("<header class=\"[^\"]*d-print-none", html);

        // Mọi stylesheet tải được; khổ giấy lấy từ cấu hình; nút In gọi window.print() từ tệp tĩnh.
        var sheets = StylesheetLink().Matches(html).Select(m => m.Groups[1].Value).ToArray();
        Assert.Equal(3, sheets.Length);
        foreach (var sheet in sheets)
        {
            using var css = await client.GetAsync(sheet);
            Assert.Equal((HttpStatusCode.OK, "text/css"), (css.StatusCode, css.Content.Headers.ContentType!.MediaType));
            Task036CspHttpTests.AssertSecurityHeaders(css, sheet);
        }
        Assert.Contains("@page { size: 62.5mm 40mm; margin: 0; }", await client.GetStringAsync("/labels/print.css"), StringComparison.Ordinal);
        var script = Regex.Match(html, "<script src=\"(/js/pages/label-print[^\"]*)\"></script>").Groups[1].Value;
        Assert.Contains("window.print()", await client.GetStringAsync(script), StringComparison.Ordinal);
        Assert.Contains("id=\"label-print\"", html, StringComparison.Ordinal);

        // Token của chính trang tem dùng được để tải PDF.
        var labelToken = WebAppProcess.Antiforgery(html);
        foreach (var (handler, width, height, name) in new[] { ("PdfLabel", 62.5, 40.0, $"tem-{label.DisplayNumber}-62.5x40mm.pdf"), ("PdfA4", 210.0, 297.0, $"tem-{label.DisplayNumber}-A4.pdf") })
        {
            using var pdf = await client.PostAsync(Url(label.Id, handler), Form(labelToken));
            Assert.Equal((HttpStatusCode.OK, "application/pdf"), (pdf.StatusCode, pdf.Content.Headers.ContentType!.MediaType));
            Assert.True(pdf.Headers.CacheControl!.NoStore);
            Assert.Equal(("attachment", name), (pdf.Content.Headers.ContentDisposition!.DispositionType, pdf.Content.Headers.ContentDisposition.FileName!.Trim('"')));
            var read = QrReader.FromPdf(await pdf.Content.ReadAsByteArrayAsync());
            Assert.Equal(label.QrPayload, QrReader.Decode(read.Qr.Modules).Text);
            Assert.InRange(read.PageWidthMm, width - 0.1, width + 0.1);
            Assert.InRange(read.PageHeightMm, height - 0.1, height + 0.1);
        }
        Assert.DoesNotContain(Directory.EnumerateFiles(app.WorkDirectory, "*", SearchOption.AllDirectories),
            f => Path.GetExtension(f).ToLowerInvariant() is ".pdf" or ".svg" or ".png" or ".html");
        // Cấu hình khổ tem lúc dựng được ghi lại.
        await using var db = app.CreateDbContext();
        Assert.Equal(3, await db.LabelRenderEvents.CountAsync(x => x.LabelWidthMm == 62.5m && x.LabelHeightMm == 40m));
    }

    /// <summary>AC-QR-41: lần thứ 11 trong giờ → 429 tiếng Việt, Retry-After, 0 dòng; thiếu antiforgery → 400; tem không có → 404; ẩn danh → đăng nhập.</summary>
    [Fact]
    public async Task EleventhOpen_Is429_AndOtherRefusals_ReturnNoLabelContent_NoRows()
    {
        await using var app = await WebAppProcess.StartAsync(EnabledArgs);
        var (_, _, label) = await LabelledAsync(app, "TEM-429");
        using var client = app.CreateClient(TestUser.Engineer);
        using var approver = app.CreateClient(TestUser.Approver);
        var token = await TokenAsync(client);
        var approverToken = await TokenAsync(approver);
        for (var i = 0; i < 10; i++)
            using (var ok = await client.PostAsync(Url(label.Id, Handlers[1 + i % 3].Handler), Form(token))) Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var before = await RoleMatrixHttpTests.SnapshotAsync(app.DatabasePath);

        async Task<string> Refused(HttpClient by, Guid id, string handler, string? antiforgery, HttpStatusCode status)
        {
            using var response = await by.PostAsync(Url(id, handler), Form(antiforgery));
            var body = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == status, $"{handler}: {(int)response.StatusCode}");
            Task036CspHttpTests.AssertSecurityHeaders(response, handler);
            Assert.DoesNotContain("qr-matrix", body, StringComparison.Ordinal);
            Assert.DoesNotContain(label.LookupCode, body, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(InlineCodeScanner.Find(body));
            Assert.NotEqual("application/pdf", response.Content.Headers.ContentType?.MediaType);
            if (status == HttpStatusCode.TooManyRequests) Assert.InRange(response.Headers.RetryAfter!.Delta!.Value.TotalSeconds, 1, 3600);
            return Text(body);
        }
        foreach (var handler in new[] { "Open", "PdfLabel", "PdfA4" })
            Assert.Contains(LabelRenderService.LimitMessage(10), await Refused(client, label.Id, handler, token, HttpStatusCode.TooManyRequests), StringComparison.Ordinal);
        await Refused(approver, label.Id, "Open", null, HttpStatusCode.BadRequest);
        Assert.Contains(LabelRenderService.NotFoundMessage, await Refused(approver, Guid.NewGuid(), "Open", approverToken, HttpStatusCode.NotFound), StringComparison.Ordinal);
        using (var missing = await approver.GetAsync(Url(Guid.NewGuid(), ""))) Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        using (var anonymous = app.CreateAnonymousClient())
            foreach (var path in new[] { Url(label.Id, ""), "/labels/print.css" })
            {
                using var response = await anonymous.GetAsync(path);
                Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
                Assert.Contains("/Account/Login", response.Headers.Location!.OriginalString, StringComparison.Ordinal);
            }
        Assert.Equal(before, await RoleMatrixHttpTests.SnapshotAsync(app.DatabasePath));
        await using var db = app.CreateDbContext();
        Assert.Equal(10, await db.LabelRenderEvents.CountAsync());
    }

    /// <summary>AC-QR-23 qua HTTP: run thành lịch sử rồi Study lưu trữ → 409, mã quy tắc, câu tiếng Việt, 0 byte nội dung tem; nút biến mất khỏi khối.</summary>
    [Fact]
    public async Task NoLongerAllowed_Is409WithRuleCode_AllThreeFormats_ButtonsHidden()
    {
        await using var app = await WebAppProcess.StartAsync(EnabledArgs);
        var (study, run, label) = await LabelledAsync(app, "TEM-409");
        using var client = app.CreateClient(TestUser.Approver);
        var token = await TokenAsync(client);
        await using (var db = app.CreateDbContext())
        {
            var row = await db.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == study);
            await new StudyService(db).UpdateAsync(study, Task031.Task031Db.GrrRequest("TEM-409", usl: 20m), row.ConcurrencyToken);
        }
        var before = await RoleMatrixHttpTests.SnapshotAsync(app.DatabasePath);
        foreach (var handler in new[] { "Open", "PdfLabel", "PdfA4" })
        {
            using var response = await client.PostAsync(Url(label.Id, handler), Form(token));
            Assert.Equal((HttpStatusCode.Conflict, "text/html"), (response.StatusCode, response.Content.Headers.ContentType!.MediaType));
            Assert.True(response.Headers.CacheControl!.NoStore);
            var body = Text(await response.Content.ReadAsStringAsync());
            Assert.Contains(LabelRenderService.NotAllowedMessage, body, StringComparison.Ordinal);
            Assert.Contains("QR-C-HISTORICAL", body, StringComparison.Ordinal);
            Assert.Contains(QrRuleCodes.Describe(QrRuleCodes.Historical), body, StringComparison.Ordinal);
            Assert.Contains($"href=\"/GRR/{study}/Results/{run}\"", body, StringComparison.Ordinal);
            Assert.DoesNotContain("qr-matrix", body, StringComparison.Ordinal);
            Assert.DoesNotContain(label.DisplayNumber, body, StringComparison.Ordinal);
        }
        Assert.Equal(before, await RoleMatrixHttpTests.SnapshotAsync(app.DatabasePath));
        Assert.DoesNotContain("formaction=\"/Labels/", await client.GetStringAsync($"/GRR/{study}/Results/{run}"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task MissingPdfFont_Is503BeforeAnyRow_PageStillOpens()
    {
        await using var app = await WebAppProcess.StartAsync([.. EnabledArgs, "--Reports:FontPath", Path.Combine(Path.GetTempPath(), "khong-co-phong.ttf")]);
        var (_, _, label) = await LabelledAsync(app, "TEM-PHONG");
        using var client = app.CreateClient(TestUser.Engineer);
        var token = await TokenAsync(client);
        foreach (var handler in new[] { "PdfLabel", "PdfA4" })
        {
            using var response = await client.PostAsync(Url(label.Id, handler), Form(token));
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Contains(LabelModel.MissingFontMessage, Text(await response.Content.ReadAsStringAsync()), StringComparison.Ordinal);
        }
        await using var db = app.CreateDbContext();
        Assert.Equal(0, await db.LabelRenderEvents.CountAsync());
        using var page = await client.PostAsync(Url(label.Id, "Open"), Form(token));
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal(1, await db.LabelRenderEvents.CountAsync());
    }

    /// <summary><c>Qr:Enabled=false</c>: tem đã có trong CSDL cũng không mở/tải được; 404, không dòng nào, với mọi vai trò.</summary>
    [Fact]
    public async Task Disabled_EveryLabelRoute_Is404_NoRowsNoAudit()
    {
        await using var app = await WebAppProcess.StartAsync();
        var (_, _, label) = await LabelledAsync(app, "TEM-TAT");
        foreach (var role in Roles.All)
        {
            using var client = app.CreateClient(TestUser.ForRole(role));
            var token = await TokenAsync(client);
            var before = await RoleMatrixHttpTests.SnapshotAsync(app.DatabasePath);
            var mark = await RoleMatrixHttpTests.AuditMarkAsync(app.DatabasePath);
            foreach (var (handler, _) in Handlers)
            {
                using var response = await SendAsync(client, label.Id, handler, token);
                Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{role} × {handler}: {(int)response.StatusCode}");
                Assert.DoesNotContain("qr-matrix", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            }
            using (var css = await client.GetAsync("/labels/print.css")) Assert.Equal(HttpStatusCode.NotFound, css.StatusCode);
            Assert.Equal(before, await RoleMatrixHttpTests.SnapshotAsync(app.DatabasePath));
            Assert.Empty(await RoleMatrixHttpTests.AuditSinceAsync(app.DatabasePath, mark));
        }
    }
}
