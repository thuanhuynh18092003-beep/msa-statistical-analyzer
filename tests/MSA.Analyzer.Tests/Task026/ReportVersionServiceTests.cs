using ClosedXML.Excel;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Migrations;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Tests.Reporting;
using MSA.Analyzer.Web.Reporting;
using MSA.Analyzer.Web.ViewModels;

namespace MSA.Analyzer.Tests.Task026;

/// <summary>TASK-026: phát hành, lưu, tải lại và liệt kê phiên bản báo cáo trên SQLite tệp tạm đã migrate (có trigger).</summary>
[Collection(Task026Collection.Name)]
public sealed class ReportVersionServiceTests
{
    public ReportVersionServiceTests() => ReportFixtures.EnsurePdfFont();

    // ---------- AC-01, AC-02, AC-03 ----------

    [Fact]
    public async Task Issue_PdfAndExcel_WritesOneRecordAndOneContentEach_WithAllColumns_AndDownloadReturnsSameBytes()
    {
        await using var database = await Task026Database.CreateAsync();
        await using var db = database.Context();
        var (grr, grrRun) = await Task026Data.GrrWithRunAsync(db, "GRR-026");
        var (arr, arrRun) = await Task026Data.ArrWithRunAsync(db, "ARR-026");
        var service = Task026Data.Service(db);

        var issued = new List<(IssuedReport Report, string Kind, Guid Study, Guid Run, string Format)>();
        foreach (var (kind, study, run) in new[] { ("grr", grr, grrRun), ("arr", arr, arrRun) })
        foreach (var format in new[] { "pdf", "xlsx" })
        {
            var before = (await db.ReportRecords.CountAsync(), await db.ReportRecordContents.CountAsync());
            var report = await service.IssueAsync(kind, study, run, format, default);
            Assert.NotNull(report);
            Assert.Equal((before.Item1 + 1, before.Item2 + 1), (await db.ReportRecords.CountAsync(), await db.ReportRecordContents.CountAsync()));
            issued.Add((report, kind, study, run, format));
        }

        foreach (var (report, kind, study, run, format) in issued)
        {
            var record = await db.ReportRecords.AsNoTracking().SingleAsync(x => x.Id == report.Id);
            var content = await db.ReportRecordContents.AsNoTracking().SingleAsync(x => x.ReportRecordId == report.Id);
            var studyCode = kind == "grr" ? "GRR-026" : "ARR-026";
            var version = format == "pdf" ? 1 : 2;
            Assert.Equal(study, record.StudyId);
            Assert.Equal(version, record.ReportVersion);
            Assert.Equal($"{studyCode}-BC{version:000}", record.ReportCode);
            Assert.Equal(kind.ToUpperInvariant(), record.RunKind);
            Assert.Equal(run, record.RunId);
            Assert.Equal(kind == "grr"
                ? await db.GrrAnalysisRuns.Where(x => x.Id == run).Select(x => x.DatasetVersion).SingleAsync()
                : await db.ArrAnalysisRuns.Where(x => x.Id == run).Select(x => x.DatasetVersion).SingleAsync(), record.AnalysisResultVersion);
            Assert.False(record.RunWasHistorical);
            Assert.Equal(kind == "grr" ? MSA.Analyzer.Core.GRR.GrrResult.AlgorithmVersion : MSA.Analyzer.Core.ARR.AttributeResult.AlgorithmVersion,
                record.RunAlgorithmVersion);
            Assert.Equal(format, record.Format);
            Assert.Equal($"{studyCode}-BC{version:000}.{format}", record.FileName);
            Assert.Equal(Task026Data.Now.UtcDateTime, record.GeneratedAtUtc);
            Assert.Equal(AnalysisReport.LayoutVersion, record.LayoutVersion);
            Assert.Null(record.GeneratedByUserId);
            // AC-02: hash/kích thước người dùng nhận = giá trị lưu = byte trong ReportRecordContents.
            Assert.Equal(report.Content, content.Content);
            Assert.Equal(report.Content.LongLength, record.SizeBytes);
            Assert.Equal(ReportVersionService.Sha256Hex(report.Content), record.Sha256);
            Assert.Equal(record.Sha256, report.Sha256);
            Assert.Matches("^[0-9A-F]{64}$", record.Sha256);
            Assert.Equal(format == "pdf" ? "%PDF-" : "PK\u0003\u0004", System.Text.Encoding.Latin1.GetString(report.Content, 0, format == "pdf" ? 5 : 4));
            Assert.Equal(ReportVersionService.ContentTypeOf(format), report.ContentType);

            // AC-03: tải lại trả đúng byte, không tạo dòng mới.
            var counts = (await db.ReportRecords.CountAsync(), await db.ReportRecordContents.CountAsync());
            var file = await service.GetFileAsync(report.Id, default);
            Assert.NotNull(file);
            Assert.Equal(report.Content, file.Content);
            Assert.Equal(report.FileName, file.FileName);
            Assert.Equal(report.ContentType, file.ContentType);
            Assert.Equal(counts, (await db.ReportRecords.CountAsync(), await db.ReportRecordContents.CountAsync()));
        }
    }

