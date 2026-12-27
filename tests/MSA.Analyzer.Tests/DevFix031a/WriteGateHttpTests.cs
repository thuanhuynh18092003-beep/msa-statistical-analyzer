using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Data.WriteGate;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Tests.Http;
using MSA.Analyzer.Tests.Task026;

namespace MSA.Analyzer.Tests.DevFix031a;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class DevFix031aHttpCollection
{
    public const string Name = "DEV-FIX-031A: cổng ghi trên ứng dụng chạy thật";
}

/// <summary>
/// DEV-FIX-031A, ADR-003 §4.5.4, §9.11, §9.13: kiểm trên ứng dụng chạy thật (Kestrel, Production, SQLite cô lập).
/// Hết thời gian chờ cổng ở từng đường ghi → thông điệp bận tiếng Việt, HTTP 200, dữ liệu form được giữ, không ghi gì;
/// phát hành báo cáo → 503 như TASK-026. Tình huống bận được tạo thật: một kết nối ngoài ứng dụng giữ <c>BEGIN IMMEDIATE</c>,
/// một yêu cầu ghi lấy cổng rồi chờ khóa SQLite (thử lại dự phòng), các yêu cầu ghi sau chờ cổng quá 1 s.
/// </summary>
[Collection(DevFix031aHttpCollection.Name)]
public sealed partial class WriteGateHttpTests
{
    private static readonly string Busy = WriteGateTimeoutException.BusyMessage;

    private static async Task<string> Text(HttpResponseMessage response) => WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

    private static FormUrlEncodedContent Form(params (string Key, string Value)[] fields) =>
        new(fields.Select(x => new KeyValuePair<string, string>(x.Key, x.Value)));

    private static string Hidden(string html, string name) =>
        Regex.Match(html, $@"name=""{Regex.Escape(name)}""[^>]*value=""([^""]*)""|value=""([^""]*)""[^>]*name=""{Regex.Escape(name)}""") is { Success: true } m
            ? WebUtility.HtmlDecode(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value)
            : throw new InvalidOperationException($"Không thấy trường {name}.");

    private static string? SelectedDecision(string html, string key) =>
        Regex.Match(html, $@"name=""{Regex.Escape(key)}"">(.*?)</select>", RegexOptions.Singleline) is { Success: true } m &&
        Regex.Match(m.Groups[1].Value, @"<option value=""([^""]*)"" selected=""selected""") is { Success: true } s ? s.Groups[1].Value : null;

    private static List<KeyValuePair<string, string>> GrrForm(string html, IEnumerable<string> values)
    {
        var form = new List<KeyValuePair<string, string>>
        {
            new("__RequestVerificationToken", WebAppProcess.Antiforgery(html)), new("WorksheetMarker", "complete"), new("Token", WebAppProcess.StudyToken(html))
        };
        form.AddRange(values.Select((v, i) => new KeyValuePair<string, string>($"Measurements[{i}]", v)));
        return form;
    }

    private static Dictionary<string, string> StudyForm(string antiforgery, string processName) => new()
    {
        ["__RequestVerificationToken"] = antiforgery, ["Input.ModelCode"] = "DF31A", ["Input.ProcessCode"] = "WG-HTTP", ["Input.ProcessName"] = processName,
        ["Input.Type"] = "Grr", ["Input.Description"] = "Giữ dữ liệu form khi bận", ["Input.NumberOfParts"] = "2", ["Input.NumberOfAppraisers"] = "2",
        ["Input.NumberOfTrials"] = "2", ["Input.MeasurementUnit"] = "mm", ["Input.AnalysisMethod"] = AnalysisMethodCatalog.BalancedCrossedAnova,
        ["Input.LowerSpecificationLimit"] = "", ["Input.UpperSpecificationLimit"] = ""
    };

    private static async Task<string> SnapshotAsync(WebAppProcess app)
    {
        await using var db = app.CreateDbContext();
        return await Task030.LegacyStudies.SnapshotAsync(db);
    }

