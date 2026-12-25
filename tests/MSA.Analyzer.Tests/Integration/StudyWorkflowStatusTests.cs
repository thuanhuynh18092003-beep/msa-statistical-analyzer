using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Core.ARR;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Services;

namespace MSA.Analyzer.Tests.Integration;

/// <summary>BUG-011 (DEV-FIX-027A): trạng thái quy trình và cờ AnalysisOutdated.</summary>
public sealed class StudyWorkflowStatusTests : IAsyncLifetime
{
    private readonly SqliteConnection connection = new("Data Source=:memory:;Foreign Keys=True");
    private AnalyzerDbContext db = null!;

    public async ValueTask InitializeAsync()
    {
        await connection.OpenAsync();
        db = new AnalyzerDbContext(new DbContextOptionsBuilder<AnalyzerDbContext>().UseSqlite(connection).Options);
        await db.Database.MigrateAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await db.DisposeAsync();
        await connection.DisposeAsync();
    }

    private static StudySaveRequest GrrRequest() => new()
    {
        ModelCode = "WF", ProcessCode = "GRR", ProcessName = "Trạng thái GR&R", Type = StudyType.Grr,
        NumberOfParts = 2, NumberOfAppraisers = 2, NumberOfTrials = 2, MeasurementUnit = "mm",
        AnalysisMethod = AnalysisMethodCatalog.BalancedCrossedAnova, LowerSpecificationLimit = 0, UpperSpecificationLimit = 16
    };

    private async Task<StudyDetails> Details(Guid id) => (await new StudyService(db).GetAsync(id))!;

    [Fact]
    public async Task Grr_StatusFollowsDataReadinessAnalysisAndLaterChanges()
    {
        var studies = new StudyService(db);
        var service = new GrrWorksheetService(db);
        var request = GrrRequest();
        var id = await studies.CreateAsync(request);
        Assert.Equal((StudyStatus.Draft, false), ((await Details(id)).Status, (await Details(id)).AnalysisOutdated));

        var (study, rows) = await service.LoadAsync(id);
        decimal[] values = [6.25m, 8.25m, 7.75m, 9.75m, 9.75m, 11.75m, 12.25m, 14.25m];
        var partial = rows.Select((row, i) => row with { Measurement = i < 7 ? values[i] : null }).ToList();
        var token = await service.SaveAsync(id, study.ConcurrencyToken, partial);
        var details = await Details(id);
        Assert.Equal(StudyStatus.Draft, details.Status);
        Assert.False(details.AnalysisOutdated); // chưa có kết quả nào để lỗi thời

        var full = rows.Select((row, i) => row with { Measurement = values[i] }).ToList();
        token = await service.SaveAsync(id, token, full);
        details = await Details(id);
        Assert.Equal(StudyStatus.DataReady, details.Status);
        Assert.False(details.AnalysisOutdated);

        var runId = await service.AnalyzeAsync(id, details.ConcurrencyToken, details.DatasetVersion, default);
        var analyzed = await Details(id);
        Assert.Equal(StudyStatus.Analyzed, analyzed.Status);
        Assert.False(analyzed.AnalysisOutdated);
        Assert.Equal(details.ConcurrencyToken, analyzed.ConcurrencyToken);
        Assert.Equal(details.DatasetVersion, analyzed.DatasetVersion);
        Assert.Equal(details.UpdatedAtUtc, analyzed.UpdatedAtUtc);
        var view = (await service.GetAnalysisAsync(id, runId, default))!;
        Assert.False(view.IsHistorical);
        var payload = await db.GrrAnalysisRuns.AsNoTracking().Where(x => x.Id == runId).Select(x => x.Payload).SingleAsync();

        var dashboard = await new DashboardService(db).GetSnapshotAsync();
        Assert.Equal(1, dashboard.AnalyzedStudies);
        Assert.Equal(1, (await studies.SearchAsync(new StudyQuery(Status: StudyStatus.Analyzed))).TotalCount);

        // Sửa Worksheet sau phân tích: kết quả cũ lỗi thời, dữ liệu vẫn đủ nên "Sẵn sàng dữ liệu".
        full[0] = full[0] with { Measurement = 6.24m };
        await service.SaveAsync(id, analyzed.ConcurrencyToken, full);
        var edited = await Details(id);
        Assert.Equal(StudyStatus.DataReady, edited.Status);
        Assert.True(edited.AnalysisOutdated);
        Assert.True((await service.GetAnalysisAsync(id, runId, default))!.IsHistorical);
        Assert.Equal(payload, await db.GrrAnalysisRuns.AsNoTracking().Where(x => x.Id == runId).Select(x => x.Payload).SingleAsync());
        Assert.Equal(0, (await new DashboardService(db).GetSnapshotAsync()).AnalyzedStudies);

        var rerun = await service.AnalyzeAsync(id, edited.ConcurrencyToken, edited.DatasetVersion, default);
        Assert.NotEqual(runId, rerun);
        Assert.Equal((StudyStatus.Analyzed, false), ((await Details(id)).Status, (await Details(id)).AnalysisOutdated));

        // Sửa thông tin không ảnh hưởng phân tích: giữ nguyên trạng thái.
        var current = await Details(id);
        request.Description = "Chỉ đổi mô tả";
        await studies.UpdateAsync(id, request, current.ConcurrencyToken);
        current = await Details(id);
        Assert.Equal((StudyStatus.Analyzed, false), (current.Status, current.AnalysisOutdated));

        // Sửa cấu hình phân tích (USL): lỗi thời, dữ liệu vẫn đủ.
        request.UpperSpecificationLimit = 20;
        await studies.UpdateAsync(id, request, current.ConcurrencyToken);
        current = await Details(id);
        Assert.Equal((StudyStatus.DataReady, true), (current.Status, current.AnalysisOutdated));

        // Tăng số chi tiết: dữ liệu thiếu nên về "Bản nháp", vẫn lỗi thời.
        request.NumberOfParts = 3;
        await studies.UpdateAsync(id, request, current.ConcurrencyToken);
        current = await Details(id);
        Assert.Equal((StudyStatus.Draft, true), (current.Status, current.AnalysisOutdated));
        Assert.Equal(2, await db.GrrAnalysisRuns.CountAsync(x => x.StudyId == id));
    }

