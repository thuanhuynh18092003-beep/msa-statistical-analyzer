using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Core.ARR;
using MSA.Analyzer.Core.GRR;
using MSA.Analyzer.Core.Models;
using MSA.Analyzer.Core.Qr;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Qr;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Tests.Http;
using MSA.Analyzer.Tests.Task026;
using MSA.Analyzer.Tests.Task034;
using MSA.Analyzer.Tests.Task044;

namespace MSA.Analyzer.Tests.DevFix085;

/// <summary>
/// DEV-FIX-085: payload của run hỏng trong CSDL. Trang Kết quả GR&amp;R, AR&amp;R và báo cáo hiện thông báo tiếng Việt thay cho 500, không có số liệu nào,
/// không ghi CSDL và để lại một dòng log lỗi kèm mã run. Run lành đọc ra đúng như trước.
/// </summary>
public sealed class DevFix085PayloadTests
{
    private const string Message = "Không đọc được dữ liệu kết quả của lần phân tích này.";

    private static string Edit(string payload, Action<JsonObject> edit)
    {
        var root = JsonNode.Parse(payload)!.AsObject();
        edit(root);
        return root.ToJsonString();
    }

    /// <summary>Sáu kiểu hỏng QC đã ghi nhận (payload500) và các kiểu trước đây hiện 0 hoặc bảng rỗng thay vì báo lỗi.</summary>
    private static Dictionary<string, string> BrokenGrr(string good) => new()
    {
        ["{}"] = "{}", ["null"] = "null", ["không phải JSON"] = "x", ["rỗng"] = "", ["bị cắt"] = good[..(good.Length / 2)], ["sai kiểu"] = "[1]",
        ["Statistics null"] = Edit(good, r => r["Statistics"] = null),
        ["Components null"] = Edit(good, r => r["Statistics"]!["Components"] = null),
        ["Classification null"] = Edit(good, r => r["Classification"] = null),
        ["thiếu Classification"] = Edit(good, r => r.Remove("Classification")),
        ["thiếu Components"] = Edit(good, r => r["Statistics"]!.AsObject().Remove("Components")),
        ["thiếu GrrRatio"] = Edit(good, r => r["Statistics"]!.AsObject().Remove("GrrRatio")),
        ["thành phần thiếu tỷ lệ"] = Edit(good, r => r["Statistics"]!["Components"]![0]!.AsObject().Remove("StudyVariationRatio")),
        ["dòng ANOVA null"] = Edit(good, r => r["Statistics"]!["Full"]!.AsArray().Add(null)),
        ["thành phần null"] = Edit(good, r => r["Statistics"]!["Components"]![0] = null),
        ["cảnh báo null"] = Edit(good, r => r["Statistics"]!["Warnings"]!.AsArray().Add(null)),
        ["phân loại lạ"] = Edit(good, r => r["Classification"]!["Status"] = 99),
        ["tỷ lệ tràn số"] = Edit(good, r => r["Statistics"]!["Components"]![0]!["StudyVariationRatio"] = 1e307),
        ["số vô hạn"] = Regex.Replace(good, "\"GrrRatio\":[^,}]+", "\"GrrRatio\":1e999"),
        // DEV-FIX-086 (BUG-086): các kiểu trước đây vẫn hiện "Passed" và xuất được báo cáo. Đủ danh sách điều kiện: DevFix086PayloadTests.
        ["ANOVA thiếu F và p"] = Edit(good, r =>
        {
            foreach (var table in new[] { "Full", "Final" })
            foreach (var row in r["Statistics"]![table]!.AsArray())
            foreach (var key in new[] { "F", "PValue", "ErrorTerm", "DenominatorDf", "FDiagnostic" })
                Assert.True(row!.AsObject().Remove(key));
        }),
        ["Components rỗng"] = Edit(good, r => r["Statistics"]!["Components"] = new JsonArray()),
        ["mất dòng Total GR&R"] = Edit(good, r => r["Statistics"]!["Components"]!.AsArray().RemoveAt(4)),
        ["ANOVA rỗng"] = Edit(good, r => { r["Statistics"]!["Full"] = new JsonArray(); r["Statistics"]!["Final"] = new JsonArray(); }),
        ["GrrRatio null"] = Edit(good, r => r["Statistics"]!["GrrRatio"] = null)
    };