    /// <summary>Kết nối ngoài ứng dụng giữ khóa ghi; một yêu cầu ghi của ứng dụng lấy cổng rồi chờ khóa đó.</summary>
    /// <summary>DEV-FIX-076 (BUG-080): dòng log Debug của EF Core (RelationalEventId.TransactionStarting) ghi ngay trước khi bộ chặn giao dịch xin cổng ghi.</summary>
    private const string BeginTransaction = "Beginning transaction";

    /// <summary>DEV-FIX-076 (BUG-080): bật log Debug giao dịch của EF Core cho tiến trình test (chỉ để có tín hiệu; không đổi hành vi).</summary>
    private static readonly string[] TransactionLogArgs = ["--Logging:LogLevel:Microsoft.EntityFrameworkCore.Database.Transaction", "Debug"];

    private sealed class BusyScope : IAsyncDisposable
    {
        private readonly SqliteConnection outsider;
        private readonly SqliteTransaction transaction;
        public Task<HttpResponseMessage> Holder { get; }

        private BusyScope(SqliteConnection outsider, SqliteTransaction transaction, Task<HttpResponseMessage> holder)
        {
            this.outsider = outsider;
            this.transaction = transaction;
            Holder = holder;
        }

        /// <remarks>DEV-FIX-076 (BUG-080): trước đây chờ cố định 1,5 s rồi coi như yêu cầu giữ đã lấy cổng; khi thread pool của tiến trình web bị chiếm,
        /// 1,5 s không đủ. Nay chờ dòng log Debug "Beginning transaction" của EF Core (ghi ngay trước khi bộ chặn giao dịch lấy cổng, cùng luồng; cổng đang
        /// rảnh nên được cấp đồng bộ) xuất hiện sau mốc — ứng dụng phải chạy với <see cref="TransactionLogArgs"/>.</remarks>
        public static async Task<BusyScope> StartAsync(WebAppProcess app, Func<Task<HttpResponseMessage>> holderRequest)
        {
            var outsider = new SqliteConnection($"Data Source={app.DatabasePath};Pooling=False");
            await outsider.OpenAsync();
            var transaction = (SqliteTransaction)await outsider.BeginTransactionAsync();
            var mark = app.Log.Length;
            var holder = holderRequest();
            // Đợi yêu cầu giữ cổng tới bước BEGIN IMMEDIATE (đang chờ khóa SQLite trong lúc giữ cổng): tín hiệu của máy chủ, hạn mức 2 phút.
            var deadline = Environment.TickCount64 + 120_000;
            while (app.Log.IndexOf(BeginTransaction, mark, StringComparison.Ordinal) < 0)
            {
                Assert.True(Environment.TickCount64 < deadline && !holder.IsCompleted, "Yêu cầu giữ cổng chưa tới bước bắt đầu giao dịch.");
                await Task.Delay(50);
            }
            await Task.Delay(200);
            Assert.False(holder.IsCompleted, "Yêu cầu giữ cổng đã kết thúc sớm.");
            return new BusyScope(outsider, transaction, holder);
        }

        public async ValueTask DisposeAsync()
        {
            transaction.Rollback();
            transaction.Dispose();
            await outsider.DisposeAsync();
        }
    }