    [Fact]
    public async Task Grr_ReusingExistingRunForCurrentData_ClearsLegacyOutdatedFlagWithoutNewRun()
    {
        var id = await new StudyService(db).CreateAsync(GrrRequest());
        var service = new GrrWorksheetService(db);
        var (study, rows) = await service.LoadAsync(id);
        decimal[] values = [6.25m, 8.25m, 7.75m, 9.75m, 9.75m, 11.75m, 12.25m, 14.25m];
        await service.SaveAsync(id, study.ConcurrencyToken, rows.Select((row, i) => row with { Measurement = values[i] }).ToList());
        var ready = await Details(id);
        var runId = await service.AnalyzeAsync(id, ready.ConcurrencyToken, ready.DatasetVersion, default);

        // Mô phỏng dữ liệu cũ: phiên bản trước luôn để Draft + AnalysisOutdated = 1.
        await db.ExecuteSqlInterpolatedInWriteTransactionAsync($"UPDATE AnalysisStudies SET Status = 'Draft', AnalysisOutdated = 1 WHERE Id = {id}");
        db.ChangeTracker.Clear();
        Assert.Equal(runId, await service.AnalyzeAsync(id, ready.ConcurrencyToken, ready.DatasetVersion, default));
        var details = await Details(id);
        Assert.Equal((StudyStatus.Analyzed, false), (details.Status, details.AnalysisOutdated));
        Assert.Equal(ready.ConcurrencyToken, details.ConcurrencyToken);
        Assert.Equal(1, await db.GrrAnalysisRuns.CountAsync(x => x.StudyId == id));
    }

    /// <summary>
    /// DEV-FIX-027B (mutant M02 của QC-RETEST-027A): phân tích thành công giữ trạng thái <c>Reported</c> (quy tắc PO 2),
    /// ở cả nhánh tạo run mới và nhánh dùng lại run cùng snapshot. Chưa có chức năng nào đặt <c>Reported</c>, nên giả lập bằng SQL.
    /// </summary>
    [Fact]
    public async Task Grr_Analysis_KeepsReportedStatus_ForNewAndReusedRun()
    {
        var id = await new StudyService(db).CreateAsync(GrrRequest());
        var service = new GrrWorksheetService(db);
        var (study, rows) = await service.LoadAsync(id);
        decimal[] values = [6.25m, 8.25m, 7.75m, 9.75m, 9.75m, 11.75m, 12.25m, 14.25m];
        await service.SaveAsync(id, study.ConcurrencyToken, rows.Select((row, i) => row with { Measurement = values[i] }).ToList());
        var ready = await Details(id);
        Assert.Equal(StudyStatus.DataReady, ready.Status);

        await db.ExecuteSqlInterpolatedInWriteTransactionAsync($"UPDATE AnalysisStudies SET Status = 'Reported', AnalysisOutdated = 1 WHERE Id = {id}");
        db.ChangeTracker.Clear();
        var runId = await service.AnalyzeAsync(id, ready.ConcurrencyToken, ready.DatasetVersion, default);
        var analyzed = await Details(id);
        Assert.Equal((StudyStatus.Reported, false), (analyzed.Status, analyzed.AnalysisOutdated));
        Assert.Equal(1, await db.GrrAnalysisRuns.CountAsync(x => x.StudyId == id));

        await db.ExecuteSqlInterpolatedInWriteTransactionAsync($"UPDATE AnalysisStudies SET AnalysisOutdated = 1 WHERE Id = {id}");
        db.ChangeTracker.Clear();
        Assert.Equal(runId, await service.AnalyzeAsync(id, ready.ConcurrencyToken, ready.DatasetVersion, default));
        var reused = await Details(id);
        Assert.Equal((StudyStatus.Reported, false), (reused.Status, reused.AnalysisOutdated));
        Assert.Equal(1, await db.GrrAnalysisRuns.CountAsync(x => x.StudyId == id));
    }

