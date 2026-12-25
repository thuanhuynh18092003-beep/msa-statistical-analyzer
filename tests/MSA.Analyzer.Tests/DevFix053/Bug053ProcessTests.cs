using System.Net;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Infrastructure.Migrations;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Tests.Http;
using MSA.Analyzer.Tests.Task026;
using Xunit.Abstractions;

namespace MSA.Analyzer.Tests.DevFix053;

/// <summary>
/// DEV-FIX-053: tái hiện các bước 3, 5, 7 của BUG-053 trên ứng dụng chạy thật (Kestrel, Production, SQLite cô lập), báo cáo phát hành và
/// Tải lại qua HTTP, câu DML chạy từ kết nối SQLite ngoài ứng dụng. Sau sửa: mọi bước bị trigger từ chối (foreign_keys tắt và bật), Tải lại
/// trả đúng byte đã phát hành, phát hành mới (hai tab cùng lúc) vẫn chạy và mã trùng vẫn 409. Đối chứng "trước sửa": gỡ đúng hai trigger
/// mới (bằng SQL Down của migration, tương đương CSDL ở trạng thái <c>5aa540a</c>) thì cả ba bước thành công và Tải lại phát tệp giả.
/// Diễn biến ghi ra đầu ra test (có trong .trx).
/// </summary>
[Collection(Task026Collection.Name)]
public sealed class Bug053ProcessTests(ITestOutputHelper output)
{
    private static byte[] Forge(byte[] original) => [.. original.AsSpan(0, original.Length - 10), .. "%DF053-GIA\n"u8];

    private static async Task<string?> TryAsync(string databasePath, bool foreignKeys, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new SqliteConnection($"Data Source={databasePath};Default Timeout=30;Pooling=False");
        await connection.OpenAsync();
        await Task026Data.ExecuteAsync(connection, $"PRAGMA foreign_keys = {(foreignKeys ? "ON" : "OFF")}");
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        try
        {
            await command.ExecuteNonQueryAsync();
            return null;
        }
        catch (SqliteException e)
        {
            return e.Message;
        }
    }

    private static async Task<(List<string> Records, List<string> Contents)> SnapshotAsync(string databasePath)
    {
        await using var connection = new SqliteConnection($"Data Source={databasePath};Default Timeout=30;Pooling=False");
        await connection.OpenAsync();
        return await ReportGuard.SnapshotAsync(connection);
    }

    private static async Task<string[]> RecordColumnsAsync(string databasePath)
    {
        await using var connection = new SqliteConnection($"Data Source={databasePath};Pooling=False");
        await connection.OpenAsync();
        return await ReportGuard.ColumnsAsync(connection, ReportGuard.Records);
    }

    /// <summary>Bước 3: thay nội dung tệp PDF đã phát hành.</summary>
    private static string Step3 => "REPLACE INTO ReportRecordContents (ReportRecordId, Content) VALUES ($id, $content)";

    /// <summary>Bước 5: thay bản ghi cùng Id, các cột giữ nguyên trừ Sha256/SizeBytes lấy theo bản giả.</summary>
    private static string Step5(string[] columns, string id, byte[] forged) => ReportGuard.Copy("REPLACE", ReportGuard.Records, columns,
        $"\"Id\" = {ReportGuard.Lit(id)}", new Dictionary<string, string>
        {
            ["Sha256"] = ReportGuard.Lit(ReportVersionService.Sha256Hex(forged)), ["SizeBytes"] = forged.LongLength.ToString(System.Globalization.CultureInfo.InvariantCulture)
        });

    /// <summary>Bước 7: Id mới, trùng ReportCode và (StudyId, ReportVersion) của báo cáo XLSX khác.</summary>
    private static string Step7(string[] columns, string id) => ReportGuard.Copy("REPLACE", ReportGuard.Records, columns,
        $"\"Id\" = {ReportGuard.Lit(id)}", new Dictionary<string, string>
        {
            ["Id"] = ReportGuard.Lit(ReportGuard.NewId()), ["GeneratedAtUtc"] = ReportGuard.Lit("2026-01-01 00:00:00")
        });

    private static async Task<(HttpStatusCode Status, string? Type, byte[] Body)> DownloadAsync(HttpClient client, Guid id)
    {
        using var response = await client.GetAsync($"/Reports/Versions/{id}/Download");
        return (response.StatusCode, response.Content.Headers.ContentType?.MediaType, await response.Content.ReadAsByteArrayAsync());
    }

    private void Log(string line) => output.WriteLine(line);