    [Fact]
    public async Task GateTimeout_OnEveryPage_ShowsBusyMessage_KeepsForm_WritesNothing_ReportIs503()
    {
        // DEV-FIX-076 (BUG-080): "Default Timeout=600" (chỉ ở test) — yêu cầu giữ cổng chờ khóa SQLite suốt khi kết nối ngoài còn giữ, thay vì 30 s mặc định:
        // khi tiến trình web bị chiếm thread pool, chuỗi yêu cầu bận dưới đây dài hơn 30 s và yêu cầu giữ cổng kết thúc sớm (FAIL giả ở "Holder.IsCompleted").
        // Hạn chờ cổng của các yêu cầu bị kiểm (1 s) không đổi.
        using var temp = new Task032.Task032Support.TempDir();
        await using var app = await WebAppProcess.StartAsync(["--Database:WriteGate:Enabled", "true", "--Database:WriteGate:TimeoutSeconds", "1", .. TransactionLogArgs],
            $"Data Source={temp.Combine("cong-ghi.db")};Default Timeout=600");
        Guid arrAnalysis, holderStudy, grr, grrImport, analysis, arr, arrImport, edit, archive, reportStudy, reportRun;
        await using (var db = app.CreateDbContext())
        {
            var studies = new StudyService(db);
            holderStudy = await DevFix027bHttpTests.CreateGrrStudyAsync(app);
            grr = await DevFix027bHttpTests.CreateGrrStudyAsync(app);
            grrImport = await DevFix027bHttpTests.CreateGrrStudyAsync(app);
            edit = await DevFix027bHttpTests.CreateGrrStudyAsync(app);
            archive = await DevFix027bHttpTests.CreateGrrStudyAsync(app);
            arr = await DevFix027bHttpTests.CreateArrStudyAsync(app);
            arrImport = await DevFix027bHttpTests.CreateArrStudyAsync(app);
            (analysis, _) = await Task026Data.GrrWithRunAsync(db, "WG-HTTP-AN");
            (reportStudy, reportRun) = await Task026Data.GrrWithRunAsync(db, "WG-HTTP-RP");
            arrAnalysis = await studies.CreateAsync(Task031.Task031Db.ArrRequest("WG-HTTP-AA"));
            var arrWorksheet = new ArrWorksheetService(db);
            await arrWorksheet.SaveAsync(arrAnalysis, 1, (await arrWorksheet.LoadAsync(arrAnalysis, 1, default)).Study.ConcurrencyToken, Task031.Task031Db.ArrFields(4), default);
        }
        using var client = app.CreateClient();
        // Chuẩn bị mọi biểu mẫu trước khi tạo tình huống bận.
        var holderHtml = await client.GetStringAsync($"/GRR/{holderStudy}/Worksheet");
        var grrHtml = await client.GetStringAsync($"/GRR/{grr}/Worksheet");
        var importHtml = await client.GetStringAsync($"/GRR/{grrImport}/Worksheet");
        var csv = new StringBuilder("Part,Operator,Trial,Measurement\n");
        decimal[] benchmark = [6.25m, 8.25m, 7.75m, 9.75m, 9.75m, 11.75m, 12.25m, 14.25m];
        var n = 0;
        foreach (var p in new[] { "P01", "P02" }) foreach (var o in new[] { "OP01", "OP02" }) foreach (var t in new[] { 1, 2 })
            csv.Append(System.Globalization.CultureInfo.InvariantCulture, $"{p},{o},{t},{benchmark[n++]}\n");
        var grrPreview = new MultipartFormDataContent
        {
            { new StringContent(WebAppProcess.Antiforgery(importHtml)), "__RequestVerificationToken" },
            { new StringContent(WebAppProcess.StudyToken(importHtml)), "Token" }
        };
        grrPreview.Add(new ByteArrayContent(Encoding.UTF8.GetBytes(csv.ToString())), "ImportFile", "tep.csv");
        string grrPreviewHtml;
        using (var preview = await client.PostAsync($"/GRR/{grrImport}/Worksheet?handler=Preview", grrPreview))
            grrPreviewHtml = await preview.Content.ReadAsStringAsync();
        var importKey = Task029Http.ImportKey().Match(grrPreviewHtml).Groups[1].Value;
        Assert.NotEmpty(importKey);
        var analysisHtml = await client.GetStringAsync($"/GRR/{analysis}/Worksheet");
        var arrHtml = await client.GetStringAsync($"/ARR/{arr}/Worksheet");
        var arrImportHtml = await client.GetStringAsync($"/ARR/{arrImport}/Import");
        var arrUpload = new MultipartFormDataContent
        {
            { new StringContent(WebAppProcess.Antiforgery(arrImportHtml)), "__RequestVerificationToken" },
            { new StringContent(WebAppProcess.StudyToken(arrImportHtml)), "Token" }
        };
        arrUpload.Add(new ByteArrayContent(Encoding.UTF8.GetBytes("RecordType,PartId,AppraiserId,Trial,Decision\nReference,1,,,NG\nReference,2,,,OK\n")), "Upload", "tep.csv");
        string arrPreviewHtml;
        using (var preview = await client.PostAsync($"/ARR/{arrImport}/Import?handler=Preview", arrUpload))
        {
            Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
            arrPreviewHtml = await preview.Content.ReadAsStringAsync();
        }
        var previewId = Hidden(arrPreviewHtml, "previewId");
        var createAntiforgery = WebAppProcess.Antiforgery(await client.GetStringAsync("/Studies/Create"));
        var editHtml = await client.GetStringAsync($"/Studies/{edit}/Edit");
        var listHtml = await client.GetStringAsync("/Studies?pageSize=100");
        string archiveToken;
        await using (var db = app.CreateDbContext())
            archiveToken = (await db.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == archive)).ConcurrencyToken.ToString();
        var before = await SnapshotAsync(app);

