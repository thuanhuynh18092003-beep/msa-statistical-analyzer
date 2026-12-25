using System.Net;
using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Core.ARR;
using MSA.Analyzer.Core.Auditing;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Tests.Http;
using MSA.Analyzer.Tests.Reporting;
using MSA.Analyzer.Tests.Task026;
using MSA.Analyzer.Tests.Task031;
using MSA.Analyzer.Web.Reporting;

namespace MSA.Analyzer.Tests.Task039;

/// <summary>
/// TASK-039 mục 1, AC1-1..AC1-5 (T-B1..T-B8): trạng thái hiện hành/lịch sử theo token dữ liệu phân tích ở cả 4 nơi đọc
/// (<c>GetHistoryAsync</c>, <c>GetAnalysisAsync</c>, <c>ArrAnalysisService.GetAsync</c>, <c>ReportVersionService</c>).
/// </summary>
public sealed class HistoricalStatusTests
{
    private const string Changed = "Dữ liệu hoặc cấu hình đã thay đổi. Hãy tải lại bảng.";

    public enum DescriptionField { Code, Name, ModelCode, ProcessCode, ProcessName, Description }

    private static StudySaveRequest RequestFor(bool arr) => arr ? Task031Db.ArrRequest("T039-HS") : Task031Db.GrrRequest("T039-HS");

    private static void Apply(StudySaveRequest request, DescriptionField field)
    {
        switch (field)
        {
            case DescriptionField.Code: request.Code = "T039-HS-MOI"; break;
            case DescriptionField.Name: request.Name = "Tên nội bộ mới"; break;
            case DescriptionField.ModelCode: request.ModelCode = "MODEL-MOI"; break;
            case DescriptionField.ProcessCode: request.ProcessCode = "OP-MOI"; break;
            case DescriptionField.ProcessName: request.ProcessName = "Công đoạn mới"; break;
            case DescriptionField.Description: request.Description = "Mô tả mới"; break;
        }
    }

    /// <summary>Study có một run hiện hành. Trả Id, run, token và phiên bản.</summary>
    private static async Task<(Guid Id, Guid Run, Guid Token, int Version)> SeedWithRunAsync(Task031Db database, bool arr)
    {
        var (id, token, version) = arr ? await database.SeedArrAsync("T039-HS") : await database.SeedGrrAsync("T039-HS");
        await using var db = database.Context();
        var run = await AnalyzeAsync(db, arr, id, token, version);
        return (id, run, token, version);
    }

    private static Task<Guid> AnalyzeAsync(AnalyzerDbContext db, bool arr, Guid id, Guid token, int version) => arr
        ? new ArrAnalysisService(db, new ArrWorksheetService(db), new AttributeAgreementCalculator()).AnalyzeAsync(id, token, version, default)
        : new GrrWorksheetService(db).AnalyzeAsync(id, token, version, default);

    /// <summary>Trạng thái lịch sử của run ở mọi nơi đọc áp dụng cho loại Study (GR&amp;R: 3 nơi; AR&amp;R: 2 nơi).</summary>
    private static async Task<bool[]> HistoricalEverywhereAsync(Task031Db database, bool arr, Guid id, Guid run)
    {
        await using var db = database.Context();
        var reports = Task026Data.Service(db, new DelegateRenderer());
        var source = (await reports.GetSourceAsync(arr ? "arr" : "grr", id, run, default))!;
        if (arr)
        {
            var view = (await new ArrAnalysisService(db, new ArrWorksheetService(db), new AttributeAgreementCalculator()).GetAsync(id, run, default))!;
            return [view.IsHistorical, source.IsHistorical];
        }
        var grr = new GrrWorksheetService(db);
        var history = (await grr.GetHistoryAsync(id, 1, default))!.Entries.Single(x => x.RunId == run);
        return [(await grr.GetAnalysisAsync(id, run, default))!.IsHistorical, history.IsHistorical, source.IsHistorical];
    }

    public static TheoryData<bool, DescriptionField> DescriptionCases()
    {
        var data = new TheoryData<bool, DescriptionField>();
        foreach (var arr in new[] { false, true })
            foreach (var field in Enum.GetValues<DescriptionField>()) data.Add(arr, field);
        return data;
    }

