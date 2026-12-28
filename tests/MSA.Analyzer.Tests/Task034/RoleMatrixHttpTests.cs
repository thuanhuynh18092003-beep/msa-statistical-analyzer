using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Core.ARR;
using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Tests.Http;
using MSA.Analyzer.Tests.Task026;

namespace MSA.Analyzer.Tests.Task034;

/// <summary>
/// TASK-034 (ADR-002 §9 mục 3): ma trận HTTP 5 vai trò × mọi handler trên ứng dụng chạy thật (Kestrel, Production, CSDL tạm riêng).
/// Ô "–" (vai trò không có quyền theo <see cref="RolePermissions"/>) trả <b>403</b> và CSDL (mọi bảng, kể cả <c>AspNet*</c>) không đổi;
/// ô "✓" thực hiện được (mã trạng thái thành công của handler; thao tác ghi làm CSDL thay đổi). Quyền của từng handler lấy từ bảng
/// <see cref="PermissionDeclarationTests.Expected"/>; ma trận vai trò → quyền đã đối chiếu với bảng ADR ở <see cref="RolePermissionMatrixTests"/>.
/// </summary>
public sealed partial class RoleMatrixHttpTests
{
    private sealed record Case(string Key, HttpStatusCode Success, bool Writes, Func<Ctx, Task<Func<Task<HttpResponseMessage>>>> Prepare);

    private sealed class Ctx(WebAppProcess app, HttpClient client, string role, string antiforgery)
    {
        public WebAppProcess App { get; } = app;
        public HttpClient Client { get; } = client;
        public string Role { get; } = role;
        public string Antiforgery { get; } = antiforgery;
        public bool Allowed(string key) => RolePermissions.Of(Role).Contains(PermissionDeclarationTests.Expected[key]) ||
            PermissionDeclarationTests.Expected[key] is Permissions.SignedIn or Permissions.Anonymous;
    }

    private static int sequence;
    private static string Code(string prefix) => $"{prefix}-{Interlocked.Increment(ref sequence):D4}";

    /// <summary>Handler không nằm trong ma trận vì là luồng đăng nhập/đăng xuất/đổi mật khẩu (kiểm ở <see cref="AuthFlowHttpTests"/>).</summary>
    private static readonly string[] FlowHandlers =
    [
        "/Pages/Account/Login.cshtml|OnPostAsync", "/Pages/Account/Logout.cshtml|OnPostAsync", "/Pages/Account/ChangePassword.cshtml|OnPostAsync"
    ];

    /// <summary>
    /// TASK-044: handler tem QR chỉ chạy khi <c>Qr:Enabled=true</c> (ứng dụng của ma trận này để mặc định false → mọi vai trò nhận 404). Ma trận
    /// vai trò × handler QR (cả 403 với CSDL không đổi) ở <see cref="Task044.QrHttpTests"/>.
    /// </summary>
    internal static readonly string[] QrHandlers =
    [
        "/Pages/GRR/Results.cshtml|OnPostQrRequestAsync", "/Pages/GRR/Results.cshtml|OnPostQrWithdrawAsync",
        "/Pages/GRR/Results.cshtml|OnPostQrApproveAsync", "/Pages/GRR/Results.cshtml|OnPostQrRejectAsync",
        // TASK-045: ma trận ở Task045.LabelHttpTests.
        "/Pages/Labels/Label.cshtml|OnGetAsync", "/Pages/Labels/Label.cshtml|OnPostOpenAsync",
        "/Pages/Labels/Label.cshtml|OnPostPdfLabelAsync", "/Pages/Labels/Label.cshtml|OnPostPdfA4Async",
        // TASK-046: ma trận ở Task046.QrManageHttpTests.
        "/Pages/GRR/Results.cshtml|OnPostQrReprintAsync", "/Pages/GRR/Results.cshtml|OnPostQrRevokeLabelAsync",
        "/Pages/GRR/Results.cshtml|OnPostQrRevokeApprovalAsync", "/Pages/Labels/Lookup.cshtml|OnGetAsync"
    ];