        Task<HttpResponseMessage>? holderTask = null;
        string[] typed = ["1.111", "2.222", "3.333", "4.444", "5.555", "6.666", "7.777", "8.888"];
        await using (var busy = await BusyScope.StartAsync(app, () =>
                         client.PostAsync($"/GRR/{holderStudy}/Worksheet?handler=Save", new FormUrlEncodedContent(GrrForm(holderHtml, benchmark.Select(x => x.ToString(System.Globalization.CultureInfo.InvariantCulture)))))))
        {
            // Lưu GR&R: 200, thông điệp bận, số đo vừa nhập còn trên form.
            using (var r = await client.PostAsync($"/GRR/{grr}/Worksheet?handler=Save", new FormUrlEncodedContent(GrrForm(grrHtml, typed))))
            {
                Assert.Equal(HttpStatusCode.OK, r.StatusCode);
                var html = await Text(r);
                Assert.Contains(Busy, html);
                Assert.All(typed, v => Assert.Contains($"value=\"{v}\"", html));
            }
            // Xác nhận nhập GR&R: bản xem trước còn, xác nhận lại được.
            using (var r = await client.PostAsync($"/GRR/{grrImport}/Worksheet?handler=Confirm", Form(("__RequestVerificationToken", WebAppProcess.Antiforgery(grrPreviewHtml)),
                       ("Token", WebAppProcess.StudyToken(importHtml)), ("importKey", importKey))))
            {
                Assert.Equal(HttpStatusCode.OK, r.StatusCode);
                var html = await Text(r);
                Assert.Contains(Busy, html);
                Assert.Equal(importKey, Task029Http.ImportKey().Match(html).Groups[1].Value);
            }
            // Phân tích GR&R (pha 3).
            using (var r = await client.PostAsync($"/GRR/{analysis}/Worksheet?handler=Analyze", Form(("__RequestVerificationToken", WebAppProcess.Antiforgery(analysisHtml)),
                       ("Token", WebAppProcess.StudyToken(analysisHtml)), ("DatasetVersion", Hidden(analysisHtml, "DatasetVersion")))))
            {
                Assert.Equal(HttpStatusCode.OK, r.StatusCode);
                Assert.Contains(Busy, await Text(r));
            }
            // Lưu AR&R: bản nháp hiện lại.
            using (var r = await client.PostAsync($"/ARR/{arr}/Worksheet", Form(("__RequestVerificationToken", WebAppProcess.Antiforgery(arrHtml)),
                       ("Token", WebAppProcess.StudyToken(arrHtml)), ("reference.1", "NG"), ("reference.2", "OK"), ("assessment.1.1.1", "NG"))))
            {
                Assert.Equal(HttpStatusCode.OK, r.StatusCode);
                var html = await Text(r);
                Assert.Contains(Busy, html);
                Assert.Equal("NG", SelectedDecision(html, "reference.1"));
                Assert.Equal("OK", SelectedDecision(html, "reference.2"));
                Assert.Equal("NG", SelectedDecision(html, "assessment.1.1.1"));
            }
            // Xác nhận nhập AR&R: bản xem trước được giữ với mã mới.
            using (var r = await client.PostAsync($"/ARR/{arrImport}/Import?handler=Confirm", Form(("__RequestVerificationToken", WebAppProcess.Antiforgery(arrPreviewHtml)),
                       ("previewId", previewId))))
            {
                Assert.Equal(HttpStatusCode.OK, r.StatusCode);
                var html = await Text(r);
                Assert.Contains(Busy, html);
                previewId = Hidden(html, "previewId");
            }
            // Tạo Study: giữ dữ liệu đã nhập.
            using (var r = await client.PostAsync("/Studies/Create", new FormUrlEncodedContent(StudyForm(createAntiforgery, "Quy trình đang nhập dở"))))
            {
                Assert.Equal(HttpStatusCode.OK, r.StatusCode);
                var html = await Text(r);
                Assert.Contains(Busy, html);
                Assert.Contains("value=\"Quy trình đang nhập dở\"", html);
                Assert.Contains("Giữ dữ liệu form khi bận", html);
            }
            // Sửa Study.
            var editForm = StudyForm(WebAppProcess.Antiforgery(editHtml), "Tên quy trình mới");
            editForm["Id"] = Hidden(editHtml, "Id");
            editForm["ConcurrencyToken"] = Hidden(editHtml, "ConcurrencyToken");
            using (var r = await client.PostAsync($"/Studies/{edit}/Edit", new FormUrlEncodedContent(editForm)))
            {
                Assert.Equal(HttpStatusCode.OK, r.StatusCode);
                var html = await Text(r);
                Assert.Contains(Busy, html);
                Assert.Contains("value=\"Tên quy trình mới\"", html);
            }
            // Lưu trữ và nhân bản Study: chuyển hướng về danh sách, thông điệp bận hiện trên danh sách.
            foreach (var (handler, fields) in new[]
                     {
                         ("Archive", new[] { ("id", archive.ToString()), ("concurrencyToken", archiveToken) }),
                         ("Duplicate", new[] { ("id", edit.ToString()) })
                     })
            {
                using var r = await client.PostAsync($"/Studies?handler={handler}",
                    Form([("__RequestVerificationToken", WebAppProcess.Antiforgery(listHtml)), .. fields]));
                Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
                Assert.Contains(Busy, WebUtility.HtmlDecode(await client.GetStringAsync(r.Headers.Location!.OriginalString)));
            }
            // Phân tích AR&R: chuyển hướng về Worksheet kèm thông điệp.
            await using (var db = app.CreateDbContext())
            {
                var a = await db.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == arrAnalysis);
                using var r = await client.PostAsync($"/ARR/{arrAnalysis}/Worksheet?handler=Analyze", Form(("__RequestVerificationToken", WebAppProcess.Antiforgery(arrHtml)),
                    ("Token", a.ConcurrencyToken.ToString()), ("datasetVersion", a.DatasetVersion.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("pageNumber", "1")));
                Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
                Assert.Contains(Busy, WebUtility.HtmlDecode(await client.GetStringAsync(r.Headers.Location!.OriginalString)));
            }
            // Phát hành báo cáo: 503 với thông điệp TASK-026.
            using (var r = await Task026Http.ExportAsync(client, "grr", reportStudy, reportRun, "pdf"))
            {
                Assert.Equal(HttpStatusCode.ServiceUnavailable, r.StatusCode);
                Assert.Contains(ReportVersionService.BusyMessage, await Text(r));
            }
            Assert.False(busy.Holder.IsCompleted);
            holderTask = busy.Holder;
            Assert.Equal(before, await SnapshotAsync(app));
        }