    /// <summary>T-B1 (AC1-1) và T-B2 (AC1-2).</summary>
    [Theory]
    [MemberData(nameof(DescriptionCases))]
    public async Task DescriptionEdit_KeepsRunCurrent_AndReanalysisReusesRun(bool arr, DescriptionField field)
    {
        await using var database = await Task031Db.CreateAsync();
        var (id, run, token, version) = await SeedWithRunAsync(database, arr);
        var before = await database.StudyAsync(id);
        Assert.All(await HistoricalEverywhereAsync(database, arr, id, run), Assert.False);

        var request = RequestFor(arr);
        Apply(request, field);
        await using (var db = database.Context()) await new StudyService(db).UpdateAsync(id, request, token);

        var after = await database.StudyAsync(id);
        Assert.NotEqual(before.Token, after.Token);
        Assert.Equal((before.Version, before.Status, before.Outdated), (after.Version, after.Status, after.Outdated));
        Assert.Equal(StudyStatus.Analyzed, after.Status);
        Assert.All(await HistoricalEverywhereAsync(database, arr, id, run), Assert.False);

        // T-B2: phân tích lại với token mới → cùng RunId, không thêm run, đúng 1 sự kiện Analysis.ReuseRun.
        await using (var db = database.Context())
        {
            var reuses = await db.AuditEvents.CountAsync(x => x.StudyId == id && x.Action == AuditActions.AnalysisReuseRun);
            Assert.Equal(run, await AnalyzeAsync(db, arr, id, after.Token, version));
            Assert.Equal(reuses + 1, await db.AuditEvents.CountAsync(x => x.StudyId == id && x.Action == AuditActions.AnalysisReuseRun));
        }
        Assert.Equal(arr ? (0, 1) : (1, 0), await database.RunCountsAsync(id));
    }

    public enum ConfigurationField { Parts, Appraisers, Trials, Unit, Method, Lsl, Usl, Type }

    /// <summary>T-B3 (AC1-3): mỗi thuộc tính cấu hình (gồm MeasurementUnit — D2) và loại Study.</summary>
    [Theory]
    [InlineData(ConfigurationField.Parts)]
    [InlineData(ConfigurationField.Appraisers)]
    [InlineData(ConfigurationField.Trials)]
    [InlineData(ConfigurationField.Unit)]
    [InlineData(ConfigurationField.Method)]
    [InlineData(ConfigurationField.Lsl)]
    [InlineData(ConfigurationField.Usl)]
    [InlineData(ConfigurationField.Type)]
    public async Task ConfigurationEdit_MakesRunHistorical_AndRecomputesStatus(ConfigurationField field)
    {
        await using var database = await Task031Db.CreateAsync();
        var (id, run, token, _) = await SeedWithRunAsync(database, arr: false);
        var request = Task031Db.GrrRequest("T039-HS");
        switch (field)
        {
            case ConfigurationField.Parts: request.NumberOfParts = 3; break;
            case ConfigurationField.Appraisers: request.NumberOfAppraisers = 3; break;
            case ConfigurationField.Trials: request.NumberOfTrials = 3; break;
            case ConfigurationField.Unit: request.MeasurementUnit = "µm"; break;
            case ConfigurationField.Method: request.AnalysisMethod = AnalysisMethodCatalog.BalancedCrossedAnova; break;
            case ConfigurationField.Lsl: request.LowerSpecificationLimit = 1; break;
            case ConfigurationField.Usl: request.UpperSpecificationLimit = 20; break;
            case ConfigurationField.Type:
                request.Type = StudyType.Arr;
                request.AnalysisMethod = AnalysisMethodCatalog.AttributeAgreement;
                request.LowerSpecificationLimit = request.UpperSpecificationLimit = null;
                break;
        }
        await using (var db = database.Context())
        {
            await new StudyService(db).UpdateAsync(id, request, token);
            var edit = await db.AuditEvents.AsNoTracking().Where(x => x.StudyId == id && x.Action == AuditActions.StudyEdit).SingleAsync();
            Assert.Contains("\"analysisInputsChanged\":true", edit.Details);
        }
        var after = await database.StudyAsync(id);
        await using (var db = database.Context())
        {
            var grr = new GrrWorksheetService(db);
            Assert.True((await grr.GetAnalysisAsync(id, run, default))!.IsHistorical);
            if (field != ConfigurationField.Type) Assert.True((await grr.GetHistoryAsync(id, 1, default))!.Entries.Single().IsHistorical);
        }
        // BUG-011 (1): Status theo dữ liệu đã lưu và cấu hình mới; AnalysisOutdated = có run cùng loại (đổi loại: chưa có run AR&R).
        var ready = field is ConfigurationField.Unit or ConfigurationField.Method or ConfigurationField.Lsl or ConfigurationField.Usl;
        Assert.Equal(ready ? StudyStatus.DataReady : StudyStatus.Draft, after.Status);
        Assert.Equal(field != ConfigurationField.Type, after.Outdated);
    }