    [Fact]
    public async Task Bug053Steps3_5_7_AreRejectedOnRunningApp_DownloadReturnsIssuedBytes_AndControlWithoutNewTriggersReproducesBug()
    {
        await using var app = await WebAppProcess.StartAsync();
        Guid a, aRun, b, bRun;
        await using (var db = app.CreateDbContext())
        {
            (a, aRun) = await Task026Data.GrrWithRunAsync(db, "P53-PDF");
            (b, bRun) = await Task026Data.ArrWithRunAsync(db, "P53-XLSX");
        }
        using var engineer = app.CreateClient();
        var token = await Task026Http.AntiforgeryAsync(engineer);
        byte[] pdf, xlsx;
        using (var response = await Task026Http.ExportAsync(engineer, "grr", a, aRun, "pdf", token))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            pdf = await response.Content.ReadAsByteArrayAsync();
        }
        using (var response = await Task026Http.ExportAsync(engineer, "arr", b, bRun, "xlsx", token))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            xlsx = await response.Content.ReadAsByteArrayAsync();
        }
        Guid pdfId, xlsxId;
        string xlsxCode;
        await using (var db = app.CreateDbContext())
        {
            pdfId = await db.ReportRecords.Where(x => x.StudyId == a).Select(x => x.Id).SingleAsync();
            (xlsxId, xlsxCode) = await db.ReportRecords.Where(x => x.StudyId == b).Select(x => ValueTuple.Create(x.Id, x.ReportCode!)).SingleAsync();
        }
        var pdfKey = pdfId.ToString().ToUpperInvariant();
        var xlsxKey = xlsxId.ToString().ToUpperInvariant();
        var forged = Forge(pdf);
        var columns = await RecordColumnsAsync(app.DatabasePath);
        Log($"Phát hành qua HTTP: PDF {pdfKey} ({pdf.Length} byte, SHA-256 {ReportVersionService.Sha256Hex(pdf)}), XLSX {xlsxCode} {xlsxKey} ({xlsx.Length} byte).");
        await using (var connection = new SqliteConnection($"Data Source={app.DatabasePath};Pooling=False"))
        {
            await connection.OpenAsync();
            Assert.Equal(6, await ReportGuard.TriggerCountAsync(connection, ReportVersionTriggers.AllNames));
        }

        // ---------- Sau sửa: bước 3, 5, 7 bị từ chối, foreign_keys tắt (mặc định kết nối SQLite) và bật ----------
        var before = await SnapshotAsync(app.DatabasePath);
        foreach (var foreignKeys in new[] { false, true })
        {
            var fk = foreignKeys ? "ON" : "OFF";
            var step3 = await TryAsync(app.DatabasePath, foreignKeys, Step3, ("$id", pdfKey), ("$content", forged));
            var step5 = await TryAsync(app.DatabasePath, foreignKeys, Step5(columns, pdfKey, forged));
            var step7 = await TryAsync(app.DatabasePath, foreignKeys, Step7(columns, xlsxKey));
            Log($"[SAU] foreign_keys {fk}: bước 3 → {step3 ?? "thành công"}; bước 5 → {step5 ?? "thành công"}; bước 7 → {step7 ?? "thành công"}");
            foreach (var (step, error) in new[] { ("3", step3), ("5", step5), ("7", step7) })
                Assert.True(error?.Contains(ReportVersionTriggers.Message, StringComparison.Ordinal) == true, $"bước {step}, foreign_keys {fk}: {error ?? "thành công"}");
            var now = await SnapshotAsync(app.DatabasePath);
            Assert.Equal(before.Records, now.Records);
            Assert.Equal(before.Contents, now.Contents);
        }
        var pdfDownload = await DownloadAsync(engineer, pdfId);
        var xlsxDownload = await DownloadAsync(engineer, xlsxId);
        Log($"[SAU] Tải lại PDF: {(int)pdfDownload.Status} {pdfDownload.Type}, đúng byte đã phát hành: {pdfDownload.Body.AsSpan().SequenceEqual(pdf)}; " +
            $"Tải lại XLSX: {(int)xlsxDownload.Status} {xlsxDownload.Type}, đúng byte: {xlsxDownload.Body.AsSpan().SequenceEqual(xlsx)}");
        Assert.Equal((HttpStatusCode.OK, "application/pdf"), (pdfDownload.Status, pdfDownload.Type));
        Assert.Equal(pdf, pdfDownload.Body);
        Assert.Equal((HttpStatusCode.OK, Task026Http.Xlsx), (xlsxDownload.Status, xlsxDownload.Type));
        Assert.Equal(xlsx, xlsxDownload.Body);

        // Phát hành mới vẫn chạy: hai tab cùng xuất (PDF + XLSX) trên Study A → 200, số 2 và 3; mã trùng khi Mã Study dùng lại → 409.
        using var secondTab = app.CreateClient();
        var secondToken = await Task026Http.AntiforgeryAsync(secondTab);
        var tabs = await Task.WhenAll(Task026Http.ExportAsync(engineer, "grr", a, aRun, "pdf", token), Task026Http.ExportAsync(secondTab, "grr", a, aRun, "xlsx", secondToken));
        foreach (var tab in tabs) using (tab) Assert.Equal(HttpStatusCode.OK, tab.StatusCode);
        await using (var db = app.CreateDbContext())
            Assert.Equal([1, 2, 3], await db.ReportRecords.Where(x => x.StudyId == a).OrderBy(x => x.ReportVersion).Select(x => x.ReportVersion).ToListAsync());
        await using (var db = app.CreateDbContext())
            Assert.Equal(1, await db.ExecuteSqlRawInWriteTransactionAsync("UPDATE \"AnalysisStudies\" SET \"Code\" = 'P53-PDF-CU' WHERE \"Id\" = {0}", a));
        Guid c, cRun;
        await using (var db = app.CreateDbContext()) (c, cRun) = await Task026Data.GrrWithRunAsync(db, "P53-PDF");
        using (var conflict = await Task026Http.ExportAsync(engineer, "grr", c, cRun, "pdf", token))
        {
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
            Assert.Contains("Mã báo cáo P53-PDF-BC001 đã được dùng cho một nghiên cứu khác", WebUtility.HtmlDecode(await conflict.Content.ReadAsStringAsync()));
        }
        Log("[SAU] Hai tab cùng xuất: 200/200, số phiên bản 2 và 3. Mã báo cáo trùng khi Mã Study dùng lại: 409.");

        // ---------- Đối chứng trước sửa: gỡ đúng hai trigger mới (SQL Down của migration ReportVersionInsertGuard) ----------
        await using (var connection = new SqliteConnection($"Data Source={app.DatabasePath};Default Timeout=30;Pooling=False"))
        {
            await connection.OpenAsync();
            foreach (var sql in ReportVersionTriggers.DropInsertGuards) await Task026Data.ExecuteAsync(connection, sql);
            Assert.Equal(0, await ReportGuard.TriggerCountAsync(connection, ReportVersionTriggers.InsertGuardNames));
            Assert.Equal(4, await ReportGuard.TriggerCountAsync(connection, ReportVersionTriggers.Names));
        }
        var b3 = await TryAsync(app.DatabasePath, false, Step3, ("$id", pdfKey), ("$content", forged));
        var afterStep3 = await DownloadAsync(engineer, pdfId);
        var b5 = await TryAsync(app.DatabasePath, false, Step5(columns, pdfKey, forged));
        var afterStep5 = await DownloadAsync(engineer, pdfId);
        var b7 = await TryAsync(app.DatabasePath, false, Step7(columns, xlsxKey));
        var afterStep7 = await DownloadAsync(engineer, xlsxId);
        long originalLeft;
        await using (var db = app.CreateDbContext()) originalLeft = await db.ReportRecords.CountAsync(x => x.Id == xlsxId);
        Log($"[TRƯỚC] bước 3 → {b3 ?? "thành công"}; Tải lại PDF: {(int)afterStep3.Status} {afterStep3.Type}");
        Log($"[TRƯỚC] bước 5 → {b5 ?? "thành công"}; Tải lại PDF: {(int)afterStep5.Status} {afterStep5.Type}, byte = bản giả: {afterStep5.Body.AsSpan().SequenceEqual(forged)}");
        Log($"[TRƯỚC] bước 7 → {b7 ?? "thành công"}; dòng gốc {xlsxCode} còn: {originalLeft}; Tải lại XLSX gốc: {(int)afterStep7.Status}");
        Assert.Null(b3);
        Assert.Equal(HttpStatusCode.InternalServerError, afterStep3.Status); // kiểm SHA-256 của TASK-026 bắt được khi chỉ thay nội dung
        Assert.Contains("report-integrity-error", System.Text.Encoding.UTF8.GetString(afterStep3.Body), StringComparison.Ordinal);
        Assert.Null(b5);
        Assert.Equal((HttpStatusCode.OK, "application/pdf"), (afterStep5.Status, afterStep5.Type));
        Assert.Equal(forged, afterStep5.Body); // BUG-053: phát tệp giả như bản đã phát hành
        Assert.Null(b7);
        Assert.Equal(0, originalLeft);
        Assert.Equal(HttpStatusCode.NotFound, afterStep7.Status);
    }
}