    private static Dictionary<string, string> BrokenArr(string good) => new()
    {
        ["{}"] = "{}", ["null"] = "null", ["không phải JSON"] = "x",
        ["Appraisers null"] = Edit(good, r => r["Appraisers"] = null),
        ["người đánh giá null"] = Edit(good, r => r["Appraisers"]![0] = null),
        ["thiếu Appraisers"] = Edit(good, r => r.Remove("Appraisers")),
        ["thiếu Parts"] = Edit(good, r => r.Remove("Parts")),
        ["số vô hạn"] = Regex.Replace(good, "\"FleissKappa\":[^,}]+", "\"FleissKappa\":1e999"),
        ["Appraisers rỗng"] = Edit(good, r => r["Appraisers"] = new JsonArray()),
        ["mất một người đánh giá"] = Edit(good, r => r["Appraisers"]!.AsArray().RemoveAt(0))
    };

    private static async Task<SqliteConnection> OpenAsync(string path)
    {
        var connection = new SqliteConnection($"Data Source={path};Pooling=False;Default Timeout=30");
        await connection.OpenAsync();
        return connection;
    }

    /// <summary>Sửa payload như một công cụ SQL ngoài ứng dụng: bỏ trigger chỉ-thêm của bảng run rồi ghi.</summary>
    private static async Task DropGuardsAsync(SqliteConnection connection)
    {
        var names = new List<string>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT name FROM sqlite_master WHERE type='trigger' AND tbl_name IN ('GrrAnalysisRuns','ArrAnalysisRuns')";
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync()) names.Add(reader.GetString(0));
        }
        foreach (var name in names) await Task026Data.ExecuteAsync(connection, $"DROP TRIGGER \"{name}\"");
    }

    private static async Task SetPayloadAsync(SqliteConnection connection, string table, Guid run, string payload)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"UPDATE {table} SET Payload = $p WHERE Id = $id";
        command.Parameters.AddWithValue("$p", payload);
        command.Parameters.AddWithValue("$id", run.ToString().ToUpperInvariant());
        Assert.Equal(1, await command.ExecuteNonQueryAsync());
    }

    private static int Lines(WebAppProcess app, Guid run) =>
        app.Log.Split('\n').Count(x => x.Contains("không đọc được", StringComparison.Ordinal) && x.Contains(run.ToString(), StringComparison.Ordinal));

    private static void AssertNotice(string name, HttpStatusCode expected, HttpResponseMessage response, string html, Guid run)
    {
        Assert.True(response.StatusCode == expected, $"{name}: {(int)response.StatusCode}\n{html}");
        html = WebUtility.HtmlDecode(html);
        Assert.Contains(Message, html, StringComparison.Ordinal);
        Assert.Contains($"id=\"run-unreadable\" data-run-id=\"{run}\"", html, StringComparison.Ordinal);
        // Chỉ xét phần nội dung: token antiforgery ở thanh đầu trang là chuỗi ngẫu nhiên.
        var main = Regex.Match(html, "<main[\\s\\S]*?</main>").Value;
        Assert.Contains(Message, main, StringComparison.Ordinal);
        // Không số liệu, không biểu đồ, không nút dẫn tới báo cáo; không thông báo "chưa có kết quả".
        foreach (var absent in new[] { "<table", "<canvas", "%", "NDC", "ndc", "Kappa", "Chưa có kết quả", "Xem báo cáo", "handler=Export", "Không thể xử lý" })
            Assert.False(main.Contains(absent, StringComparison.Ordinal), $"{name}: có '{absent}'\n{main}");
    }

    [Fact]
    public async Task DamagedPayload_ShowsNotice_NoFigures_NoWrites_LogsRunId()
    {
        await using var app = await WebAppProcess.StartAsync();
        Guid grrStudy, grrRun, arrStudy, arrRun, otherStudy, otherRun;
        await using (var db = app.CreateDbContext())
        {
            (grrStudy, grrRun) = await Task026Data.GrrWithRunAsync(db, "HONG-GRR");
            (arrStudy, arrRun) = await Task026Data.ArrWithRunAsync(db, "HONG-ARR");
            (otherStudy, otherRun) = await Task026Data.GrrWithRunAsync(db, "LANH-GRR");
        }
        using var client = app.CreateClient(TestUser.Engineer);
        var healthy = await client.GetStringAsync($"/GRR/{otherStudy}/Results/{otherRun}");
        var token = WebAppProcess.Antiforgery(await client.GetStringAsync($"/Reports/grr/{otherStudy}/{otherRun}"));
        await using var connection = await OpenAsync(app.DatabasePath);
        await DropGuardsAsync(connection);

        foreach (var (kind, table, study, run) in new[] { ("grr", "GrrAnalysisRuns", grrStudy, grrRun), ("arr", "ArrAnalysisRuns", arrStudy, arrRun) })
        {
            string good;
            await using (var db = app.CreateDbContext())
                good = kind == "grr" ? (await db.GrrAnalysisRuns.AsNoTracking().SingleAsync(x => x.Id == run)).Payload
                    : (await db.ArrAnalysisRuns.AsNoTracking().SingleAsync(x => x.Id == run)).Payload;
            var results = $"/{kind.ToUpperInvariant()}/{study}/Results/{run}";
            var report = $"/Reports/{kind}/{study}/{run}";
            string[] pages = kind == "grr" ? [results, $"/GRR/{study}/Results", report, report + "?format=pdf"] : [results, report, report + "?format=xlsx"];
            foreach (var (name, payload) in kind == "grr" ? BrokenGrr(good) : BrokenArr(good))
            {
                await SetPayloadAsync(connection, table, run, payload);
                var before = await RoleMatrixHttpTests.SnapshotAsync(app.DatabasePath);
                var audit = await Task026Data.ScalarAsync(connection, "SELECT COUNT(*) FROM AuditEvents");
                var lines = Lines(app, run);
                foreach (var page in pages)
                {
                    using var response = await client.GetAsync(page);
                    AssertNotice($"{kind} {name} {page}", HttpStatusCode.OK, response, await response.Content.ReadAsStringAsync(), run);
                }
                foreach (var format in new[] { "pdf", "xlsx" })
                {
                    using var export = await client.PostAsync(report + "?handler=Export", new FormUrlEncodedContent(
                        [new("__RequestVerificationToken", token), new("format", format)]));
                    AssertNotice($"{kind} {name} xuất {format}", HttpStatusCode.UnprocessableEntity, export, await export.Content.ReadAsStringAsync(), run);
                    Assert.Null(export.Content.Headers.ContentDisposition);
                }
                Assert.Equal(before, await RoleMatrixHttpTests.SnapshotAsync(app.DatabasePath));
                Assert.Equal(audit, await Task026Data.ScalarAsync(connection, "SELECT COUNT(*) FROM AuditEvents"));
                var expected = lines + pages.Length + 2;
                for (var i = 0; i < 200 && Lines(app, run) < expected; i++) await Task.Delay(50);
                Assert.Equal(expected, Lines(app, run));
            }
            // Trả lại payload gốc: trang hiện số liệu như thường, tức là không trạng thái hỏng nào bị nhớ lại.
            await SetPayloadAsync(connection, table, run, good);
            var restored = await client.GetStringAsync(results);
            Assert.DoesNotContain("run-unreadable", restored, StringComparison.Ordinal);
            Assert.Contains("<table", restored, StringComparison.Ordinal);
        }
        Assert.Contains("fail: ", app.Log, StringComparison.Ordinal);
        Assert.DoesNotContain("Unhandled", app.Log, StringComparison.OrdinalIgnoreCase);
        // Run không tồn tại vẫn 404; run lành khác không đổi.
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/ARR/{arrStudy}/Results/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/Reports/grr/{grrStudy}/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal(Normalize(healthy), Normalize(await client.GetStringAsync($"/GRR/{otherStudy}/Results/{otherRun}")));

        static string Normalize(string html) => Regex.Replace(html, "(__RequestVerificationToken\"[^>]*value=\"|nonce=\")[^\"]+", "$1");
    }

    /// <summary>
    /// Báo cáo và tem đã phát hành trước khi hỏng vẫn thấy được; Người phê duyệt vẫn thu hồi được tem; không tạo được đề nghị hay tem mới; tra cứu
    /// không báo hợp lệ.
    /// </summary>
    [Fact]
    public async Task DamagedPayload_QrPanel_AllowsOnlyRevocation()
    {
        await using var app = await WebAppProcess.StartAsync(QrHttpTests.EnabledArgs);
        var (study, run) = await QrSupport.SeedGrrAsync(app.CreateDbContext, "HONG-QR", executedBy: "u-nguoi-chay");
        await using var db = app.CreateDbContext();
        QrApprovalService Side(string user) => new(db, QrSupport.Eligibility(), QrSupport.Options, Task035.TestAudit.Trail(user));
        Assert.True((await Side("u-nguoi-de-nghi").RequestAsync(study, run, 0, default)).Succeeded);
        var labelId = (await Side("u-nguoi-duyet").ApproveAsync(study, run, 1, null, default)).LabelId!.Value;
        var code = (await db.Labels.AsNoTracking().SingleAsync(x => x.Id == labelId)).LookupCode;
        using var engineer = app.CreateClient(TestUser.Engineer);
        using var approver = app.CreateClient(TestUser.Approver);
        var page = $"/GRR/{study}/Results/{run}";
        Assert.Contains("Hợp lệ", WebUtility.HtmlDecode(await engineer.GetStringAsync("/q/" + code)), StringComparison.Ordinal);

        await using (var connection = await OpenAsync(app.DatabasePath))
        {
            await DropGuardsAsync(connection);
            // Thiếu một trường mà điều kiện tạo tem không dùng: đọc lỏng thì trang báo hỏng trong khi vẫn in lại được tem.
            var good = (await db.GrrAnalysisRuns.AsNoTracking().SingleAsync(x => x.Id == run)).Payload;
            await SetPayloadAsync(connection, "GrrAnalysisRuns", run, BrokenGrr(good)["thành phần thiếu tỷ lệ"]);
        }
        var before = await RoleMatrixHttpTests.SnapshotAsync(app.DatabasePath);
        var html = WebUtility.HtmlDecode(await engineer.GetStringAsync(page));
        Assert.Contains(Message, html, StringComparison.Ordinal);
        Assert.Contains($"data-label-id=\"{labelId}\"", html, StringComparison.Ordinal);
        // BUG-085: khối Tem QR nêu đúng nguyên nhân, không khuyên phân tích lại (phân tích lại trả về chính run hỏng).
        Assert.Contains("data-outcome=\"NotEvaluated\">Không đánh giá được<", html, StringComparison.Ordinal);
        Assert.Contains(QrRuleCodes.Describe(QrRuleCodes.Integrity), html, StringComparison.Ordinal);
        Assert.DoesNotContain(QrRuleCodes.Describe(QrRuleCodes.Algorithm), html, StringComparison.Ordinal);
        var lookup = await engineer.GetStringAsync("/q/" + code);
        Assert.Matches("id=\"lookup-status\" data-state=\"(?!Valid)", lookup);
        Assert.DoesNotContain("id=\"lookup-figures\"", lookup, StringComparison.Ordinal);
        using (var reprint = await PostAsync(engineer, "QrReprint", html))
        {
            Assert.Equal(HttpStatusCode.Conflict, reprint.StatusCode);
            var refused = WebUtility.HtmlDecode(await reprint.Content.ReadAsStringAsync());
            Assert.Contains(Message, refused, StringComparison.Ordinal);
            Assert.Contains(QrRuleCodes.Integrity, refused, StringComparison.Ordinal);
            Assert.DoesNotContain(QrRuleCodes.Algorithm, refused, StringComparison.Ordinal);
        }
        Assert.Equal(before, await RoleMatrixHttpTests.SnapshotAsync(app.DatabasePath));
        using (var revoke = await PostAsync(approver, "QrRevokeLabel", await approver.GetStringAsync(page)))
            Assert.Equal(HttpStatusCode.Redirect, revoke.StatusCode);
        Assert.Equal(labelId, (await db.LabelRevocations.AsNoTracking().SingleAsync()).LabelId);

        Task<HttpResponseMessage> PostAsync(HttpClient client, string handler, string source) => client.PostAsync($"{page}?handler={handler}",
            new FormUrlEncodedContent([new("__RequestVerificationToken", WebAppProcess.Antiforgery(source)), new("labelId", labelId.ToString()), new("reason", "Dữ liệu run bị hỏng")]));
    }

    /// <summary>Payload do bộ tính thật ghi: bộ đọc chặt trả về đúng nội dung (ghi lại trùng từng byte), kể cả trường null khi không có giới hạn quy cách.</summary>
    [Fact]
    public async Task HealthyPayloads_RoundTripUnchanged()
    {
        await using var database = await Task026Database.CreateAsync();
        await using var db = database.Context();
        decimal[][] sets = [[6.25m, 8.25m, 7.75m, 9.75m, 9.75m, 11.75m, 12.25m, 14.25m], [5, 5, 5, 5, 5, 5, 5, 5], [1, 2, 1, 2, 1, 2, 1, 2], [1, 1, 2, 2, 1, 1, 2, 2],
            [1, 1, 1, 1, 2, 2, 2, 2]];
        foreach (var (values, spec) in sets.SelectMany(v => new[] { (v, false), (v, true) }))
        {
            var id = await new StudyService(db).CreateAsync(Task031.Task031Db.GrrRequest($"S{Guid.NewGuid():N}"[..20], spec ? 0 : null, spec ? 16 : null));
            var service = new GrrWorksheetService(db);
            var (study, rows) = await service.LoadAsync(id);
            await service.SaveAsync(id, study.ConcurrencyToken, rows.Select((r, i) => r with { Measurement = values[i] }).ToList());
            db.ChangeTracker.Clear();
            var ready = await service.GetReadinessAsync(id);
            await service.AnalyzeAsync(id, ready.ConcurrencyToken, ready.DatasetVersion, default);
            db.ChangeTracker.Clear();
        }
        var payloads = await db.GrrAnalysisRuns.AsNoTracking().Select(x => x.Payload).ToListAsync();
        Assert.Equal(sets.Length * 2, payloads.Count);
        foreach (var payload in payloads)
        {
            Assert.True(RunPayload.TryReadGrr(payload, GrrResult.AlgorithmVersion, out var snapshot, out var reason), reason + "\n" + payload);
            Assert.Equal(payload, JsonSerializer.Serialize(snapshot));
        }

        // AR&R: kết hợp có và không có tiêu chuẩn, hoàn toàn đồng nhất (kappa không xác định) và có sai khác.
        foreach (var (standard, same) in new[] { (true, true), (true, false), (false, true), (false, false) })
        {
            var input = new List<AttributeAssessment>();
            for (var p = 1; p <= 4; p++)
            for (var a = 1; a <= 2; a++)
            for (var t = 1; t <= 2; t++)
                input.Add(new($"{p}", $"{a}", t, same || (p + a * t) % 3 != 0, standard ? same || p % 2 == 1 : null));
            var payload = JsonSerializer.Serialize(new AttributeAgreementCalculator().Calculate(input));
            Assert.True(RunPayload.TryReadArr(payload, AttributeResult.AlgorithmVersion, out var result, out var reason), reason + "\n" + payload);
            Assert.Equal(payload, JsonSerializer.Serialize(result));
        }
    }

    /// <summary>Lý do hỏng nêu vị trí, không lặp giá trị trong payload; ngoại lệ mang đúng run.</summary>
    [Fact]
    public void Reason_NamesPlace_NotValue()
    {
        var header = new RunHeader("GRR", Guid.NewGuid(), Guid.NewGuid(), 3, DateTime.UtcNow, "x", null);
        var error = Assert.Throws<RunPayloadException>(() => RunPayload.ReadGrr("{\"Statistics\":\"bi-mat-88\"}", header));
        Assert.Same(header, error.Run);
        Assert.Contains("$.Statistics", error.Reason, StringComparison.Ordinal);
        Assert.Contains(header.RunId.ToString(), error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("bi-mat-88", error.Message, StringComparison.Ordinal);
    }
}