    [Fact]
    public async Task ConfigurationEdit_Arr_MakesRunHistorical()
    {
        await using var database = await Task031Db.CreateAsync();
        var (id, run, token, _) = await SeedWithRunAsync(database, arr: true);
        var request = Task031Db.ArrRequest("T039-HS");
        request.NumberOfTrials = 3;
        await using (var db = database.Context()) await new StudyService(db).UpdateAsync(id, request, token);
        Assert.All(await HistoricalEverywhereAsync(database, true, id, run), Assert.True);
        var after = await database.StudyAsync(id);
        Assert.Equal((StudyStatus.Draft, true), (after.Status, after.Outdated));
    }

    public enum DataWrite { GrrSave, GrrImport, ArrSave, ArrImport }

    /// <summary>T-B4 (AC1-4): lưu/nhập có ô đổi → lịch sử; không ô nào đổi → giữ hiện hành, token không đổi.</summary>
    [Theory]
    [InlineData(DataWrite.GrrSave, true)]
    [InlineData(DataWrite.GrrSave, false)]
    [InlineData(DataWrite.GrrImport, true)]
    [InlineData(DataWrite.GrrImport, false)]
    [InlineData(DataWrite.ArrSave, true)]
    [InlineData(DataWrite.ArrSave, false)]
    [InlineData(DataWrite.ArrImport, true)]
    [InlineData(DataWrite.ArrImport, false)]
    public async Task DataWrite_MakesRunHistorical_OnlyWhenACellChanges(DataWrite write, bool change)
    {
        var arr = write is DataWrite.ArrSave or DataWrite.ArrImport;
        await using var database = await Task031Db.CreateAsync();
        var (id, run, token, _) = await SeedWithRunAsync(database, arr);
        await using (var db = database.Context())
        {
            var grr = new GrrWorksheetService(db);
            var worksheet = new ArrWorksheetService(db);
            switch (write)
            {
                case DataWrite.GrrSave or DataWrite.GrrImport:
                {
                    var rows = (await grr.LoadAsync(id)).Rows;
                    if (change) rows[2] = rows[2] with { Measurement = 7.0m };
                    if (write == DataWrite.GrrSave) await grr.SaveAsync(id, token, rows);
                    else await grr.ImportAsync(id, token, rows, "xlsx", rows.Count, overwrite: true);
                    break;
                }
                case DataWrite.ArrSave:
                    await worksheet.SaveAsync(id, 1, token, change ? Task031Db.ArrFields(4, (p, a, t) => a == 2) : Task031Db.ArrFields(4), default);
                    break;
                case DataWrite.ArrImport:
                    await worksheet.ImportAsync(id, token, new ArrFileData([new ArrFileRow(2, new ArrFileKey(1, 1, 1), !change)], []),
                        overwrite: true, default);
                    break;
            }
        }
        var after = await database.StudyAsync(id);
        Assert.Equal(change, after.Token != token);
        Assert.All(await HistoricalEverywhereAsync(database, arr, id, run), historical => Assert.Equal(change, historical));
    }