    [Fact]
    public async Task EveryRole_TimesEveryHandler_Forbidden403WithoutDbChange_OrSucceeds()
    {
        await using var app = await WebAppProcess.StartAsync();
        Guid grr, grrRun, arr, arrRun, version;
        await using (var db = app.CreateDbContext())
        {
            (grr, grrRun) = await Task026Data.GrrWithRunAsync(db, "MTX-GRR");
            (arr, arrRun) = await Task026Data.ArrWithRunAsync(db, "MTX-ARR");
        }
        using (var engineer = app.CreateClient())
        using (var export = await Task026Http.ExportAsync(engineer, "grr", grr, grrRun, "xlsx"))
            Assert.Equal(HttpStatusCode.OK, export.StatusCode);
        await using (var db = app.CreateDbContext()) version = await db.ReportRecords.Select(x => x.Id).SingleAsync();
        var target = await TestAuth.EnsureUserAsync(app.DatabasePath, new TestUser("muc.tieu", Roles.Viewer));

        static FormUrlEncodedContent Form(params (string Key, string Value)[] fields) =>
            new(fields.Select(x => new KeyValuePair<string, string>(x.Key, x.Value)));
        Func<Task<HttpResponseMessage>> Get(Ctx c, string url) => () => c.Client.GetAsync(url);
        Func<Task<HttpResponseMessage>> Post(Ctx c, string url, HttpContent content) => () => c.Client.PostAsync(url, content);
        async Task<(Guid Id, string Token, long Version)> Study(Guid id)
        {
            await using var db = app.CreateDbContext();
            var s = await db.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == id);
            return (id, s.ConcurrencyToken.ToString(), s.DatasetVersion);
        }
        async Task<Guid> NewGrr(bool withData)
        {
            await using var db = app.CreateDbContext();
            var id = await new StudyService(db).CreateAsync(Task026Data.GrrRequest(Code("MG")));
            if (withData)
            {
                var service = new GrrWorksheetService(db);
                var (study, rows) = await service.LoadAsync(id);
                decimal[] values = [6.25m, 8.25m, 7.75m, 9.75m, 9.75m, 11.75m, 12.25m, 14.25m];
                await service.SaveAsync(id, study.ConcurrencyToken, rows.Select((r, i) => r with { Measurement = values[i] }).ToList());
            }
            return id;
        }
        async Task<Guid> NewArr(bool withData)
        {
            await using var db = app.CreateDbContext();
            var id = await new StudyService(db).CreateAsync(new StudySaveRequest
            {
                Code = Code("MA"), Name = "Ma trận AR&R", ModelCode = "T034", ProcessCode = "ARR-034", ProcessName = "Ma trận",
                Type = StudyType.Arr, AnalysisMethod = AnalysisMethodCatalog.AttributeAgreement, NumberOfParts = 2, NumberOfAppraisers = 2, NumberOfTrials = 1
            });
            if (withData)
            {
                var worksheet = new ArrWorksheetService(db);
                var initial = (await worksheet.LoadAsync(id, 1, default)).Study;
                await worksheet.SaveAsync(id, 1, initial.ConcurrencyToken, new Dictionary<string, string[]>
                {
                    ["reference.1"] = ["OK"], ["reference.2"] = ["NG"], ["assessment.1.1.1"] = ["OK"],
                    ["assessment.1.2.1"] = ["OK"], ["assessment.2.1.1"] = ["NG"], ["assessment.2.2.1"] = ["NG"]
                }, default);
            }
            return id;
        }
        Dictionary<string, string> StudyForm(Ctx c, string type = "Grr") => new()
        {
            ["__RequestVerificationToken"] = c.Antiforgery, ["Input.ModelCode"] = "T034", ["Input.ProcessCode"] = Code("MP"), ["Input.ProcessName"] = "Ma trận quyền",
            ["Input.Type"] = type, ["Input.Description"] = "TASK-034", ["Input.NumberOfParts"] = "2", ["Input.NumberOfAppraisers"] = "2",
            ["Input.NumberOfTrials"] = "2", ["Input.MeasurementUnit"] = "mm", ["Input.AnalysisMethod"] = AnalysisMethodCatalog.BalancedCrossedAnova,
            ["Input.LowerSpecificationLimit"] = "", ["Input.UpperSpecificationLimit"] = ""
        };
        MultipartFormDataContent Upload(Ctx c, string token, string field, string name, byte[] data)
        {
            var content = new MultipartFormDataContent { { new StringContent(c.Antiforgery), "__RequestVerificationToken" }, { new StringContent(token), "Token" } };
            var file = new ByteArrayContent(data);
            file.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
            content.Add(file, field, name);
            return content;
        }
        const string GrrCsv = "Part,Operator,Trial,Measurement\nP01,OP01,1,6.25\nP01,OP01,2,8.25\nP01,OP02,1,7.75\nP01,OP02,2,9.75\nP02,OP01,1,9.75\nP02,OP01,2,11.75\nP02,OP02,1,12.25\nP02,OP02,2,14.25\n";
        const string ArrCsv = "RecordType,PartId,AppraiserId,Trial,Decision\nReference,1,,,NG\nReference,2,,,OK\n";
        async Task<string> AdminStamp() => (await TestAuthAccounts.GetAsync(app, target)).ConcurrencyStamp;