    // ---------- AC-17 ----------

    [Theory]
    [InlineData("grr")]
    [InlineData("arr")]
    public async Task IssuedFile_HasThreeIdentityRows_AndOtherTablesMatchPreview(string kind)
    {
        await using var database = await Task026Database.CreateAsync();
        await using var db = database.Context();
        var (study, run) = kind == "grr" ? await Task026Data.GrrWithRunAsync(db, "AC17") : await Task026Data.ArrWithRunAsync(db, "AC17");
        var service = Task026Data.Service(db);
        var source = (await service.GetSourceAsync(kind, study, run, default))!;
        var preview = AnalysisReport.From(source, null);
        var issued = (await service.IssueAsync(kind, study, run, "xlsx", default))!;

        // Bản xem trước: một dòng "Mã báo cáo" = "Bản xem trước, chưa phát hành" ở đầu bảng.
        var previewTrace = preview.Tables[0];
        Assert.Equal("Thông tin lần phân tích", previewTrace.Title);
        Assert.Equal(["Mã báo cáo", AnalysisReport.PreviewNotice], previewTrace.Rows[0]);

        using var workbook = new XLWorkbook(new MemoryStream(issued.Content));
        Assert.Equal(preview.Tables.Select(t => t.Title), workbook.Worksheets.Select(s => s.Name));
        var trace = workbook.Worksheet("Thông tin lần phân tích");
        Assert.Equal("Mã báo cáo", trace.Cell(2, 1).GetString());
        Assert.Equal("AC17-BC001", trace.Cell(2, 2).GetString());
        Assert.Equal("Phiên bản báo cáo", trace.Cell(3, 1).GetString());
        Assert.Equal(1, trace.Cell(3, 2).GetDouble());
        Assert.Equal("Thời điểm xuất (UTC)", trace.Cell(4, 1).GetString());
        Assert.Equal("14/12/2026 08:30:15", trace.Cell(4, 2).GetString());
        // Phần còn lại của bảng định danh trùng bản xem trước (bỏ dòng "Bản xem trước").
        var rest = previewTrace.Rows.Skip(1).ToList();
        for (var i = 0; i < rest.Count; i++)
            Assert.Equal(AnalysisReport.Format(rest[i][1]), Text(trace.Cell(i + 5, 2)));
        Assert.Equal(rest.Count + 4, trace.LastRowUsed()!.RowNumber());

        // Các bảng thống kê: trùng từng ô với Excel của bản xem trước.
        using var baseline = new XLWorkbook(new MemoryStream(ReportExport.Excel(preview)));
        foreach (var table in preview.Tables.Skip(1))
        {
            var expected = baseline.Worksheet(table.Title);
            var actual = workbook.Worksheet(table.Title);
            Assert.Equal(expected.RangeUsed()!.RangeAddress.ToString(), actual.RangeUsed()!.RangeAddress.ToString());
            foreach (var cell in expected.CellsUsed())
            {
                var other = actual.Cell(cell.Address);
                Assert.Equal(cell.Value.ToString(), other.Value.ToString());
                Assert.Equal(cell.DataType, other.DataType);
                Assert.Equal(cell.Style.NumberFormat.Format, other.Style.NumberFormat.Format);
            }
        }

        // PDF: dòng mã báo cáo và thời điểm xuất có trong tệp; chân trang giữ tên MSA-... cũ (BUG-009).
        var pdf = (await service.IssueAsync(kind, study, run, "pdf", default))!;
        var pages = PdfLayoutInspector.Read(pdf.Content);
        var lines = pages.SelectMany(p => p.Lines).Select(l => l.Text.Replace(" ", "", StringComparison.Ordinal)).ToList();
        Assert.Contains(lines, l => l.Contains("AC17-BC002", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("14/12/202608:30:15", StringComparison.Ordinal));
        Assert.All(pages, p => Assert.Contains(preview.FileName, p.Footer!.Text.Replace(" ", "", StringComparison.Ordinal)));
    }

    private static string Text(IXLCell cell) => cell.DataType == XLDataType.Number
        ? cell.GetDouble().ToString(System.Globalization.CultureInfo.GetCultureInfo("vi-VN")) : cell.GetString();

    // ---------- AC-07 ----------

    [Fact]
    public async Task VersionNumbers_PerStudy_SharedByPdfAndExcel_CodeIsSnapshotAtExport()
    {
        await using var database = await Task026Database.CreateAsync();
        await using var db = database.Context();
        var (a, aRun) = await Task026Data.GrrWithRunAsync(db, "VER-A");
        var (b, bRun) = await Task026Data.ArrWithRunAsync(db, "VER-B");
        var service = Task026Data.Service(db, new DelegateRenderer());

        var codes = new List<string>();
        foreach (var format in new[] { "pdf", "xlsx", "pdf" }) codes.Add((await service.IssueAsync("grr", a, aRun, format, default))!.ReportCode);
        Assert.Equal(["VER-A-BC001", "VER-A-BC002", "VER-A-BC003"], codes);
        Assert.Equal("VER-B-BC001", (await service.IssueAsync("arr", b, bRun, "xlsx", default))!.ReportCode);

        // Sửa Mã Study sau đó: mã báo cáo cũ không đổi, bản mới dùng mã mới và tiếp tục số.
        await db.InWriteTransactionAsync(() => db.AnalysisStudies.Where(x => x.Id == a).ExecuteUpdateAsync(s => s.SetProperty(x => x.Code, "Đo A/01")));
        var renamed = (await service.IssueAsync("grr", a, aRun, "xlsx", default))!;
        Assert.Equal("Đo A/01-BC004", renamed.ReportCode);
        Assert.Equal("_o_A_01-BC004.xlsx", renamed.FileName);
        Assert.Equal(["VER-A-BC001", "VER-A-BC002", "VER-A-BC003", "Đo A/01-BC004"],
            await db.ReportRecords.Where(x => x.StudyId == a).OrderBy(x => x.ReportVersion).Select(x => x.ReportCode!).ToListAsync());
        Assert.Equal([1, 2, 3, 4], await db.ReportRecords.Where(x => x.StudyId == a).OrderBy(x => x.ReportVersion).Select(x => x.ReportVersion).ToListAsync());
    }

    [Fact]
    public async Task ReportCodeUsedByAnotherStudy_IsRejected_WithoutWriting()
    {
        await using var database = await Task026Database.CreateAsync();
        await using var db = database.Context();
        var (a, aRun) = await Task026Data.GrrWithRunAsync(db, "CODE-X");
        var (b, bRun) = await Task026Data.GrrWithRunAsync(db, "CODE-Y");
        var logger = new CapturingLogger<ReportVersionService>();
        var service = Task026Data.Service(db, new DelegateRenderer(), logger: logger);
        Assert.Equal("CODE-X-BC001", (await service.IssueAsync("grr", a, aRun, "pdf", default))!.ReportCode);
        // Study A đổi mã, Study B nhận lại mã cũ của A: mã báo cáo CODE-X-BC001 đã tồn tại.
        await db.InWriteTransactionAsync(() => db.AnalysisStudies.Where(x => x.Id == a).ExecuteUpdateAsync(s => s.SetProperty(x => x.Code, "CODE-Z")));
        await db.InWriteTransactionAsync(() => db.AnalysisStudies.Where(x => x.Id == b).ExecuteUpdateAsync(s => s.SetProperty(x => x.Code, "CODE-X")));
        var error = await Assert.ThrowsAsync<ReportIssueException>(() => service.IssueAsync("grr", b, bRun, "pdf", default));
        Assert.Equal(ReportIssueFailure.CodeConflict, error.Failure);
        Assert.Contains("CODE-X-BC001", error.Message);
        Assert.Equal(0, await db.ReportRecords.CountAsync(x => x.StudyId == b));
        Assert.Equal(1, await db.ReportRecordContents.CountAsync());
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning);
    }

