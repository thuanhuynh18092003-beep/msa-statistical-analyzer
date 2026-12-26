using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Core.Qr;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Services;
using static MSA.Analyzer.Core.Qr.QrEligibilityOutcome;

namespace MSA.Analyzer.Tests.Task043;

/// <summary>
/// TASK-043 §9.4 S-1, S-2, S-4, S-5 trên dịch vụ thật (SQLite trong bộ nhớ): dữ liệu G-P1 + LSL/USL 9,8/10,2 (G-P1-T1, Eligible) đi qua
/// đường nhập Worksheet → phân tích → payload run. Ánh xạ run → <see cref="QrGrrRunInput"/> ở đây chỉ để kiểm thử (TASK-044 sẽ đặt ở
/// Infrastructure). Hàm quyết định không ghi gì: CSDL trùng byte trước/sau đánh giá.
/// </summary>
public sealed class QrEligibilityStudyFlowTests : IAsyncLifetime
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

    private static StudySaveRequest Request(string code, string description = "TASK-043") => new()
    {
        Code = code, Type = StudyType.Grr, ModelCode = "T043", ProcessCode = "OP-043", ProcessName = "Tem QR", Description = description,
        NumberOfParts = 10, NumberOfAppraisers = 3, NumberOfTrials = 3, MeasurementUnit = "mm",
        AnalysisMethod = AnalysisMethodCatalog.BalancedCrossedAnova, LowerSpecificationLimit = 9.8m, UpperSpecificationLimit = 10.2m
    };

    private async Task<(Guid Id, Guid RunId)> SeedAnalyzedAsync(string code)
    {
        var studies = new StudyService(db);
        var grr = new GrrWorksheetService(db);
        var id = await studies.CreateAsync(Request(code));
        var (study, rows) = await grr.LoadAsync(id);
        var values = File.ReadLines(Path.Combine(QrFixtures.Directory, "G-P1_passed.csv")).Skip(1).Where(l => l.Length > 0)
            .Select(l => l.Split(','))
            .ToDictionary(x => ($"P{int.Parse(x[0], CultureInfo.InvariantCulture):00}", $"OP{int.Parse(x[1][2..], CultureInfo.InvariantCulture):00}",
                int.Parse(x[2], CultureInfo.InvariantCulture)), x => decimal.Parse(x[3], CultureInfo.InvariantCulture));
        await grr.SaveAsync(id, study.ConcurrencyToken, rows.Select(r => r with { Measurement = values[(r.PartId, r.OperatorId, r.Trial)] }).ToList());
        var details = (await studies.GetAsync(id))!;
        var runId = await grr.AnalyzeAsync(id, details.ConcurrencyToken, details.DatasetVersion, default);
        return (id, runId);
    }

    /// <summary>Đọc Study và run như TASK-044 sẽ làm: token phân tích hiệu lực qua <c>StudyTokens</c>, payload thô của run.</summary>
    private async Task<(QrStudyState Study, QrGrrRunInput Run)> LoadAsync(Guid studyId, Guid runId)
    {
        db.ChangeTracker.Clear();
        var study = await db.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == studyId);
        var run = await db.GrrAnalysisRuns.AsNoTracking().SingleAsync(x => x.Id == runId);
        var snapshot = JsonSerializer.Deserialize<GrrAnalysisSnapshot>(run.Payload)!;
        return (new QrStudyState(study.Id, study.Type, study.IsArchived, StudyTokens.Effective(study)),
            new QrGrrRunInput(run.Id, run.StudyId, run.SnapshotToken, run.AlgorithmVersion, snapshot.SpecificationVersion, snapshot.Parts,
                snapshot.Operators, snapshot.Trials, snapshot.Lsl, snapshot.Usl, snapshot.Statistics, snapshot.Classification));
    }

    private async Task<string> DumpAsync()
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT group_concat(x, char(10)) FROM (SELECT 'S|' || Id || '|' || ConcurrencyToken || '|' || ifnull(AnalysisDataToken,'') || '|' || " +
            "Status || '|' || DatasetVersion || '|' || IsArchived AS x FROM AnalysisStudies UNION ALL SELECT 'R|' || Id || '|' || SnapshotToken || '|' || " +
            "length(Payload) || '|' || hex(Payload) FROM GrrAnalysisRuns UNION ALL SELECT 'A|' || count(*) FROM AuditEvents ORDER BY x)";
        return (string)(await command.ExecuteScalarAsync())!;
    }

    [Fact]
    public async Task AnalyzedStudy_IsEligible_AndEvaluationWritesNothing()
    {
        var (id, runId) = await SeedAnalyzedAsync("T043-OK");
        var before = await DumpAsync();
        var (study, run) = await LoadAsync(id, runId);
        var r = new QrEligibilityService().EvaluateGrr(study, run);
        Assert.Equal(Eligible, r.Outcome);
        Assert.Equal([QrRuleCodes.GrrPass], r.RuleCodes);
        Assert.InRange(run.Statistics!.Components.Single(x => x.Name == "Total GR&R").ToleranceRatio!.Value, 0.0754773, 0.0754774);
        Assert.Equal(before, await DumpAsync());
    }

    /// <summary>S-1: sửa số đo sau khi chạy → run lịch sử. S-5: phân tích lại → run cũ NotEligible, run mới được đánh giá độc lập.</summary>
    [Fact]
    public async Task S1_S5_DataChanged_OldRunHistorical_NewRunEvaluatedIndependently()
    {
        var (id, oldRun) = await SeedAnalyzedAsync("T043-S1");
        var grr = new GrrWorksheetService(db);
        var (entity, rows) = await grr.LoadAsync(id);
        rows[0] = rows[0] with { Measurement = rows[0].Measurement + 0.0001m };
        await grr.SaveAsync(id, entity.ConcurrencyToken, rows);
        var (study, run) = await LoadAsync(id, oldRun);
        var historical = new QrEligibilityService().EvaluateGrr(study, run);
        Assert.Equal(NotEligible, historical.Outcome);
        Assert.Equal([QrRuleCodes.Historical], historical.RuleCodes);

        var details = (await new StudyService(db).GetAsync(id))!;
        var newRun = await grr.AnalyzeAsync(id, details.ConcurrencyToken, details.DatasetVersion, default);
        Assert.NotEqual(oldRun, newRun);
        var (study2, run2) = await LoadAsync(id, newRun);
        Assert.Equal(Eligible, new QrEligibilityService().EvaluateGrr(study2, run2).Outcome);
        var (study3, run3) = await LoadAsync(id, oldRun);
        Assert.Equal([QrRuleCodes.Historical], new QrEligibilityService().EvaluateGrr(study3, run3).RuleCodes);
    }

    /// <summary>S-4 (E15): chỉ sửa tên/mô tả Study → token phân tích không đổi → kết quả như trước.</summary>
    [Fact]
    public async Task S4_DescriptionOnlyEdit_KeepsDecision()
    {
        var (id, runId) = await SeedAnalyzedAsync("T043-S4");
        var (study, run) = await LoadAsync(id, runId);
        var before = new QrEligibilityService().EvaluateGrr(study, run);
        var details = (await new StudyService(db).GetAsync(id))!;
        var edit = Request("T043-S4-MOI", "Mô tả mới sau khi chạy");
        edit.ProcessName = "Tên công đoạn mới";
        await new StudyService(db).UpdateAsync(id, edit, details.ConcurrencyToken);
        var (studyAfter, runAfter) = await LoadAsync(id, runId);
        Assert.NotEqual(details.ConcurrencyToken, (await new StudyService(db).GetAsync(id))!.ConcurrencyToken);
        var after = new QrEligibilityService().EvaluateGrr(studyAfter, runAfter);
        Assert.Equal(before.Outcome, after.Outcome);
        Assert.Equal(before.RuleCodes, after.RuleCodes);
        Assert.Equal(Eligible, after.Outcome);
    }

    /// <summary>S-2 (E16): Study đã lưu trữ → NotEligible <c>QR-C-ARCHIVED</c>.</summary>
    [Fact]
    public async Task S2_ArchivedStudy_IsNotEligible()
    {
        var (id, runId) = await SeedAnalyzedAsync("T043-S2");
        var details = (await new StudyService(db).GetAsync(id))!;
        await new StudyService(db).ArchiveAsync(id, details.ConcurrencyToken);
        var (study, run) = await LoadAsync(id, runId);
        Assert.True(study.IsArchived);
        var r = new QrEligibilityService().EvaluateGrr(study, run);
        Assert.Equal(NotEligible, r.Outcome);
        Assert.Equal([QrRuleCodes.Archived], r.RuleCodes);
    }
}