        var cases = new List<Case>
        {
            new("/Pages/Index.cshtml|OnGet", HttpStatusCode.Redirect, false, c => Task.FromResult(Get(c, "/"))),
            new("/Pages/Error.cshtml|OnGet", HttpStatusCode.OK, false, c => Task.FromResult(Get(c, "/Error"))),
            new("/Pages/StatusCode.cshtml|class", HttpStatusCode.OK, false, c => Task.FromResult(Get(c, "/StatusCode/404"))),
            new("/Pages/Account/Login.cshtml|OnGet", HttpStatusCode.Redirect, false, c => Task.FromResult(Get(c, "/Account/Login"))),
            new("/Pages/Account/Logout.cshtml|OnGet", HttpStatusCode.OK, false, c => Task.FromResult(Get(c, "/Account/Logout"))),
            new("/Pages/Account/ChangePassword.cshtml|OnGet", HttpStatusCode.OK, false, c => Task.FromResult(Get(c, "/Account/ChangePassword"))),
            new("/Pages/Dashboard/Index.cshtml|OnGetAsync", HttpStatusCode.OK, false, c => Task.FromResult(Get(c, "/Dashboard"))),
            new("/Pages/Studies/Index.cshtml|OnGetAsync", HttpStatusCode.OK, false, c => Task.FromResult(Get(c, "/Studies"))),
            new("/Pages/Studies/Details.cshtml|OnGetAsync", HttpStatusCode.OK, false, c => Task.FromResult(Get(c, $"/Studies/{grr}"))),
            new("/Pages/GRR/Index.cshtml|class", HttpStatusCode.OK, false, c => Task.FromResult(Get(c, "/GRR"))),
            new("/Pages/ARR/Index.cshtml|class", HttpStatusCode.OK, false, c => Task.FromResult(Get(c, "/ARR"))),
            new("/Pages/GRR/Worksheet.cshtml|OnGetAsync", HttpStatusCode.OK, false, c => Task.FromResult(Get(c, $"/GRR/{grr}/Worksheet"))),
            new("/Pages/GRR/Results.cshtml|OnGetAsync", HttpStatusCode.OK, false, c => Task.FromResult(Get(c, $"/GRR/{grr}/Results/{grrRun}"))),
            new("/Pages/GRR/History.cshtml|OnGetAsync", HttpStatusCode.OK, false, c => Task.FromResult(Get(c, $"/GRR/{grr}/History"))),
            new("/Pages/ARR/Worksheet.cshtml|OnGetAsync", HttpStatusCode.OK, false, c => Task.FromResult(Get(c, $"/ARR/{arr}/Worksheet"))),
            new("/Pages/ARR/Results.cshtml|OnGetAsync", HttpStatusCode.OK, false, c => Task.FromResult(Get(c, $"/ARR/{arr}/Results/{arrRun}"))),
            new("/Pages/Reports/Index.cshtml|OnGetAsync", HttpStatusCode.OK, false, c => Task.FromResult(Get(c, "/Reports"))),
            new("/Pages/Reports/Preview.cshtml|OnGetAsync", HttpStatusCode.OK, false, c => Task.FromResult(Get(c, $"/Reports/grr/{grr}/{grrRun}"))),
            new("/Pages/Reports/Download.cshtml|OnGetAsync", HttpStatusCode.OK, false, c => Task.FromResult(Get(c, $"/Reports/Versions/{version}/Download"))),
            new("/Pages/Reports/Preview.cshtml|OnPostExportAsync", HttpStatusCode.OK, true, c => Task.FromResult(Post(c, $"/Reports/arr/{arr}/{arrRun}?handler=Export",
                Form(("__RequestVerificationToken", c.Antiforgery), ("format", "pdf"), ("pageNumber", "1"))))),
            new("/Pages/GRR/Worksheet.cshtml|OnGetExportAsync", HttpStatusCode.OK, false, c => Task.FromResult(Get(c, $"/GRR/{grr}/Worksheet?handler=Export&format=csv"))),
            new("/Pages/GRR/Worksheet.cshtml|OnGetTemplateAsync", HttpStatusCode.OK, false, c => Task.FromResult(Get(c, $"/GRR/{grr}/Worksheet?handler=Template"))),
            new("/Pages/ARR/Worksheet.cshtml|OnGetDownloadAsync", HttpStatusCode.OK, false, c => Task.FromResult(Get(c, $"/ARR/{arr}/Worksheet?handler=Download&format=csv&template=true"))),
            new("/Pages/Studies/Create.cshtml|OnGet", HttpStatusCode.OK, false, c => Task.FromResult(Get(c, "/Studies/Create"))),
            new("/Pages/Studies/Create.cshtml|OnPostAsync", HttpStatusCode.Redirect, true, c => Task.FromResult(Post(c, "/Studies/Create", new FormUrlEncodedContent(StudyForm(c))))),
            new("/Pages/Studies/Edit.cshtml|OnGetAsync", HttpStatusCode.OK, false, c => Task.FromResult(Get(c, $"/Studies/{grr}/Edit"))),
            new("/Pages/Studies/Edit.cshtml|OnPostAsync", HttpStatusCode.Redirect, true, async c =>
            {
                var s = await Study(await NewGrr(false));
                var form = StudyForm(c);
                form["Id"] = s.Id.ToString();
                form["ConcurrencyToken"] = s.Token;
                return Post(c, $"/Studies/{s.Id}/Edit", new FormUrlEncodedContent(form));
            }),
            new("/Pages/Studies/Index.cshtml|OnPostDuplicateAsync", HttpStatusCode.Redirect, true, async c =>
            {
                var id = await NewGrr(false);
                return Post(c, "/Studies?handler=Duplicate", Form(("__RequestVerificationToken", c.Antiforgery), ("id", id.ToString())));
            }),
            new("/Pages/Studies/Index.cshtml|OnPostArchiveAsync", HttpStatusCode.Redirect, true, async c =>
            {
                var s = await Study(await NewGrr(false));
                return Post(c, "/Studies?handler=Archive", Form(("__RequestVerificationToken", c.Antiforgery), ("id", s.Id.ToString()), ("concurrencyToken", s.Token)));
            }),
            new("/Pages/GRR/Worksheet.cshtml|OnPostSaveAsync", HttpStatusCode.Redirect, true, async c =>
            {
                var s = await Study(await NewGrr(false));
                var fields = new List<(string, string)> { ("__RequestVerificationToken", c.Antiforgery), ("WorksheetMarker", "complete"), ("Token", s.Token) };
                fields.AddRange(Enumerable.Range(0, 8).Select(i => ($"Measurements[{i}]", (i + 1).ToString(CultureInfo.InvariantCulture))));
                return Post(c, $"/GRR/{s.Id}/Worksheet?handler=Save", Form([.. fields]));
            }),
            new("/Pages/GRR/Worksheet.cshtml|OnPostValidateAsync", HttpStatusCode.OK, false, async c =>
            {
                var s = await Study(grr);
                return Post(c, $"/GRR/{s.Id}/Worksheet?handler=Validate", Form(("__RequestVerificationToken", c.Antiforgery), ("Token", s.Token)));
            }),
            new("/Pages/GRR/Worksheet.cshtml|OnPostAnalyzeAsync", HttpStatusCode.Redirect, true, async c =>
            {
                var s = await Study(await NewGrr(true));
                return Post(c, $"/GRR/{s.Id}/Worksheet?handler=Analyze", Form(("__RequestVerificationToken", c.Antiforgery), ("Token", s.Token),
                    ("DatasetVersion", s.Version.ToString(CultureInfo.InvariantCulture))));
            }),
            new("/Pages/GRR/Worksheet.cshtml|OnPostPreviewAsync", HttpStatusCode.OK, false, async c =>
            {
                var s = await Study(await NewGrr(false));
                return Post(c, $"/GRR/{s.Id}/Worksheet?handler=Preview", Upload(c, s.Token, "ImportFile", "nhap.csv", Encoding.UTF8.GetBytes(GrrCsv)));
            }),
            new("/Pages/GRR/Worksheet.cshtml|OnPostConfirmAsync", HttpStatusCode.Redirect, true, async c =>
            {
                var s = await Study(await NewGrr(false));
                var key = "00000000000000000000000000000000";
                if (c.Allowed("/Pages/GRR/Worksheet.cshtml|OnPostPreviewAsync"))
                {
                    using var preview = await c.Client.PostAsync($"/GRR/{s.Id}/Worksheet?handler=Preview", Upload(c, s.Token, "ImportFile", "nhap.csv", Encoding.UTF8.GetBytes(GrrCsv)));
                    key = Http.Task029Http.ImportKey().Match(await preview.Content.ReadAsStringAsync()).Groups[1].Value;
                    Assert.NotEmpty(key);
                }
                return Post(c, $"/GRR/{s.Id}/Worksheet?handler=Confirm", Form(("__RequestVerificationToken", c.Antiforgery), ("Token", s.Token), ("importKey", key)));
            }),
            new("/Pages/ARR/Worksheet.cshtml|OnPostAsync", HttpStatusCode.Redirect, true, async c =>
            {
                var s = await Study(await NewArr(false));
                return Post(c, $"/ARR/{s.Id}/Worksheet", Form(("__RequestVerificationToken", c.Antiforgery), ("Token", s.Token), ("reference.1", "NG"), ("reference.2", "OK"),
                    ("assessment.1.1.1", "OK"), ("assessment.1.2.1", "OK"), ("assessment.2.1.1", "NG"), ("assessment.2.2.1", "NG")));
            }),
            new("/Pages/ARR/Worksheet.cshtml|OnPostAnalyzeAsync", HttpStatusCode.Redirect, true, async c =>
            {
                var s = await Study(await NewArr(true));
                return Post(c, $"/ARR/{s.Id}/Worksheet?handler=Analyze", Form(("__RequestVerificationToken", c.Antiforgery), ("Token", s.Token),
                    ("datasetVersion", s.Version.ToString(CultureInfo.InvariantCulture)), ("pageNumber", "1")));
            }),
            new("/Pages/ARR/Import.cshtml|OnGetAsync", HttpStatusCode.OK, false, c => Task.FromResult(Get(c, $"/ARR/{arr}/Import"))),
            new("/Pages/ARR/Import.cshtml|OnPostPreviewAsync", HttpStatusCode.OK, false, async c =>
            {
                var s = await Study(await NewArr(false));
                return Post(c, $"/ARR/{s.Id}/Import?handler=Preview", Upload(c, s.Token, "Upload", "tep.csv", Encoding.UTF8.GetBytes(ArrCsv)));
            }),
            new("/Pages/ARR/Import.cshtml|OnPostConfirmAsync", HttpStatusCode.Redirect, true, async c =>
            {
                var s = await Study(await NewArr(false));
                var previewId = Guid.Empty.ToString();
                if (c.Allowed("/Pages/ARR/Import.cshtml|OnPostPreviewAsync"))
                {
                    using var preview = await c.Client.PostAsync($"/ARR/{s.Id}/Import?handler=Preview", Upload(c, s.Token, "Upload", "tep.csv", Encoding.UTF8.GetBytes(ArrCsv)));
                    previewId = PreviewId().Match(await preview.Content.ReadAsStringAsync()).Groups[1].Value;
                    Assert.NotEmpty(previewId);
                }
                return Post(c, $"/ARR/{s.Id}/Import?handler=Confirm", Form(("__RequestVerificationToken", c.Antiforgery), ("previewId", previewId)));
            }),
            new("/Pages/Admin/Users/Index.cshtml|OnGetAsync", HttpStatusCode.OK, false, c => Task.FromResult(Get(c, "/Admin/Users"))),
            new("/Pages/Admin/Users/Create.cshtml|OnGet", HttpStatusCode.OK, false, c => Task.FromResult(Get(c, "/Admin/Users/Create"))),
            new("/Pages/Admin/Users/Create.cshtml|OnPostAsync", HttpStatusCode.Redirect, true, c => Task.FromResult(Post(c, "/Admin/Users/Create",
                Form(("__RequestVerificationToken", c.Antiforgery), ("UserName", Code("tk").ToLowerInvariant()), ("DisplayName", "Tài khoản ma trận"),
                    ("SelectedRoles", Roles.Viewer), ("TemporaryPassword", "mat-khau-tam-01"), ("ConfirmPassword", "mat-khau-tam-01"))))),
            new("/Pages/Admin/Users/Edit.cshtml|OnGetAsync", HttpStatusCode.OK, false, c => Task.FromResult(Get(c, $"/Admin/Users/{target}/Edit"))),
            new("/Pages/Admin/Users/Edit.cshtml|OnPostSaveAsync", HttpStatusCode.Redirect, true, async c => Post(c, $"/Admin/Users/{target}/Edit?handler=Save",
                Form(("__RequestVerificationToken", c.Antiforgery), ("ConcurrencyStamp", await AdminStamp()), ("DisplayName", Code("Tên")), ("SelectedRoles", Roles.Viewer)))),
            new("/Pages/Admin/Users/Edit.cshtml|OnPostResetPasswordAsync", HttpStatusCode.Redirect, true, async c => Post(c, $"/Admin/Users/{target}/Edit?handler=ResetPassword",
                Form(("__RequestVerificationToken", c.Antiforgery), ("ConcurrencyStamp", await AdminStamp()), ("TemporaryPassword", "mat-khau-tam-" + Code("p"))))),
            new("/Pages/Admin/Users/Edit.cshtml|OnPostSetActiveAsync", HttpStatusCode.Redirect, true, async c => Post(c, $"/Admin/Users/{target}/Edit?handler=SetActive",
                Form(("__RequestVerificationToken", c.Antiforgery), ("ConcurrencyStamp", await AdminStamp()),
                    ("Active", (await TestAuthAccounts.GetAsync(app, target)).IsActive ? "false" : "true")))),
            new("/Pages/Admin/Users/Edit.cshtml|OnPostUnlockAsync", HttpStatusCode.Redirect, true, async c => Post(c, $"/Admin/Users/{target}/Edit?handler=Unlock",
                Form(("__RequestVerificationToken", c.Antiforgery), ("ConcurrencyStamp", await AdminStamp())))),
            // TASK-035: nhật ký kiểm toán (audit.read).
            new("/Pages/Audit/Index.cshtml|OnGetAsync", HttpStatusCode.OK, false, c => Task.FromResult(Get(c, "/Audit"))),
        };