    /// <summary>T-B5 (AC1-5, D3): lưu trữ → run vẫn hiện hành; phân tích bị từ chối "Nghiên cứu đã lưu trữ."; không có run mới.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Archive_KeepsRunCurrent_AndAnalysisIsRefused(bool arr)
    {
        await using var database = await Task031Db.CreateAsync();
        var (id, run, token, version) = await SeedWithRunAsync(database, arr);
        await using (var db = database.Context()) await new StudyService(db).ArchiveAsync(id, token);
        var after = await database.StudyAsync(id);
        Assert.True(after.Archived);
        Assert.NotEqual(token, after.Token);
        Assert.All(await HistoricalEverywhereAsync(database, arr, id, run), Assert.False);
        await using (var db = database.Context())
        {
            var error = await Assert.ThrowsAsync<StudyOperationException>(() => AnalyzeAsync(db, arr, id, after.Token, version));
            Assert.Equal("Nghiên cứu đã lưu trữ.", error.Message);
        }
        Assert.Equal(arr ? (0, 1) : (1, 0), await database.RunCountsAsync(id));
    }

    /// <summary>T-B6: phát hành sau khi chỉ sửa mô tả: <c>RunWasHistorical = false</c>, <c>Status = Reported</c>; PDF in "Kết quả hiện hành".</summary>
    [Fact]
    public async Task ReportIssue_AfterDescriptionEdit_IsCurrent()
    {
        ReportFixtures.EnsurePdfFont();
        await using var database = await Task031Db.CreateAsync();
        var (id, run, token, _) = await SeedWithRunAsync(database, arr: false);
        var request = Task031Db.GrrRequest("T039-HS");
        request.Description = "Chỉ sửa mô tả";
        await using (var db = database.Context()) await new StudyService(db).UpdateAsync(id, request, token);
        IssuedReport issued;
        await using (var db = database.Context())
            issued = (await Task026Data.Service(db, new ReportDocumentRenderer()).IssueAsync("grr", id, run, "pdf", default))!;
        await using (var db = database.Context())
        {
            var record = await db.ReportRecords.AsNoTracking().SingleAsync(x => x.Id == issued.Id);
            Assert.False(record.RunWasHistorical);
        }
        Assert.Equal(StudyStatus.Reported, (await database.StudyAsync(id)).Status);
        Assert.NotEmpty(PdfLayoutInspector.Read(issued.Content));
        // Bộ đọc PDF của test không giải mã glyph tiếng Việt (xem TimestampFormatTests); nhãn trạng thái kiểm trên cùng mô hình báo cáo
        // (AnalysisReport dựng cả PDF và XLSX) và trên tệp XLSX phát hành cùng run.
        IssuedReport xlsx;
        await using (var db = database.Context())
        {
            var service = Task026Data.Service(db, new ReportDocumentRenderer());
            var source = (await service.GetSourceAsync("grr", id, run, default))!;
            Assert.False(source.IsHistorical);
            Assert.False(AnalysisReport.From(source, null).IsHistorical);
            xlsx = (await service.IssueAsync("grr", id, run, "xlsx", default))!;
        }
        using var workbook = new ClosedXML.Excel.XLWorkbook(new MemoryStream(xlsx.Content));
        var cells = workbook.Worksheets.SelectMany(s => s.CellsUsed()).Select(c => c.GetString()).ToList();
        Assert.Contains("Kết quả hiện hành", cells);
        Assert.DoesNotContain("Kết quả lịch sử", cells);
    }

    /// <summary>T-B7: sửa mô tả chen giữa pha 1 và pha 3 → từ chối với <c>ChangedMessage</c>, không có run, không có ReuseRun (W1 giữ nguyên).</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentDescriptionEdit_BetweenPhase1And3_IsRejected(bool arr)
    {
        await using var database = await Task031Db.CreateAsync();
        var (id, token, version) = arr ? await database.SeedArrAsync("T039-HS") : await database.SeedGrrAsync("T039-HS");
        var hook = new BeforeWriteTransaction(async () =>
        {
            await using var other = database.Context();
            var request = RequestFor(arr);
            request.Description = "Người khác sửa mô tả";
            await new StudyService(other).UpdateAsync(id, request, token);
        });
        await using (var db = database.Context(hook))
        {
            var error = await Assert.ThrowsAsync<StudyOperationException>(() => AnalyzeAsync(db, arr, id, token, version));
            Assert.Equal(Changed, error.Message);
        }
        Assert.Equal(1, hook.Count);
        Assert.Equal((0, 0), await database.RunCountsAsync(id));
        await using var verify = database.Context();
        Assert.Equal(0, await verify.AuditEvents.CountAsync(x => x.StudyId == id &&
            (x.Action == AuditActions.AnalysisRun || x.Action == AuditActions.AnalysisReuseRun)));
    }

