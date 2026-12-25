using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Services;

namespace MSA.Analyzer.Tests.Task030;

/// <summary>TASK-030: SPEC-GRR-LIMITS LIM-010..LIM-013, LIM-020..LIM-026 trên StudyService/GrrWorksheetService (SQLite).</summary>
public sealed class StudyLimitsServiceTests : IAsyncLifetime
{
    private readonly SqliteConnection connection = new("Data Source=:memory:");
    private AnalyzerDbContext db = null!;

    public async ValueTask InitializeAsync()
    {
        await connection.OpenAsync();
        db = new AnalyzerDbContext(new DbContextOptionsBuilder<AnalyzerDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await db.DisposeAsync();
        await connection.DisposeAsync();
    }

    private StudyService Studies => new(db);
    private GrrWorksheetService Worksheet => new(db);

    // ---------- Tạo (AC-01, AC-02, B31 ở mức service) ----------

    [Theory]
    [InlineData(2, 2, 2)]      // B01
    [InlineData(10, 3, 3)]     // B05
    [InlineData(500, 10, 2)]   // B06 đúng biên N
    [InlineData(50, 100, 2)]   // B07
    [InlineData(25, 20, 20)]   // B08
    [InlineData(100, 10, 10)]  // B09
    [InlineData(101, 11, 9)]   // B10
    public async Task Create_AcceptsConfigurationsInsideLimits(int parts, int appraisers, int trials)
    {
        var id = await Studies.CreateAsync(LegacyStudies.GrrRequest($"OK-{parts}-{appraisers}-{trials}", parts, appraisers, trials));
        var saved = await Studies.GetAsync(id);
        Assert.NotNull(saved);
        Assert.Equal((parts, appraisers, trials), (saved.NumberOfParts, saved.NumberOfAppraisers, saved.NumberOfTrials));
    }

    [Theory]
    [InlineData(1, 3, 3, GrrConfigurationLimits.PartsCode)]        // B02
    [InlineData(10, 1, 3, GrrConfigurationLimits.AppraisersCode)]  // B03
    [InlineData(10, 3, 1, GrrConfigurationLimits.TrialsCode)]      // B04
    [InlineData(109, 23, 4, GrrConfigurationLimits.TotalCode)]     // B11 (10.028, khoảng 10.001–10.029)
    [InlineData(115, 29, 3, GrrConfigurationLimits.TotalCode)]     // B12
    [InlineData(500, 10, 3, GrrConfigurationLimits.TotalCode)]     // B13
    [InlineData(500, 100, 20, GrrConfigurationLimits.TotalCode)]   // B14
    [InlineData(501, 2, 2, GrrConfigurationLimits.PartsCode)]      // B15
    [InlineData(2, 101, 2, GrrConfigurationLimits.AppraisersCode)] // B16
    [InlineData(2, 2, 21, GrrConfigurationLimits.TrialsCode)]      // B17
    [InlineData(0, 3, 3, GrrConfigurationLimits.PartsCode)]        // B18
    [InlineData(-3, 3, 3, GrrConfigurationLimits.PartsCode)]       // B18
    [InlineData(int.MaxValue, 2, 2, GrrConfigurationLimits.PartsCode)] // B18 (cũng có E-LIM-TOTAL)
    [InlineData(100, 100, 1, GrrConfigurationLimits.TrialsCode)]   // B19
    public async Task Create_RejectsConfigurationsOutsideLimits_AndWritesNothing(int parts, int appraisers, int trials, string code)
    {
        await Studies.CreateAsync(LegacyStudies.GrrRequest("EXISTING", 10, 3, 3));
        var before = await LegacyStudies.SnapshotAsync(db);
        var error = await Assert.ThrowsAsync<StudyOperationException>(() =>
            Studies.CreateAsync(LegacyStudies.GrrRequest("REJECTED", parts, appraisers, trials)));
        Assert.Contains(error.FieldErrors, x => x.Code == code);
        Assert.Contains(error.FieldErrors.First(x => x.Code == code).Message, error.Message);
        // Lỗi [Range] chung "1 đến 500" được thay bằng thông điệp GR&R.
        Assert.DoesNotContain("phải từ 1 đến", error.Message);
        Assert.Equal(before, await LegacyStudies.SnapshotAsync(db));
        Assert.Equal(1, await db.AnalysisStudies.CountAsync());
        Assert.Equal(1, await db.StudyConfigurations.CountAsync());
    }

    [Fact]
    public async Task Create_ReportsDimensionAndOtherFieldErrorsTogether()
    {
        var request = LegacyStudies.GrrRequest("MIXED", 1, 2, 2);
        request.ModelCode = "";
        var error = await Assert.ThrowsAsync<StudyOperationException>(() => Studies.CreateAsync(request));
        Assert.Contains(error.FieldErrors, x => x.Field == nameof(StudySaveRequest.ModelCode));
        Assert.Contains(error.FieldErrors, x => x.Field == nameof(StudySaveRequest.NumberOfParts) && x.Code == GrrConfigurationLimits.PartsCode);
        Assert.Equal(0, await db.AnalysisStudies.CountAsync());
    }

    [Theory]
    [InlineData(500, 100, 20)] // B20
    [InlineData(30, 1, 1)]     // B21
    public async Task Create_Arr_IsUnchanged(int parts, int appraisers, int trials)
    {
        var id = await Studies.CreateAsync(LegacyStudies.ArrRequest("ARR", parts, appraisers, trials));
        Assert.Equal(StudyType.Arr, (await Studies.GetAsync(id))!.Type);
    }

    // ---------- Sửa (AC-04) ----------

    [Fact]
    public async Task Update_ArrToGrrOutsideLimits_IsRejected_AndNothingChanges()
    {
        // B22 + AC-12 (f): kiểm theo loại trong yêu cầu. Nếu kiểm theo loại đã lưu (AR&R) thì yêu cầu này lọt.
        var id = await Studies.CreateAsync(LegacyStudies.ArrRequest("B22", 500, 100, 20));
        var stored = (await Studies.GetAsync(id))!;
        var before = await LegacyStudies.SnapshotAsync(db);
        var request = LegacyStudies.GrrRequest("B22", 500, 100, 20);
        var error = await Assert.ThrowsAsync<StudyOperationException>(() => Studies.UpdateAsync(id, request, stored.ConcurrencyToken));
        Assert.Equal([GrrConfigurationLimits.TotalCode], error.FieldErrors.Select(x => x.Code));
        db.ChangeTracker.Clear();
        var after = (await Studies.GetAsync(id))!;
        Assert.Equal(stored, after);
        Assert.Equal(StudyType.Arr, after.Type);
        Assert.Equal(before, await LegacyStudies.SnapshotAsync(db));
    }

    [Fact]
    public async Task Update_GrrBeyondLimits_IsRejected_ThenInsideLimitsIsAccepted()
    {
        var id = await Studies.CreateAsync(LegacyStudies.GrrRequest("B23", 10, 3, 3));
        var stored = (await Studies.GetAsync(id))!;
        var before = await LegacyStudies.SnapshotAsync(db);
        // B23: 10×3×3 → 500×10×3 (15.000) bị từ chối, cấu hình/token/trạng thái/UpdatedAtUtc giữ nguyên.
        var error = await Assert.ThrowsAsync<StudyOperationException>(() =>
            Studies.UpdateAsync(id, LegacyStudies.GrrRequest("B23", 500, 10, 3), stored.ConcurrencyToken));
        Assert.Contains("= 15.000 vượt giới hạn 10.000", error.Message);
        db.ChangeTracker.Clear();
        Assert.Equal(stored, await Studies.GetAsync(id));
        Assert.Equal(before, await LegacyStudies.SnapshotAsync(db));
        // Chiều = 1 khi sửa cũng bị từ chối (AC-12 c).
        await Assert.ThrowsAsync<StudyOperationException>(() =>
            Studies.UpdateAsync(id, LegacyStudies.GrrRequest("B23", 10, 3, 1), stored.ConcurrencyToken));
        db.ChangeTracker.Clear();
        Assert.Equal(before, await LegacyStudies.SnapshotAsync(db));
        // B24: 10×3×3 → 500×10×2 (10.000) được chấp nhận.
        await Studies.UpdateAsync(id, LegacyStudies.GrrRequest("B23", 500, 10, 2), stored.ConcurrencyToken);
        var updated = (await Studies.GetAsync(id))!;
        Assert.Equal((500, 10, 2), (updated.NumberOfParts, updated.NumberOfAppraisers, updated.NumberOfTrials));
        Assert.NotEqual(stored.ConcurrencyToken, updated.ConcurrencyToken);
        Assert.Equal(StudyStatus.Draft, updated.Status);
    }

    [Fact]
    public async Task Update_GrrToArr_UsesArrLimits()
    {
        // LIM-011: đổi GR&R → AR&R thì áp giới hạn AR&R hiện có (30×1×1 hợp lệ cho AR&R).
        var id = await Studies.CreateAsync(LegacyStudies.GrrRequest("TOARR", 10, 3, 3));
        var stored = (await Studies.GetAsync(id))!;
        await Studies.UpdateAsync(id, LegacyStudies.ArrRequest("TOARR", 30, 1, 1), stored.ConcurrencyToken);
        Assert.Equal(StudyType.Arr, (await Studies.GetAsync(id))!.Type);
    }

    [Fact]
    public async Task Update_LegacyStudy_KeepingConfiguration_ChangesOnlyOtherFields()
    {
        // B26: Study cũ 109×23×4 có số đo; sửa chỉ mô tả → chấp nhận; số đo, run, DatasetVersion không đổi.
        var id = await LegacyStudies.CreateAsync(db, 109, 23, 4, withMeasurements: true, code: "B26");
        var stored = (await Studies.GetAsync(id))!;
        var observations = await db.GrrObservations.AsNoTracking().OrderBy(x => x.Id).ToListAsync();
        var request = LegacyStudies.GrrRequest("B26", 109, 23, 4);
        request.Description = "Chỉ sửa mô tả";
        await Studies.UpdateAsync(id, request, stored.ConcurrencyToken);
        var after = (await Studies.GetAsync(id))!;
        Assert.Equal("Chỉ sửa mô tả", after.Description);
        Assert.Equal(stored.DatasetVersion, after.DatasetVersion);
        Assert.Equal(stored.Status, after.Status);
        Assert.Equal((109, 23, 4), (after.NumberOfParts, after.NumberOfAppraisers, after.NumberOfTrials));
        Assert.Equal(observations.Select(x => (x.Id, x.Measurement, x.UpdatedAtUtc)),
            (await db.GrrObservations.AsNoTracking().OrderBy(x => x.Id).ToListAsync()).Select(x => (x.Id, x.Measurement, x.UpdatedAtUtc)));
        // Đổi một chiều sang giá trị vẫn ngoài giới hạn → từ chối.
        var current = (await Studies.GetAsync(id))!;
        var error = await Assert.ThrowsAsync<StudyOperationException>(() =>
            Studies.UpdateAsync(id, LegacyStudies.GrrRequest("B26", 109, 23, 5), current.ConcurrencyToken));
        Assert.Contains("10.000", error.Message);
        db.ChangeTracker.Clear();
        Assert.Equal(current, await Studies.GetAsync(id));
    }

    [Fact]
    public async Task Update_LegacyStudy_ToConfigurationInsideLimits_KeepsSavedMeasurements()
    {
        // B27: Study cũ 109×23×4 → 100×10×10: chấp nhận; số đo trong lưới mới được giữ và hiện.
        var id = await LegacyStudies.CreateAsync(db, 109, 23, 4, withMeasurements: true, code: "B27");
        var stored = (await Studies.GetAsync(id))!;
        Assert.Empty((await Worksheet.LoadAsync(id)).Rows);
        await Studies.UpdateAsync(id, LegacyStudies.GrrRequest("B27", 100, 10, 10), stored.ConcurrencyToken);
        db.ChangeTracker.Clear();
        var (_, rows) = await Worksheet.LoadAsync(id);
        Assert.Equal(10_000, rows.Count);
        Assert.Equal(8, rows.Count(x => x.Measurement.HasValue));
        Assert.Equal(6.25m, rows.Single(x => x is { PartId: "P01", OperatorId: "OP01", Trial: 1 }).Measurement);
        Assert.Equal(8, await db.GrrObservations.CountAsync());
    }

    // ---------- Nhân bản (AC-05, LIM-026) ----------

    [Theory]
    [InlineData(109, 23, 4)]  // 10.028
    [InlineData(500, 20, 10)] // 100.000
    [InlineData(10, 3, 1)]    // r = 1
    [InlineData(1, 2, 2)]     // a = 1
    public async Task Duplicate_LegacyStudyOutsideLimits_IsRejected(int parts, int appraisers, int trials)
    {
        var id = await LegacyStudies.CreateAsync(db, parts, appraisers, trials);
        var before = await LegacyStudies.SnapshotAsync(db);
        var error = await Assert.ThrowsAsync<StudyOperationException>(() => Studies.DuplicateAsync(id));
        Assert.Equal(GrrConfigurationLimits.DuplicateMessage(parts, appraisers, trials), error.Message);
        Assert.Equal(GrrConfigurationLimits.DuplicateCode, Assert.Single(error.FieldErrors).Code);
        Assert.Equal(before, await LegacyStudies.SnapshotAsync(db));
        Assert.Equal(1, await db.AnalysisStudies.CountAsync());
    }

    [Fact]
    public async Task Duplicate_StudiesInsideLimits_AndArr_WorkAsBefore()
    {
        var grr = await Studies.CreateAsync(LegacyStudies.GrrRequest("DUP-GRR", 500, 10, 2));
        var arr = await Studies.CreateAsync(LegacyStudies.ArrRequest("DUP-ARR", 500, 100, 20));
        var grrCopy = (await Studies.GetAsync(await Studies.DuplicateAsync(grr)))!;
        var arrCopy = (await Studies.GetAsync(await Studies.DuplicateAsync(arr)))!;
        Assert.Equal((500, 10, 2), (grrCopy.NumberOfParts, grrCopy.NumberOfAppraisers, grrCopy.NumberOfTrials));
        Assert.Equal((StudyType.Arr, 500, 100, 20), (arrCopy.Type, arrCopy.NumberOfParts, arrCopy.NumberOfAppraisers, arrCopy.NumberOfTrials));
    }

    // ---------- Danh sách (LIM-027) ----------

    [Fact]
    public async Task Search_FlagsOnlyGrrStudiesOutsideLimits()
    {
        var legacy = await LegacyStudies.CreateAsync(db, 109, 23, 4, code: "FLAG-LEGACY");
        var valid = await Studies.CreateAsync(LegacyStudies.GrrRequest("FLAG-OK", 10, 3, 3));
        var arr = await Studies.CreateAsync(LegacyStudies.ArrRequest("FLAG-ARR", 500, 100, 20));
        var items = (await Studies.SearchAsync(new StudyQuery(null, null, null, false, 1, 10))).Items.ToDictionary(x => x.Id);
        Assert.True(items[legacy].IsOutsideConfigurationLimits);
        Assert.False(items[valid].IsOutsideConfigurationLimits);
        Assert.False(items[arr].IsOutsideConfigurationLimits);
    }

    // ---------- Worksheet của Study cũ (LIM-022, LIM-023, LIM-015) ----------

    [Theory]
    [InlineData(10, 3, 1)]    // B28: N = 30 nhưng r = 1
    [InlineData(1, 2, 2)]
    [InlineData(109, 23, 4)]  // 10.028
    [InlineData(500, 20, 10)] // 100.000
    public async Task LegacyStudy_CannotBeSavedOrAnalyzed_AndNothingIsWritten(int parts, int appraisers, int trials)
    {
        var id = await LegacyStudies.CreateAsync(db, parts, appraisers, trials, withMeasurements: true);
        var study = (await Studies.GetAsync(id))!;
        var before = await LegacyStudies.SnapshotAsync(db);
        var legacy = GrrConfigurationLimits.LegacyMessage(parts, appraisers, trials);

        var (_, rows) = await Worksheet.LoadAsync(id);
        Assert.Empty(rows); // không sinh lưới a×b×r
        var readiness = await Worksheet.GetReadinessAsync(id);
        Assert.False(readiness.IsReady);
        Assert.Contains(GrrConfigurationLimits.OutOfLimitsIssueCode, readiness.IssueCodes);
        Assert.Contains(legacy, readiness.Issues);
        Assert.Equal(legacy, await Worksheet.GetLimitViolationMessageAsync(id));
        Assert.Equal(8, await Worksheet.CountObservationsAsync(id));

        // Lưu: kể cả gửi thẳng lưới đúng cấu hình cũ (≤ 10.000 dòng), máy chủ vẫn từ chối.
        var grid = parts * (long)appraisers * trials <= 10_000 && parts > 0
            ? (from p in Enumerable.Range(1, parts) from o in Enumerable.Range(1, appraisers) from t in Enumerable.Range(1, trials)
               select new MSA.Analyzer.Core.GRR.GrrWorksheetRow($"P{p:00}", $"OP{o:00}", t, 1m)).ToList()
            : [new MSA.Analyzer.Core.GRR.GrrWorksheetRow("P01", "OP01", 1, 1m)];
        var save = await Assert.ThrowsAsync<StudyOperationException>(() => Worksheet.SaveAsync(id, study.ConcurrencyToken, grid));
        Assert.Equal(legacy, save.Message);
        var analyze = await Assert.ThrowsAsync<StudyOperationException>(() =>
            Worksheet.AnalyzeAsync(id, study.ConcurrencyToken, study.DatasetVersion, default));
        Assert.Equal(legacy, analyze.Message);

        db.ChangeTracker.Clear();
        Assert.Equal(before, await LegacyStudies.SnapshotAsync(db));
        Assert.Equal(0, await db.GrrAnalysisRuns.CountAsync());
        Assert.Equal(study, await Studies.GetAsync(id));
    }

    [Fact]
    public async Task LegacyStudy_OldRunStaysReadable_AndPayloadIsUnchanged()
    {
        // B30/LIM-021: run cũ là snapshot bất biến; đổi cấu hình thành ngoài giới hạn (như CSDL cũ) không tính lại, không sửa payload.
        var id = await LegacyStudies.CreateAsync(db, 2, 2, 2, withMeasurements: true, code: "B30");
        var study = (await Studies.GetAsync(id))!;
        var runId = await Worksheet.AnalyzeAsync(id, study.ConcurrencyToken, study.DatasetVersion, default);
        var payload = (await db.GrrAnalysisRuns.AsNoTracking().SingleAsync()).Payload;
        await LegacyStudies.SetConfigurationAsync(db, id, 500, 20, 10);
        var before = await LegacyStudies.SnapshotAsync(db);

        var view = await Worksheet.GetAnalysisAsync(id, runId, default);
        Assert.NotNull(view);
        Assert.Equal(runId, view.Id);
        Assert.Equal(2, view.Snapshot.Parts);
        var history = await Worksheet.GetHistoryAsync(id, 1, default);
        Assert.Equal(runId, Assert.Single(history!.Entries).RunId);
        Assert.Equal(payload, (await db.GrrAnalysisRuns.AsNoTracking().SingleAsync()).Payload);
        Assert.Equal(before, await LegacyStudies.SnapshotAsync(db));
    }
}