        // Đủ mọi handler trong bảng quyền (trừ luồng đăng nhập/đăng xuất/đổi mật khẩu kiểm riêng).
        Assert.Equal(PermissionDeclarationTests.Expected.Keys.Except(FlowHandlers).Except(QrHandlers).Order(StringComparer.Ordinal), cases.Select(c => c.Key).Order(StringComparer.Ordinal));

        var failures = new List<string>();
        var cells = 0;
        foreach (var role in Roles.All)
        {
            using var client = app.CreateClient(TestUser.ForRole(role));
            using (var first = await client.GetAsync("/Account/ChangePassword")) Assert.Equal(HttpStatusCode.OK, first.StatusCode);
            var ctx = new Ctx(app, client, role, WebAppProcess.Antiforgery(await client.GetStringAsync("/Account/ChangePassword")));
            foreach (var c in cases)
            {
                var allowed = ctx.Allowed(c.Key);
                var send = await c.Prepare(ctx);
                var before = await SnapshotAsync(app.DatabasePath);
                var auditMark = await AuditMarkAsync(app.DatabasePath);
                using var response = await send();
                var after = await SnapshotAsync(app.DatabasePath);
                var events = await AuditSinceAsync(app.DatabasePath, auditMark);
                cells++;
                var what = $"{role} × {c.Key}";
                var userName = TestUser.ForRole(role).UserName;
                // TASK-035 (ADR-002 §9 mục 8, 10): ô ✓ ghi đúng các sự kiện mong đợi (thao tác chỉ đọc: không sự kiện);
                // ô – ghi đúng một sự kiện Access.Denied (Denied) của người dùng đó. Bảng AuditEvents không nằm trong ảnh băm CSDL.
                var expectedAudit = allowed ? ExpectedAudit(c.Key) : [Core.Auditing.AuditActions.AccessDenied];
                var actualAudit = events.Select(e => e.Action).ToArray();
                if (!expectedAudit.SequenceEqual(actualAudit))
                    failures.Add($"{what}: sự kiện kiểm toán [{string.Join(", ", actualAudit)}], mong đợi [{string.Join(", ", expectedAudit)}]");
                else if (events.Any(e => e.UserName != userName || e.UserId is null))
                    failures.Add($"{what}: sự kiện kiểm toán không gắn người dùng {userName}");
                else if (!allowed && events.Single().Outcome != Core.Auditing.AuditOutcomes.Denied)
                    failures.Add($"{what}: Access.Denied có kết quả {events.Single().Outcome}");
                else if (allowed && events.Any(e => e.Outcome != Core.Auditing.AuditOutcomes.Success))
                    failures.Add($"{what}: sự kiện thành công có kết quả khác Success");
                if (allowed)
                {
                    if (response.StatusCode != c.Success) failures.Add($"{what}: mong đợi {(int)c.Success}, thực tế {(int)response.StatusCode}");
                    else if (c.Writes && before == after) failures.Add($"{what}: thành công nhưng CSDL không đổi");
                    if (response.StatusCode == HttpStatusCode.Redirect && response.Headers.Location?.OriginalString.Contains("/Account/Login", StringComparison.Ordinal) == true)
                        failures.Add($"{what}: bị chuyển về đăng nhập");
                }
                else
                {
                    if (response.StatusCode != HttpStatusCode.Forbidden) failures.Add($"{what}: mong đợi 403, thực tế {(int)response.StatusCode}");
                    else
                    {
                        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
                        if (!html.Contains("Không có quyền thực hiện thao tác này", StringComparison.Ordinal)) failures.Add($"{what}: 403 không có trang tiếng Việt");
                    }
                    if (before != after) failures.Add($"{what}: bị từ chối nhưng CSDL đã đổi");
                }
            }
        }
        Assert.True(failures.Count == 0, $"{failures.Count}/{cells} ô sai:\n" + string.Join("\n", failures));
        Assert.Equal(Roles.All.Count * cases.Count, cells);
    }

    [GeneratedRegex(@"name=""previewId""[^>]*value=""([0-9a-fA-F-]{36})""|value=""([0-9a-fA-F-]{36})""[^>]*name=""previewId""")]
    private static partial Regex PreviewId();

    /// <summary>TASK-035: sự kiện kiểm toán mong đợi của ô ✓ (theo thứ tự ghi). Handler chỉ đọc không ghi sự kiện.</summary>
    private static string[] ExpectedAudit(string key) => key switch
    {
        "/Pages/Reports/Preview.cshtml|OnPostExportAsync" => [Core.Auditing.AuditActions.ReportExport],
        "/Pages/Reports/Download.cshtml|OnGetAsync" => [Core.Auditing.AuditActions.ReportDownload],
        "/Pages/GRR/Worksheet.cshtml|OnGetExportAsync" or "/Pages/GRR/Worksheet.cshtml|OnGetTemplateAsync" or "/Pages/ARR/Worksheet.cshtml|OnGetDownloadAsync"
            => [Core.Auditing.AuditActions.WorksheetExport],
        "/Pages/Studies/Create.cshtml|OnPostAsync" => [Core.Auditing.AuditActions.StudyCreate],
        "/Pages/Studies/Edit.cshtml|OnPostAsync" => [Core.Auditing.AuditActions.StudyEdit],
        "/Pages/Studies/Index.cshtml|OnPostDuplicateAsync" => [Core.Auditing.AuditActions.StudyDuplicate],
        "/Pages/Studies/Index.cshtml|OnPostArchiveAsync" => [Core.Auditing.AuditActions.StudyArchive],
        "/Pages/GRR/Worksheet.cshtml|OnPostSaveAsync" or "/Pages/ARR/Worksheet.cshtml|OnPostAsync" => [Core.Auditing.AuditActions.WorksheetSave],
        "/Pages/GRR/Worksheet.cshtml|OnPostConfirmAsync" or "/Pages/ARR/Import.cshtml|OnPostConfirmAsync" => [Core.Auditing.AuditActions.WorksheetImportConfirm],
        "/Pages/GRR/Worksheet.cshtml|OnPostAnalyzeAsync" or "/Pages/ARR/Worksheet.cshtml|OnPostAnalyzeAsync" => [Core.Auditing.AuditActions.AnalysisRun],
        "/Pages/Admin/Users/Create.cshtml|OnPostAsync" => [Core.Auditing.AuditActions.UserCreate],
        "/Pages/Admin/Users/Edit.cshtml|OnPostSaveAsync" => [Core.Auditing.AuditActions.UserEdit],
        "/Pages/Admin/Users/Edit.cshtml|OnPostResetPasswordAsync" => [Core.Auditing.AuditActions.UserResetPassword],
        "/Pages/Admin/Users/Edit.cshtml|OnPostUnlockAsync" => [Core.Auditing.AuditActions.UserUnlock],
        // SetActive đảo trạng thái; chỉ Quản trị có user.manage nên chạy một lần trên tài khoản đang hoạt động → khóa.
        "/Pages/Admin/Users/Edit.cshtml|OnPostSetActiveAsync" => [Core.Auditing.AuditActions.UserLock],
        _ => []
    };

    internal sealed record AuditRow(long RowId, string Action, string Outcome, string? UserId, string UserName, string? StudyId);

    internal static async Task<long> AuditMarkAsync(string databasePath)
    {
        await using var connection = new SqliteConnection($"Data Source={databasePath};Mode=ReadOnly;Pooling=False");
        await connection.OpenAsync();
        return await Task026Data.ScalarAsync(connection, "SELECT COALESCE(MAX(rowid), 0) FROM AuditEvents");
    }

    /// <summary>TASK-035: các sự kiện kiểm toán ghi sau mốc <paramref name="mark"/> (rowid), theo thứ tự ghi.</summary>
    internal static async Task<List<AuditRow>> AuditSinceAsync(string databasePath, long mark)
    {
        await using var connection = new SqliteConnection($"Data Source={databasePath};Mode=ReadOnly;Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT rowid, Action, Outcome, UserId, UserName, StudyId FROM AuditEvents WHERE rowid > $mark ORDER BY rowid";
        command.Parameters.AddWithValue("$mark", mark);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<AuditRow>();
        while (await reader.ReadAsync())
            rows.Add(new(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetString(5)));
        return rows;
    }

    /// <summary>
    /// Băm nội dung mọi bảng của CSDL (kể cả bảng Identity), đọc bằng kết nối riêng chỉ đọc. TASK-035: trừ bảng <c>AuditEvents</c>
    /// (thao tác bị từ chối vẫn ghi đúng một sự kiện kiểm toán theo ADR-002 §4.6; sự kiện kiểm riêng bằng <see cref="AuditSinceAsync"/>).
    /// </summary>
    internal static async Task<string> SnapshotAsync(string databasePath)
    {
        await using var connection = new SqliteConnection($"Data Source={databasePath};Mode=ReadOnly;Pooling=False");
        await connection.OpenAsync();
        var tables = new List<string>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' AND name NOT IN ('__EFMigrationsLock', 'AuditEvents') ORDER BY name";
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync()) tables.Add(reader.GetString(0));
        }
        var builder = new StringBuilder();
        foreach (var table in tables)
        {
            builder.Append('#').Append(table).Append('\n');
            foreach (var row in await Task026Data.DumpAsync(connection, table)) builder.Append(row).Append('\n');
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())));
    }
}

/// <summary>Đọc tài khoản trong CSDL của ứng dụng chạy thật (TASK-034).</summary>
internal static class TestAuthAccounts
{
    public static async Task<MSA.Analyzer.Infrastructure.Identity.UserAccountSummary> GetAsync(WebAppProcess app, string id)
    {
        await using var provider = TestAuth.IdentityServices($"Data Source={app.DatabasePath};Pooling=False");
        await using var scope = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.CreateAsyncScope(provider);
        var accounts = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions
            .GetRequiredService<MSA.Analyzer.Infrastructure.Identity.UserAdministrationService>(scope.ServiceProvider);
        return (await accounts.GetAsync(id))!;
    }
}