    [Fact]
    public async Task Arr_Analysis_KeepsReportedStatus()
    {
        var id = await new StudyService(db).CreateAsync(new StudySaveRequest
        {
            Type = StudyType.Arr, ModelCode = "WF", ProcessCode = "ARR-R", ProcessName = "Giữ Reported AR&R",
            AnalysisMethod = AnalysisMethodCatalog.AttributeAgreement, NumberOfParts = 2, NumberOfAppraisers = 2, NumberOfTrials = 1
        });
        var worksheet = new ArrWorksheetService(db);
        var initial = (await worksheet.LoadAsync(id, 1, default)).Study;
        await worksheet.SaveAsync(id, 1, initial.ConcurrencyToken, new Dictionary<string, string[]>
        {
            ["reference.1"] = ["OK"], ["reference.2"] = ["NG"], ["assessment.1.1.1"] = ["OK"],
            ["assessment.1.2.1"] = ["OK"], ["assessment.2.1.1"] = ["NG"], ["assessment.2.2.1"] = ["NG"]
        }, default);
        var ready = await Details(id);
        Assert.Equal(StudyStatus.DataReady, ready.Status);
        await db.ExecuteSqlInterpolatedInWriteTransactionAsync($"UPDATE AnalysisStudies SET Status = 'Reported', AnalysisOutdated = 1 WHERE Id = {id}");
        db.ChangeTracker.Clear();
        await new ArrAnalysisService(db, worksheet, new AttributeAgreementCalculator())
            .AnalyzeAsync(id, ready.ConcurrencyToken, ready.DatasetVersion, default);
        var analyzed = await Details(id);
        Assert.Equal((StudyStatus.Reported, false), (analyzed.Status, analyzed.AnalysisOutdated));
    }

    [Fact]
    public async Task Grr_FailedAnalysis_DoesNotChangeStatus()
    {
        var id = await new StudyService(db).CreateAsync(GrrRequest());
        var service = new GrrWorksheetService(db);
        var before = await Details(id);
        await Assert.ThrowsAsync<StudyOperationException>(() => service.AnalyzeAsync(id, before.ConcurrencyToken, before.DatasetVersion, default));
        db.ChangeTracker.Clear();
        Assert.Equal(before, await Details(id));
    }

    [Fact]
    public async Task Arr_StatusFollowsSaveImportAndAnalysis()
    {
        var studies = new StudyService(db);
        var id = await studies.CreateAsync(new StudySaveRequest
        {
            Type = StudyType.Arr, ModelCode = "WF", ProcessCode = "ARR", ProcessName = "Trạng thái AR&R",
            AnalysisMethod = AnalysisMethodCatalog.AttributeAgreement, NumberOfParts = 2, NumberOfAppraisers = 2, NumberOfTrials = 1
        });
        var worksheet = new ArrWorksheetService(db);
        var analysis = new ArrAnalysisService(db, worksheet, new AttributeAgreementCalculator());
        var initial = (await worksheet.LoadAsync(id, 1, default)).Study;
        var fields = new Dictionary<string, string[]>
        {
            ["reference.1"] = ["OK"], ["reference.2"] = ["NG"],
            ["assessment.1.1.1"] = ["OK"], ["assessment.1.2.1"] = ["OK"],
            ["assessment.2.1.1"] = ["NG"], ["assessment.2.2.1"] = [""]
        };
        await worksheet.SaveAsync(id, 1, initial.ConcurrencyToken, fields, default);
        var details = await Details(id);
        Assert.Equal((StudyStatus.Draft, false), (details.Status, details.AnalysisOutdated));

        // Nhập tệp bổ sung ô còn thiếu: dữ liệu đủ.
        var csv = "RecordType,PartId,AppraiserId,Trial,Decision\nAssessment,2,2,1,NG\n";
        var file = new ArrFileService().Read(new MemoryStream(Encoding.UTF8.GetBytes(csv)), csv.Length, "data.csv");
        await worksheet.ImportAsync(id, details.ConcurrencyToken, file, false, default);
        details = await Details(id);
        Assert.Equal((StudyStatus.DataReady, false), (details.Status, details.AnalysisOutdated));

        var run = await analysis.AnalyzeAsync(id, details.ConcurrencyToken, details.DatasetVersion, default);
        var analyzed = await Details(id);
        Assert.Equal((StudyStatus.Analyzed, false), (analyzed.Status, analyzed.AnalysisOutdated));
        Assert.Equal(details.ConcurrencyToken, analyzed.ConcurrencyToken);
        Assert.False((await analysis.GetAsync(id, run, default))!.IsHistorical);
        Assert.Equal(1, (await new DashboardService(db).GetSnapshotAsync()).AnalyzedStudies);

        fields["assessment.2.2.1"] = ["OK"];
        await worksheet.SaveAsync(id, 1, analyzed.ConcurrencyToken, fields, default);
        var edited = await Details(id);
        Assert.Equal((StudyStatus.DataReady, true), (edited.Status, edited.AnalysisOutdated));
        Assert.True((await analysis.GetAsync(id, run, default))!.IsHistorical);
    }
}