    // ---------- AC-08 ----------

    [Fact]
    public async Task TenConcurrentExports_OnSameStudy_GetTenConsecutiveVersions()
    {
        await using var database = await Task026Database.CreateAsync();
        Guid study, run;
        await using (var db = database.Context()) (study, run) = await Task026Data.GrrWithRunAsync(db, "CONC");
        using var start = new ManualResetEventSlim(false);
        var tasks = Enumerable.Range(0, 10).Select(i => Task.Run(async () =>
        {
            await using var db = database.Context();
            var service = Task026Data.Service(db);
            start.Wait();
            return (await service.IssueAsync("grr", study, run, i % 2 == 0 ? "pdf" : "xlsx", default))!;
        })).ToArray();
        start.Set();
        var results = await Task.WhenAll(tasks);
        Assert.Equal(Enumerable.Range(1, 10), results.Select(x => x.ReportVersion).Order());
        Assert.Equal(10, results.Select(x => x.ReportCode).Distinct().Count());
        await using var check = database.Context();
        Assert.Equal(Enumerable.Range(1, 10), await check.ReportRecords.OrderBy(x => x.ReportVersion).Select(x => x.ReportVersion).ToListAsync());
        Assert.Equal(10, await check.ReportRecordContents.CountAsync());
        // Mỗi tệp đã lưu khớp hash và chứa đúng mã báo cáo của chính nó.
        foreach (var result in results)
        {
            var stored = await check.ReportRecordContents.Where(x => x.ReportRecordId == result.Id).Select(x => x.Content).SingleAsync();
            Assert.Equal(result.Sha256, ReportVersionService.Sha256Hex(stored));
        }
    }