        // Khóa ngoài được nhả: yêu cầu giữ cổng hoàn tất (thử lại dự phòng của SQLite), các thao tác thử lại thành công.
        using (var holder = await holderTask!.WaitAsync(TimeSpan.FromMinutes(5)))
            Assert.Equal(HttpStatusCode.Redirect, holder.StatusCode);
        Assert.Contains("Hết thời gian chờ cổng ghi", await app.WaitForLogAsync("Hết thời gian chờ cổng ghi"));
        Assert.Contains("tác nhân ngoài cổng ghi", await app.WaitForLogAsync("tác nhân ngoài cổng ghi"));
        Assert.DoesNotContain("HTTP/1.1 500", app.Log);
        using (var again = await client.PostAsync($"/ARR/{arrImport}/Import?handler=Confirm", Form(("__RequestVerificationToken", WebAppProcess.Antiforgery(arrPreviewHtml)),
                   ("previewId", previewId))))
            Assert.Equal(HttpStatusCode.Redirect, again.StatusCode);
        using (var again = await client.PostAsync($"/GRR/{grrImport}/Worksheet?handler=Confirm", Form(("__RequestVerificationToken", WebAppProcess.Antiforgery(grrPreviewHtml)),
                   ("Token", WebAppProcess.StudyToken(importHtml)), ("importKey", importKey))))
            Assert.Equal(HttpStatusCode.Redirect, again.StatusCode);
        await using (var db = app.CreateDbContext())
        {
            Assert.Equal(8, await db.GrrObservations.CountAsync(x => x.StudyId == holderStudy));
            Assert.Equal(8, await db.GrrObservations.CountAsync(x => x.StudyId == grrImport));
            Assert.Equal(0, await db.GrrObservations.CountAsync(x => x.StudyId == grr));
            Assert.False((await db.ArrReferences.SingleAsync(x => x.StudyId == arrImport && x.PartId == 1)).IsAccepted);
        }
    }
    // ---------- §9.13(2): hai thể hiện ứng dụng cùng tệp CSDL ----------

    [Fact]
    public async Task TwoInstancesOnSameDatabase_SecondLogsWarning_BothStart_AndServe()
    {
        await using var first = await WebAppProcess.StartAsync(["--Database:WriteGate:Enabled", "true"]);
        var marker = Path.ChangeExtension(first.DatabasePath, ".instance");
        Assert.Contains($"pid=", await File.ReadAllTextAsync(marker));
        await using var second = await WebAppProcess.StartAsync(["--Database:WriteGate:Enabled", "true"], $"Data Source={first.DatabasePath}");
        Assert.Contains(SqliteInstanceMarker.WarningMessage, second.Log);
        Assert.DoesNotContain(SqliteInstanceMarker.WarningMessage, first.Log[..first.Log.IndexOf("Now listening", StringComparison.Ordinal)]);
        foreach (var app in new[] { first, second })
        {
            using var client = app.CreateClient();
            using var response = await client.GetAsync("/Studies");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        // Tệp dấu vết không phải dữ liệu nghiệp vụ; CSDL vẫn nguyên.
        Assert.True(File.Exists(first.DatabasePath));
    }

    [Theory]
    [InlineData("Database:WriteGate:TimeoutSeconds", "0")]
    [InlineData("Database:WriteGate:Enabled", "co")]
    [InlineData("Database:WriteGate:HoldWarningMilliseconds", "-1")]
    public async Task InvalidWriteGateSetting_StopsStartup_NamingKey(string key, string value)
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => WebAppProcess.StartAsync(["--" + key, value]));
        Assert.Contains($"'{key}'", error.Message);
    }

    /// <summary>
    /// TASK-040 (ADR-003 §4.5.10, IM-D1, thay đổi có chủ đích T1): trước đây khẳng định "không có <c>.instance</c>" khi tắt cổng
    /// (tên cũ <c>DisabledGate_StillServesWrites_AndWritesNoInstanceMarker</c>); nay tệp dấu vết luôn được ghi để <c>MSA.Backup restore</c> nhận ra ứng dụng.
    /// </summary>
    [Fact]
    public async Task DisabledGate_StillServesWrites_AndStillWritesInstanceMarker()
    {
        await using var app = await WebAppProcess.StartAsync(["--Database:WriteGate:Enabled", "false"]);
        var id = await DevFix027bHttpTests.CreateGrrStudyAsync(app);
        using var client = app.CreateClient();
        var html = await client.GetStringAsync($"/GRR/{id}/Worksheet");
        using var response = await client.PostAsync($"/GRR/{id}/Worksheet?handler=Save",
            new FormUrlEncodedContent(GrrForm(html, ["6.25", "8.25", "7.75", "9.75", "9.75", "11.75", "12.25", "14.25"])));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains($"pid={app.ProcessId}\n", File.ReadAllText(Path.ChangeExtension(app.DatabasePath, ".instance")));
    }
}