    /// <summary>T-B8: hai phân tích đồng thời cùng snapshot sau khi sửa mô tả → đúng 1 run, SnapshotToken = token phân tích hiệu lực.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TwoAnalyses_AfterDescriptionEdit_OneRun(bool arr)
    {
        await using var database = await Task031Db.CreateAsync(timeoutSeconds: 10);
        var (id, token, version) = arr ? await database.SeedArrAsync("T039-HS") : await database.SeedGrrAsync("T039-HS");
        var request = RequestFor(arr);
        request.Description = "Sửa mô tả trước khi phân tích";
        await using (var db = database.Context()) await new StudyService(db).UpdateAsync(id, request, token);
        var current = await database.StudyAsync(id);
        var barrier = new Barrier(2);
        BeforeWriteTransaction Hook() => new(() => Task.Run(() => Assert.True(barrier.SignalAndWait(TimeSpan.FromSeconds(10)))));
        await using var a = database.Context(Hook());
        await using var b = database.Context(Hook());
        var results = await Task.WhenAll(
            Task.Run(() => AnalyzeAsync(a, arr, id, current.Token, version)),
            Task.Run(() => AnalyzeAsync(b, arr, id, current.Token, version)));
        Assert.Equal(results[0], results[1]);
        Assert.Equal(arr ? (0, 1) : (1, 0), await database.RunCountsAsync(id));
        var tokens = await Task039Data.TokensAsync(database, id);
        await using var verify = database.Context();
        var snapshot = arr ? await verify.ArrAnalysisRuns.Where(x => x.Id == results[0]).Select(x => x.SnapshotToken).SingleAsync()
            : await verify.GrrAnalysisRuns.Where(x => x.Id == results[0]).Select(x => x.SnapshotToken).SingleAsync();
        Assert.Equal(tokens.Effective, snapshot);
        Assert.NotEqual(tokens.Concurrency, snapshot);
        Assert.All(await HistoricalEverywhereAsync(database, arr, id, results[0]), Assert.False);
    }
}

/// <summary>
/// T-B1..T-B5 qua HTTP (tiến trình web thật, CSDL cô lập của fixture): có/không có "Kết quả lịch sử" trên <c>/GRR/Results</c>,
/// <c>/ARR/Results</c>, <c>/Reports/Preview</c>; cột "Hiện hành"/"Lịch sử" trên <c>/GRR/History</c>.
/// </summary>
[Collection(Task026Collection.Name)]
public sealed class HistoricalStatusHttpTests(WebAppFixture fixture)
{
    private const string HistoricalBanner = "Kết quả lịch sử";
    private WebAppProcess App => fixture.App;

    private static async Task<string> GetAsync(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }

    private static async Task AssertPagesAsync(HttpClient client, Guid grr, Guid grrRun, Guid arr, Guid arrRun, bool grrHistorical, bool arrHistorical)
    {
        Assert.Equal(grrHistorical, (await GetAsync(client, $"/GRR/{grr}/Results/{grrRun}")).Contains(HistoricalBanner, StringComparison.Ordinal));
        Assert.Equal(grrHistorical, (await GetAsync(client, $"/Reports/grr/{grr}/{grrRun}")).Contains(HistoricalBanner, StringComparison.Ordinal));
        var history = await GetAsync(client, $"/GRR/{grr}/History");
        Assert.Equal(grrHistorical, history.Contains("<td>Lịch sử</td>", StringComparison.Ordinal));
        Assert.Equal(!grrHistorical, history.Contains("<td>Hiện hành</td>", StringComparison.Ordinal));
        Assert.Equal(arrHistorical, (await GetAsync(client, $"/ARR/{arr}/Results/{arrRun}")).Contains(HistoricalBanner, StringComparison.Ordinal));
        Assert.Equal(arrHistorical, (await GetAsync(client, $"/Reports/arr/{arr}/{arrRun}")).Contains(HistoricalBanner, StringComparison.Ordinal));
    }

