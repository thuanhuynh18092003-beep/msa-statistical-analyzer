using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using MSA.Analyzer.Core.ARR;
using MSA.Analyzer.Core.GRR;
using MSA.Analyzer.Infrastructure.Auditing;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Tests.Http;
using MSA.Analyzer.Tests.Task026;
using MSA.Analyzer.Tests.Task034;
using MSA.Analyzer.Web.Hosting;
using MSA.Analyzer.Web.Pages.Reports;
using MSA.Analyzer.Web.ViewModels;
using static MSA.Analyzer.Tests.DevFix086.DevFix086QrTests;

namespace MSA.Analyzer.Tests.DevFix086;

/// <summary>
/// QS-85-2: bảy hành vi đúng của DEV-FIX-085 mà bộ test cũ không giữ. Mã trong ngoặc là đột biến của QC-DEV-FIX-085 mà ca đó bắt.
/// </summary>
public sealed class DevFix086NoticeTests
{
    private const string OldGrr = "crossed-random-effects-1.0";

    private static string Reason(string payload, string algorithm = GrrResult.AlgorithmVersion)
    {
        Assert.False(RunPayload.TryReadGrr(payload, algorithm, out _, out var reason));
        return reason;
    }

    /// <summary>A02: lý do đi vào log qua bộ lọc ký tự điều khiển, nên không tách được thành dòng log giả.</summary>
    [Fact]
    public void Log_EscapesControlCharactersInReason()
    {
        var run = new RunHeader("GRR", Guid.NewGuid(), Guid.NewGuid(), 1, DateTime.UtcNow, GrrResult.AlgorithmVersion, null);
        var logger = new CapturingLogger<PreviewModel>();
        UnreadableRunBlock.Log(logger, new RunPayloadException(run, "tại $.a\r\nfail: dòng giả\u2028x"));
        var (level, message) = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Error, level);
        Assert.DoesNotMatch("[\\p{Cc}\\u2028\\u2029]", message);
        Assert.Contains(@"tại $.a\r\nfail: dòng giả", message, StringComparison.Ordinal);
        Assert.Contains(run.RunId.ToString(), message, StringComparison.Ordinal);
    }

    /// <summary>A03: lý do chỉ có vị trí; văn bản của <see cref="System.Text.Json.JsonException"/> (chép ký tự của payload, tên kiểu .NET) không vào log.</summary>
    [Fact]
    public void Reason_IsPositionOnly_NotExceptionText()
    {
        Assert.Equal("JSON sai cú pháp hoặc thiếu trường tại $, dòng 1, byte 0", Reason("Zbi-mat"));
        Assert.Equal("JSON sai cú pháp hoặc thiếu trường tại $.Parts, dòng 2, byte 16", Reason("{\"Method\":\"x\",\n\"Parts\":\"bi-mat\"}"));
        Assert.Matches(@"^JSON sai cú pháp hoặc thiếu trường tại \$, dòng 1, byte \d+$", Reason("{}"));
    }

    /// <summary>A07: mỗi tỷ lệ của thành phần phương sai được kiểm riêng (đúng giá trị tràn số khi nhân 100). Đối chứng: 1e300 vẫn đọc được.</summary>
    [Theory]
    [InlineData("ContributionRatio")]
    [InlineData("StudyVariationRatio")]
    [InlineData("ToleranceRatio")]
    public void EachRatio_IsCheckedForOverflow(string ratio)
    {
        string With(double value) => Edit(GrrPayload("G-P1-T1"), r => r["Statistics"]!["Components"]![6]![ratio] = value);
        foreach (var algorithm in new[] { GrrResult.AlgorithmVersion, OldGrr })
        {
            Assert.Equal("tỷ lệ không hữu hạn", Reason(With(1e307), algorithm));
            Assert.True(RunPayload.TryReadGrr(With(1e300), algorithm, out _, out _));
        }
    }

    /// <summary>A08, A09: dòng null ở bảng ANOVA cuối và ở danh sách lỗi của phân loại; trước DEV-FIX-085 làm trang lỗi 500.</summary>
    [Fact]
    public void NullRows_InFinalAnovaAndValidationIssues_AreUnreadable()
    {
        foreach (var algorithm in new[] { GrrResult.AlgorithmVersion, OldGrr })
        {
            Assert.Equal("bảng ANOVA có dòng null", Reason(Edit(GrrPayload(), r => r["Statistics"]!["Final"]![1] = null), algorithm));
            Assert.Equal("bảng ANOVA có dòng null", Reason(Edit(GrrPayload(), r => r["Statistics"]!["Final"]!.AsArray().Add(null)), algorithm));
            Assert.Equal("cảnh báo có dòng null", Reason(Edit(GrrPayload(), r => r["Classification"]!["ValidationIssues"] = new JsonArray((JsonNode?)null)), algorithm));
        }
    }

    /// <summary>A04: thông báo nêu người đã chạy run (đọc từ cột của run), ở cả ba trang.</summary>
    [Fact]
    public async Task Notice_NamesWhoRanTheAnalysis()
    {
        await using var app = await WebAppProcess.StartAsync();
        var executor = await TestAuth.EnsureUserAsync(app.DatabasePath, TestUser.Approver);
        Guid grr, grrRun, arr, arrRun;
        await using (var db = app.CreateDbContext())
        {
            (grr, grrRun) = await Task026Data.GrrWithRunAsync(db, "NGUOI-GRR");
            (arr, arrRun) = await Task026Data.ArrWithRunAsync(db, "NGUOI-ARR");
        }
        await using (var connection = new SqliteConnection($"Data Source={app.DatabasePath};Pooling=False;Default Timeout=30"))
        {
            await connection.OpenAsync();
            await BreakRunsAsync(connection, executor);
        }
        using var client = app.CreateClient(TestUser.Viewer);
        foreach (var page in new[] { $"/GRR/{grr}/Results/{grrRun}", $"/ARR/{arr}/Results/{arrRun}", $"/Reports/grr/{grr}/{grrRun}", $"/Reports/arr/{arr}/{arrRun}" })
        {
            var html = WebUtility.HtmlDecode(await client.GetStringAsync(page));
            var notice = Regex.Match(html, "<section[^>]*id=\"run-unreadable\"[\\s\\S]*?</section>").Value;
            Assert.Matches("Người thực hiện</dt><dd[^>]*>Người thử pheduyet.test \\(pheduyet.test\\)</dd>", notice);
        }
    }

    /// <summary>
    /// A05: chính trang báo cáo hỏng đặt no-store, khi xem và khi xuất; gọi thẳng handler vì antiforgery của form Đăng xuất cũng đặt header này và che lỗi.
    /// Log của trang chỉ có vị trí lỗi (A03).
    /// </summary>
    [Fact]
    public async Task DamagedReport_SetsNoStoreItself()
    {
        await using var database = await Task026Database.CreateAsync();
        Guid grr, grrRun, arr, arrRun;
        await using (var db = database.Context())
        {
            (grr, grrRun) = await Task026Data.GrrWithRunAsync(db, "NS-GRR");
            (arr, arrRun) = await Task026Data.ArrWithRunAsync(db, "NS-ARR");
        }
        await using (var connection = new SqliteConnection(database.ConnectionString))
        {
            await connection.OpenAsync();
            await BreakRunsAsync(connection, null);
        }
        foreach (var (kind, study, run) in new[] { ("grr", grr, grrRun), ("arr", arr, arrRun) })
        foreach (var (status, handler) in new (int, Func<PreviewModel, Task>)[]
        {
            (StatusCodes.Status200OK, m => m.OnGetAsync(kind, study, run, 1, default)),
            (StatusCodes.Status422UnprocessableEntity, m => m.OnPostExportAsync(kind, study, run, 1, "pdf", default))
        })
        {
            await using var db = database.Context();
            var http = new DefaultHttpContext();
            var logger = new CapturingLogger<PreviewModel>();
            var model = new PreviewModel(Task026Data.Service(db), new ConfigurationBuilder().Build(), logger, new AuditQueryService(db))
            { PageContext = new PageContext { HttpContext = http } };
            await handler(model);
            Assert.NotNull(model.Unreadable);
            Assert.Equal((status, NoCacheHeaders.CacheControl, NoCacheHeaders.Pragma),
                (http.Response.StatusCode, http.Response.Headers.CacheControl.ToString(), http.Response.Headers.Pragma.ToString()));
            Assert.EndsWith("không đọc được: JSON sai cú pháp hoặc thiếu trường tại $, dòng 1, byte 0.", Assert.Single(logger.Entries).Message, StringComparison.Ordinal);
        }
    }

    /// <summary>Như một công cụ SQL ngoài ứng dụng: bỏ trigger chỉ-thêm rồi làm hỏng payload của mọi run và đặt người chạy.</summary>
    private static async Task BreakRunsAsync(SqliteConnection connection, string? executor)
    {
        var names = new List<string>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT name FROM sqlite_master WHERE type='trigger' AND tbl_name IN ('GrrAnalysisRuns','ArrAnalysisRuns')";
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync()) names.Add(reader.GetString(0));
        }
        foreach (var name in names) await Task026Data.ExecuteAsync(connection, $"DROP TRIGGER \"{name}\"");
        foreach (var table in new[] { "GrrAnalysisRuns", "ArrAnalysisRuns" })
            await Task026Data.ExecuteAsync(connection, $"UPDATE {table} SET Payload = 'Zbi-mat', ExecutedByUserId = {(executor is null ? "NULL" : $"'{executor}'")}");
    }
}