    [Fact]
    public async Task VersionTakenWhileRendering_IsRetried_AndGivesUpAfterThreeAttempts()
    {
        await using var database = await Task026Database.CreateAsync();
        await using var db = database.Context();
        var (study, run) = await Task026Data.GrrWithRunAsync(db, "RETRY");

        // Một tiến trình khác ghi số kế tiếp trong lúc tệp đang được dựng (mô phỏng bằng chèn trực tiếp ngoài khóa của service).
        var competing = 0;
        async Task CompeteAsync()
        {
            await using var other = new SqliteConnection(database.ConnectionString);
            await other.OpenAsync();
            var next = await Task026Data.ScalarAsync(other, $"SELECT COALESCE(MAX(ReportVersion), 0) + 1 FROM ReportRecords WHERE StudyId = '{study.ToString().ToUpperInvariant()}'");
            await Task026Data.ExecuteAsync(other, "INSERT INTO ReportRecords (Id, StudyId, AnalysisResultVersion, ReportVersion, GeneratedAtUtc) " +
                $"VALUES ('{Guid.NewGuid().ToString().ToUpperInvariant()}', '{study.ToString().ToUpperInvariant()}', 1, {next}, '2026-12-14 00:00:00')");
            competing++;
        }

        var once = new DelegateRenderer((_, stamp, _) =>
        {
            if (competing == 0) CompeteAsync().GetAwaiter().GetResult();
            return System.Text.Encoding.UTF8.GetBytes(stamp.ReportCode);
        });
        var issued = (await Task026Data.Service(db, once).IssueAsync("grr", study, run, "pdf", default))!;
        Assert.Equal(2, once.Calls);
        Assert.Equal(2, issued.ReportVersion);
        Assert.Equal("RETRY-BC002", System.Text.Encoding.UTF8.GetString(issued.Content));

        var always = new DelegateRenderer((_, stamp, _) =>
        {
            CompeteAsync().GetAwaiter().GetResult();
            return System.Text.Encoding.UTF8.GetBytes(stamp.ReportCode);
        });
        var logger = new CapturingLogger<ReportVersionService>();
        var before = await db.ReportRecordContents.CountAsync();
        var error = await Assert.ThrowsAsync<ReportIssueException>(() => Task026Data.Service(db, always, logger: logger).IssueAsync("grr", study, run, "xlsx", default));
        Assert.Equal(ReportIssueFailure.Busy, error.Failure);
        Assert.Equal(ReportVersionService.BusyMessage, error.Message);
        Assert.Equal(ReportVersionService.MaxAttempts, always.Calls);
        Assert.Equal(before, await db.ReportRecordContents.CountAsync());
        Assert.Equal(0, await db.ReportRecords.CountAsync(x => x.Format == "xlsx"));
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("3 lần thử", StringComparison.Ordinal));
    }

    // ---------- AC-09, R5 ----------

    [Fact]
    public async Task Export_DoesNotChangeStudyTokenVersionOrRuns_FirstCurrentExportSetsReported_HistoricalDoesNot()
    {
        await using var database = await Task026Database.CreateAsync();
        await using var db = database.Context();
        var (study, oldRun) = await Task026Data.GrrWithRunAsync(db, "STATE");
        // Dữ liệu đổi và phân tích lại: oldRun thành lịch sử, newRun hiện hành.
        var newRun = await Task026Data.AnalyzeGrrAsync(db, study, 6.5m);
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        var studyBefore = await db.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == study);
        Assert.Equal(StudyStatus.Analyzed, studyBefore.Status);
        var runsBefore = await Task026Data.DumpAsync(connection, "GrrAnalysisRuns");
        var arrRunsBefore = await Task026Data.DumpAsync(connection, "ArrAnalysisRuns");
        var service = Task026Data.Service(db, new DelegateRenderer());

        var historical = (await service.IssueAsync("grr", study, oldRun, "pdf", default))!;
        Assert.True((await db.ReportRecords.SingleAsync(x => x.Id == historical.Id)).RunWasHistorical);
        Assert.Equal(StudyStatus.Analyzed, (await db.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == study)).Status);

        var current = (await service.IssueAsync("grr", study, newRun, "xlsx", default))!;
        Assert.False((await db.ReportRecords.SingleAsync(x => x.Id == current.Id)).RunWasHistorical);
        var studyAfter = await db.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == study);
        Assert.Equal(StudyStatus.Reported, studyAfter.Status);
        Assert.Equal(studyBefore.ConcurrencyToken, studyAfter.ConcurrencyToken);
        Assert.Equal(studyBefore.DatasetVersion, studyAfter.DatasetVersion);
        Assert.Equal(studyBefore.UpdatedAtUtc, studyAfter.UpdatedAtUtc);
        Assert.Equal(studyBefore.AnalysisOutdated, studyAfter.AnalysisOutdated);
        Assert.Equal(runsBefore, await Task026Data.DumpAsync(connection, "GrrAnalysisRuns"));
        Assert.Equal(arrRunsBefore, await Task026Data.DumpAsync(connection, "ArrAnalysisRuns"));
        // Run hiện hành vẫn hiện hành sau khi xuất.
        Assert.False((await new GrrWorksheetService(db).GetAnalysisAsync(study, newRun, default))!.IsHistorical);
        Assert.Equal(newRun, (await new GrrWorksheetService(db).GetAnalysisAsync(study, null, default))!.Id);

        // Xuất lần nữa: giữ Reported, không đổi token.
        await service.IssueAsync("grr", study, newRun, "pdf", default);
        var again = await db.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == study);
        Assert.Equal((StudyStatus.Reported, studyBefore.ConcurrencyToken, studyBefore.UpdatedAtUtc), (again.Status, again.ConcurrencyToken, again.UpdatedAtUtc));
    }

    [Fact]
    public async Task ArchivedStudy_CanExport_StatusUnchanged()
    {
        await using var database = await Task026Database.CreateAsync();
        await using var db = database.Context();
        var (study, run) = await Task026Data.ArrWithRunAsync(db, "ARCH");
        var token = (await db.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == study)).ConcurrencyToken;
        await new StudyService(db).ArchiveAsync(study, token);
        db.ChangeTracker.Clear();
        var archived = await db.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == study);
        var issued = await Task026Data.Service(db, new DelegateRenderer()).IssueAsync("arr", study, run, "pdf", default);
        Assert.NotNull(issued);
        var after = await db.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == study);
        Assert.Equal((archived.Status, archived.ConcurrencyToken, archived.UpdatedAtUtc), (after.Status, after.ConcurrencyToken, after.UpdatedAtUtc));
        var row = Assert.Single((await Task026Data.Service(db).SearchAsync(new(), default)).Items);
        Assert.True(row.StudyArchived);
    }

    // ---------- AC-06 ----------

    [Fact]
    public async Task Failures_WriteNothing()
    {
        await using var database = await Task026Database.CreateAsync();
        await using var db = database.Context();
        var (grr, grrRun) = await Task026Data.GrrWithRunAsync(db, "FAIL-G");
        var (arr, arrRun) = await Task026Data.ArrWithRunAsync(db, "FAIL-A");
        var missing = Guid.Parse("00000000-0000-0000-0000-000000000026");
        var service = Task026Data.Service(db, new DelegateRenderer());

        foreach (var (kind, study, run) in new[]
                 {
                     ("grr", missing, missing), ("arr", missing, missing), ("grr", grr, missing), ("grr", grr, arrRun),
                     ("arr", grr, grrRun), ("grr", arr, arrRun), ("xyz", grr, grrRun), ("GRR", grr, grrRun), ("arr", arr, grrRun)
                 })
            Assert.Null(await service.IssueAsync(kind, study, run, "pdf", default));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => service.IssueAsync("grr", grr, grrRun, "doc", default));

        // Vượt giới hạn kích thước: không phát hành, log Warning.
        var logger = new CapturingLogger<ReportVersionService>();
        var tooLarge = await Assert.ThrowsAsync<ReportIssueException>(() =>
            Task026Data.Service(db, new DelegateRenderer((_, _, _) => new byte[1001]), maxBytes: 1000, logger: logger).IssueAsync("grr", grr, grrRun, "pdf", default));
        Assert.Equal(ReportIssueFailure.TooLarge, tooLarge.Failure);
        Assert.Contains("vượt giới hạn", tooLarge.Message);
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("1001 byte", StringComparison.Ordinal));
        // Đúng giới hạn thì vẫn phát hành (giới hạn tính theo "lớn hơn").
        Assert.NotNull(await Task026Data.Service(db, new DelegateRenderer((_, _, _) => new byte[1000]), maxBytes: 1000).IssueAsync("arr", arr, arrRun, "pdf", default));
        Assert.Equal((1, 1), (await db.ReportRecords.CountAsync(), await db.ReportRecordContents.CountAsync()));

        // Lỗi dựng tệp: không có bản ghi, không có dòng con mồ côi.
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Task026Data.Service(db, new DelegateRenderer((_, _, _) => throw new InvalidOperationException("lỗi dựng"))).IssueAsync("grr", grr, grrRun, "xlsx", default));
        Assert.Equal((1, 1), (await db.ReportRecords.CountAsync(), await db.ReportRecordContents.CountAsync()));
        Assert.Equal(0, await db.ReportRecordContents.CountAsync(c => !db.ReportRecords.Any(r => r.Id == c.ReportRecordId)));
    }

    // ---------- AC-10 ----------

    [Fact]
    public async Task Triggers_RejectUpdateAndDelete_OnBothVersionTables()
    {
        await using var database = await Task026Database.CreateAsync();
        Guid id;
        await using (var db = database.Context())
        {
            var (study, run) = await Task026Data.GrrWithRunAsync(db, "TRIG");
            id = (await Task026Data.Service(db, new DelegateRenderer()).IssueAsync("grr", study, run, "pdf", default))!.Id;
        }
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        Assert.Equal(4, await Task026Data.ScalarAsync(connection,
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'trigger' AND name IN ('" + string.Join("','", ReportVersionTriggers.Names) + "')"));
        var records = await Task026Data.DumpAsync(connection, "ReportRecords");
        var contents = await Task026Data.DumpAsync(connection, "ReportRecordContents");
        var key = id.ToString().ToUpperInvariant();
        foreach (var sql in new[]
                 {
                     $"UPDATE ReportRecords SET Sha256 = '00' WHERE Id = '{key}'",
                     $"UPDATE ReportRecords SET GeneratedByUserId = 'admin'",
                     $"DELETE FROM ReportRecords WHERE Id = '{key}'",
                     "DELETE FROM ReportRecords",
                     $"UPDATE ReportRecordContents SET Content = X'00' WHERE ReportRecordId = '{key}'",
                     "DELETE FROM ReportRecordContents"
                 })
        {
            var error = await Assert.ThrowsAsync<SqliteException>(() => Task026Data.ExecuteAsync(connection, sql));
            Assert.Contains(ReportVersionTriggers.Message, error.Message);
        }
        Assert.Equal(records, await Task026Data.DumpAsync(connection, "ReportRecords"));
        Assert.Equal(contents, await Task026Data.DumpAsync(connection, "ReportRecordContents"));
    }

    // ---------- AC-16 ----------

    [Fact]
    public async Task TamperedStoredFile_IsNotReturned_AndLogsError()
    {
        await using var database = await Task026Database.CreateAsync();
        await using var db = database.Context();
        var (study, run) = await Task026Data.GrrWithRunAsync(db, "TAMPER");
        var issued = (await Task026Data.Service(db).IssueAsync("grr", study, run, "pdf", default))!;
        await using (var connection = new SqliteConnection(database.ConnectionString))
        {
            await connection.OpenAsync();
            // Trên bản sao: tạm gỡ trigger rồi sửa 1 byte của tệp đã lưu.
            await Task026Data.ExecuteAsync(connection, "DROP TRIGGER \"TR_ReportRecordContents_NoUpdate\"");
            Assert.Equal(1, await Task026Data.ExecuteAsync(connection,
                $"UPDATE ReportRecordContents SET Content = X'255044462D' WHERE ReportRecordId = '{issued.Id.ToString().ToUpperInvariant()}'"));
        }
        var logger = new CapturingLogger<ReportVersionService>();
        var error = await Assert.ThrowsAsync<ReportIntegrityException>(() => Task026Data.Service(db, logger: logger).GetFileAsync(issued.Id, default));
        Assert.Equal(issued.Id, error.ReportId);
        var entry = Assert.Single(logger.Entries, e => e.Level == LogLevel.Error);
        Assert.Contains(issued.Sha256, entry.Message);
        Assert.Contains("TAMPER-BC001", entry.Message);
    }

    // ---------- AC-18 (mức service) ----------

    [Fact]
    public async Task GetFile_MissingIdOrLegacyRow_ReturnsNull()
    {
        await using var database = await Task026Database.CreateAsync();
        await using var db = database.Context();
        var (study, _) = await Task026Data.GrrWithRunAsync(db, "LEGACY-ROW");
        var legacy = Guid.NewGuid();
        await db.ExecuteSqlRawInWriteTransactionAsync("INSERT INTO \"ReportRecords\" (\"Id\", \"StudyId\", \"AnalysisResultVersion\", \"ReportVersion\", \"GeneratedAtUtc\") VALUES ({0}, {1}, 1, 7, {2})",
            legacy, study, new DateTime(2026, 11, 20, 1, 2, 3, DateTimeKind.Utc));
        var service = Task026Data.Service(db);
        Assert.Null(await service.GetFileAsync(Guid.NewGuid(), default));
        Assert.Null(await service.GetFileAsync(legacy, default));
        var row = Assert.Single((await service.SearchAsync(new(), default)).Items);
        Assert.True(row.IsLegacy);
        Assert.False(row.HasContent);
        Assert.Equal("BC007 (dữ liệu cũ)", ReportVersionDisplay.Code(row));
        Assert.Equal("Không xác định", ReportVersionDisplay.Creator(row));
        Assert.Equal("Không rõ", ReportVersionDisplay.RunState(row));
        Assert.Null(ReportVersionDisplay.ResultsPage(row));
    }

    // ---------- AC-13, AC-14 (mức service) ----------

    [Fact]
    public async Task Search_FiltersPagesClampsAndOrdersNewestFirst_WithoutReadingContent()
    {
        await using var database = await Task026Database.CreateAsync();
        await using var db = database.Context();
        var (grr, grrRun) = await Task026Data.GrrWithRunAsync(db, "SEARCH-G");
        var (arr, arrRun) = await Task026Data.ArrWithRunAsync(db, "SEARCH-A");
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 1, 23, 0, 0, TimeSpan.Zero));
        var service = Task026Data.Service(db, new DelegateRenderer(), clock: clock);
        for (var i = 0; i < 25; i++)
        {
            var (kind, study, run) = i % 5 == 0 ? ("arr", arr, arrRun) : ("grr", grr, grrRun);
            await service.IssueAsync(kind, study, run, i % 2 == 0 ? "pdf" : "xlsx", default);
            clock.Now = clock.Now.AddHours(12);
        }

        database.CaptureSql = true;
        var page1 = await service.SearchAsync(new(), default);
        database.CaptureSql = false;
        Assert.Equal((25, 1, 2, 20), (page1.TotalCount, page1.Page, page1.TotalPages, page1.Items.Count));
        Assert.Equal(page1.Items.OrderByDescending(x => x.GeneratedAtUtc).Select(x => x.Id), page1.Items.Select(x => x.Id));
        Assert.Equal(new DateTime(2026, 12, 13, 23, 0, 0), page1.Items[0].GeneratedAtUtc);
        Assert.All(page1.Items, x => Assert.True(x.HasContent));
        Assert.All(page1.Items, x => Assert.Null(x.GeneratedByUserId));
        Assert.Contains(database.Sql, s => s.Contains("FROM \"ReportRecords\"", StringComparison.Ordinal));
        Assert.DoesNotContain(database.Sql, s => s.Contains("\"Content\"", StringComparison.Ordinal));

        Assert.Equal(5, (await service.SearchAsync(new(Page: 2), default)).Items.Count);
        foreach (var page in new[] { 0, -5, int.MinValue })
            Assert.Equal(1, (await service.SearchAsync(new(Page: page), default)).Page);
        foreach (var page in new[] { 3, 99, int.MaxValue })
        {
            var clamped = await service.SearchAsync(new(Page: page), default);
            Assert.Equal((2, 5), (clamped.Page, clamped.Items.Count));
        }

        Assert.Equal(5, (await service.SearchAsync(new(Type: StudyType.Arr), default)).TotalCount);
        Assert.Equal(20, (await service.SearchAsync(new(Type: StudyType.Grr), default)).TotalCount);
        Assert.Equal(13, (await service.SearchAsync(new(Format: "pdf"), default)).TotalCount);
        Assert.Equal(12, (await service.SearchAsync(new(Format: "xlsx"), default)).TotalCount);
        Assert.Equal(25, (await service.SearchAsync(new(Format: "doc"), default)).TotalCount);
        Assert.Equal(5, (await service.SearchAsync(new(Search: "SEARCH-A"), default)).TotalCount);
        Assert.Equal(5, (await service.SearchAsync(new(Search: "AR&R"), default)).TotalCount);
        Assert.Equal(0, (await service.SearchAsync(new(Search: "không-có"), default)).TotalCount);
        Assert.Equal(1, (await service.SearchAsync(new(Page: 7, Search: "không-có"), default)).Page);
        // Ngày UTC: 01/12 23:00 và 02/12 11:00, 23:00 → từ 02/12 đến 02/12 là 2 bản; ToDate tính trọn ngày.
        Assert.Equal(2, (await service.SearchAsync(new(FromDate: new(2026, 12, 2), ToDate: new(2026, 12, 2)), default)).TotalCount);
        Assert.Equal(1, (await service.SearchAsync(new(ToDate: new(2026, 12, 1)), default)).TotalCount);
        Assert.Equal(2, (await service.SearchAsync(new(FromDate: new(2026, 12, 13)), default)).TotalCount);
        Assert.Equal(25, (await service.SearchAsync(new(ToDate: DateOnly.MaxValue), default)).TotalCount);
        Assert.Equal(5, (await service.SearchAsync(new(StudyId: arr), default)).TotalCount);
        Assert.Equal(5, (await service.SearchAsync(new(RunId: arrRun), default)).TotalCount);
        Assert.Equal(0, (await service.SearchAsync(new(StudyId: grr, RunId: arrRun), default)).TotalCount);

        var recent = await service.RecentAsync(grr, null, 5, default);
        Assert.Equal(5, recent.Count);
        Assert.All(recent, x => Assert.Equal(grr, x.StudyId));
        Assert.Equal(recent.OrderByDescending(x => x.GeneratedAtUtc).Select(x => x.Id), recent.Select(x => x.Id));
        Assert.Equal(3, (await service.RecentAsync(arr, arrRun, 3, default)).Count);
    }

    [Fact]
    public void ReportStorageOptions_ReadsConfiguration()
    {
        static ReportStorageOptions Read(string? value) => MSA.Analyzer.Infrastructure.DependencyInjection.ServiceCollectionExtensions
            .ReadReportStorageOptions(Microsoft.Extensions.Configuration.MemoryConfigurationBuilderExtensions.AddInMemoryCollection(new Microsoft.Extensions.Configuration.ConfigurationBuilder(),
                new Dictionary<string, string?> { ["Reports:MaxStoredFileBytes"] = value }).Build());
        Assert.Equal(10L * 1024 * 1024, Read(null).MaxStoredFileBytes);
        Assert.Equal(2048, Read("2048").MaxStoredFileBytes);
        foreach (var invalid in new[] { "0", "-1", "abc", "1.5", "99999999999999999999" })
            Assert.Throws<InvalidOperationException>(() => Read(invalid));
    }

    [Theory]
    [InlineData("GRR-001", 3, "GRR-001-BC003", "GRR-001-BC003.pdf")]
    [InlineData("Đo lường 01", 12, "Đo lường 01-BC012", "_o_l__ng_01-BC012.pdf")]
    [InlineData("A_b-9", 1000, "A_b-9-BC1000", "A_b-9-BC1000.pdf")]
    public void ReportCodeAndFileName(string studyCode, int version, string code, string fileName)
    {
        Assert.Equal(code, ReportVersionService.BuildReportCode(studyCode, version));
        Assert.Equal(fileName, ReportVersionService.BuildFileName(code, "pdf"));
    }
}