    private static async Task<StudyDetails> DetailsAsync(AnalyzerDbContext db, Guid id)
    {
        db.ChangeTracker.Clear();
        return (await new StudyService(db).GetAsync(id))!;
    }

    private static StudySaveRequest Request(StudyDetails s) => new()
    {
        Code = s.Code, Name = s.Name, Type = s.Type, Description = s.Description, ModelCode = s.ModelCode ?? "", ProcessCode = s.ProcessCode ?? "",
        ProcessName = s.ProcessName ?? "", NumberOfParts = s.NumberOfParts, NumberOfAppraisers = s.NumberOfAppraisers, NumberOfTrials = s.NumberOfTrials,
        MeasurementUnit = s.MeasurementUnit, AnalysisMethod = s.AnalysisMethod, LowerSpecificationLimit = s.LowerSpecificationLimit,
        UpperSpecificationLimit = s.UpperSpecificationLimit
    };

    [Fact]
    public async Task Pages_ShowCurrent_AfterDescriptionEditAndArchive_AndHistorical_AfterUnitOrDataChange()
    {
        Guid grr, grrRun, arr, arrRun;
        await using (var db = App.CreateDbContext())
        {
            (grr, grrRun) = await Task026Data.GrrWithRunAsync(db, "T039-HTTP-G");
            (arr, arrRun) = await Task026Data.ArrWithRunAsync(db, "T039-HTTP-A");
        }
        using var client = App.CreateClient();
        await AssertPagesAsync(client, grr, grrRun, arr, arrRun, false, false);

        // T-B1: chỉ sửa mô tả (GR&R và AR&R) → vẫn hiện hành.
        await using (var db = App.CreateDbContext())
        {
            foreach (var id in new[] { grr, arr })
            {
                var s = await DetailsAsync(db, id);
                var request = Request(s);
                request.Description = "Mô tả sửa qua dịch vụ (TASK-039)";
                await new StudyService(db).UpdateAsync(id, request, s.ConcurrencyToken);
            }
        }
        await AssertPagesAsync(client, grr, grrRun, arr, arrRun, false, false);

        // T-B5: lưu trữ AR&R → vẫn hiện hành.
        await using (var db = App.CreateDbContext())
            await new StudyService(db).ArchiveAsync(arr, (await DetailsAsync(db, arr)).ConcurrencyToken);
        await AssertPagesAsync(client, grr, grrRun, arr, arrRun, false, false);

        // T-B3 (D2): đổi đơn vị GR&R → lịch sử.
        await using (var db = App.CreateDbContext())
        {
            var s = await DetailsAsync(db, grr);
            var request = Request(s);
            request.MeasurementUnit = "µm";
            await new StudyService(db).UpdateAsync(grr, request, s.ConcurrencyToken);
        }
        await AssertPagesAsync(client, grr, grrRun, arr, arrRun, true, false);
    }

    [Fact]
    public async Task ArrPages_ShowHistorical_AfterDataChange()
    {
        Guid grr, grrRun, arr, arrRun;
        await using (var db = App.CreateDbContext())
        {
            (grr, grrRun) = await Task026Data.GrrWithRunAsync(db, "T039-HTTP-G2");
            (arr, arrRun) = await Task026Data.ArrWithRunAsync(db, "T039-HTTP-A2");
            var study = await DetailsAsync(db, arr);
            await new ArrWorksheetService(db).SaveAsync(arr, 1, study.ConcurrencyToken, new Dictionary<string, string[]>
            {
                ["reference.1"] = ["OK"], ["reference.2"] = ["NG"], ["assessment.1.1.1"] = ["NG"],
                ["assessment.1.2.1"] = ["OK"], ["assessment.2.1.1"] = ["NG"], ["assessment.2.2.1"] = ["NG"]
            }, default);
        }
        using var client = App.CreateClient();
        await AssertPagesAsync(client, grr, grrRun, arr, arrRun, false, true);
    }
}
