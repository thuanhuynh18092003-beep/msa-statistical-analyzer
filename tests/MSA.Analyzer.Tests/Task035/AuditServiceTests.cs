using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MSA.Analyzer.Core.ARR;
using MSA.Analyzer.Core.Auditing;
using MSA.Analyzer.Core.GRR;
using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Auditing;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Entities;
using MSA.Analyzer.Infrastructure.Identity;
using MSA.Analyzer.Infrastructure.Migrations;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Tests.Task026;
using MSA.Analyzer.Tests.Task034;

namespace MSA.Analyzer.Tests.Task035;

/// <summary>
/// TASK-035 (ADR-002 §4.6, §9 mục 8, 10): mỗi thao tác ghi đúng một sự kiện với người dùng, Study, run đúng; sự kiện nằm trong cùng giao dịch
/// (lỗi ghi sự kiện → thao tác hoàn tác; thao tác lỗi → không sự kiện); bảng chỉ thêm; người thực hiện ghi vào Study/run/báo cáo.
/// </summary>
public sealed class AuditServiceTests
{
    private static readonly AuditTrail Alice = TestAudit.Trail("u-alice", "alice");
    private static readonly AuditTrail Bob = TestAudit.Trail("u-bob", "bob");

    private static Task<List<AuditEvent>> EventsAsync(AnalyzerDbContext db, Guid? studyId = null) =>
        db.AuditEvents.AsNoTracking().Where(x => x.Action != AuditActions.SystemAuthEnabled && (studyId == null || x.StudyId == studyId))
            .OrderBy(x => x.OccurredAtUtc).ThenBy(x => x.Id).ToListAsync();

    private static async Task<List<AuditEvent>> NewEventsAsync(AnalyzerDbContext db, HashSet<Guid> seen)
    {
        var all = await db.AuditEvents.AsNoTracking().ToListAsync();
        var fresh = all.Where(x => !seen.Contains(x.Id)).ToList();
        foreach (var e in fresh) seen.Add(e.Id);
        return fresh;
    }

    // ---------- Trigger chỉ thêm ----------

    [Fact]
    public async Task AuditEvents_RejectUpdateAndDelete_ByRawSql_EfTracking_AndBulkOperations()
    {
        await using var database = await Task026Database.CreateAsync();
        await using var db = database.Context();
        var id = await new StudyService(db, Alice).CreateAsync(Task026Data.GrrRequest("AUD-TRG"));
        var entry = await db.AuditEvents.AsNoTracking().SingleAsync(x => x.StudyId == id);
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        var before = await Task026Data.DumpAsync(connection, "AuditEvents");

        foreach (var sql in new[] { "UPDATE AuditEvents SET UserName = 'gia-mao'", "DELETE FROM AuditEvents", "UPDATE AuditEvents SET Details = '{}' WHERE Action = 'System.AuthEnabled'" })
        {
            var error = await Assert.ThrowsAsync<SqliteException>(() => Task026Data.ExecuteAsync(connection, sql));
            Assert.Contains(AuditTriggers.Message, error.Message);
        }
        await Assert.ThrowsAnyAsync<Exception>(() => db.AuditEvents.Where(x => x.Id == entry.Id).ExecuteDeleteAsync());
        await Assert.ThrowsAnyAsync<Exception>(() => db.AuditEvents.Where(x => x.Id == entry.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.Outcome, "Failed")));

        await using (var tracking = database.Context())
        {
            var tracked = await tracking.AuditEvents.SingleAsync(x => x.Id == entry.Id);
            tracking.AuditEvents.Remove(tracked);
            var deleteError = await Assert.ThrowsAsync<DbUpdateException>(() => tracking.SaveChangesAsync());
            Assert.Contains(AuditTriggers.Message, deleteError.InnerException!.Message);
        }
        await using (var tracking = database.Context())
        {
            var tracked = await tracking.AuditEvents.SingleAsync(x => x.Id == entry.Id);
            tracking.Entry(tracked).Property(x => x.UserName).CurrentValue = "gia-mao";
            var updateError = await Assert.ThrowsAsync<DbUpdateException>(() => tracking.SaveChangesAsync());
            Assert.Contains(AuditTriggers.Message, updateError.InnerException!.Message);
        }
        Assert.Equal(before, await Task026Data.DumpAsync(connection, "AuditEvents"));
    }

    // ---------- Study ----------

    [Fact]
    public async Task StudyOperations_WriteOneEventEach_WithUserAndStudy_AndSetCreatedUpdatedBy()
    {
        await using var database = await Task026Database.CreateAsync();
        await using var db = database.Context();
        var seen = (await db.AuditEvents.AsNoTracking().Select(x => x.Id).ToListAsync()).ToHashSet();
        var request = Task026Data.GrrRequest("AUD-STUDY");
        var id = await new StudyService(db, Alice).CreateAsync(request);
        var created = Assert.Single(await NewEventsAsync(db, seen));
        Assert.Equal((AuditActions.StudyCreate, AuditOutcomes.Success, "u-alice", "alice", (Guid?)id), (created.Action, created.Outcome, created.UserId, created.UserName, created.StudyId));
        Assert.Equal(("10.0.0.35", "test-correlation"), (created.ClientIp, created.CorrelationId));
        Assert.Contains("\"code\":\"AUD-STUDY\"", created.Details);
        var study = (await new StudyService(db).GetAsync(id))!;
        Assert.Equal(("u-alice", "u-alice"), (study.CreatedByUserId, study.UpdatedByUserId));

        db.ChangeTracker.Clear();
        request.ProcessName = "Tên mới"; // tên Study theo tên công đoạn (hành vi hiện có)
        request.NumberOfParts = 3;
        await new StudyService(db, Bob).UpdateAsync(id, request, study.ConcurrencyToken);
        var edited = Assert.Single(await NewEventsAsync(db, seen));
        Assert.Equal((AuditActions.StudyEdit, "u-bob", (Guid?)id), (edited.Action, edited.UserId, edited.StudyId));
        using (var details = JsonDocument.Parse(edited.Details))
        {
            var changes = details.RootElement.GetProperty("changes");
            var name = changes.EnumerateArray().Single(c => c.GetProperty("field").GetString() == "ProcessName");
            Assert.Equal(("Lịch sử báo cáo", "Tên mới"), (name.GetProperty("oldValue").GetString(), name.GetProperty("newValue").GetString()));
            Assert.Contains(changes.EnumerateArray(), c => c.GetProperty("field").GetString() == "NumberOfParts");
            Assert.True(details.RootElement.GetProperty("analysisInputsChanged").GetBoolean());
        }
        study = (await new StudyService(db).GetAsync(id))!;
        Assert.Equal(("u-alice", "u-bob"), (study.CreatedByUserId, study.UpdatedByUserId));

        db.ChangeTracker.Clear();
        var copy = await new StudyService(db, Bob).DuplicateAsync(id);
        var duplicated = Assert.Single(await NewEventsAsync(db, seen));
        Assert.Equal((AuditActions.StudyDuplicate, "u-bob", (Guid?)copy), (duplicated.Action, duplicated.UserId, duplicated.StudyId));
        Assert.Contains(id.ToString(), duplicated.Details, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("u-bob", (await new StudyService(db).GetAsync(copy))!.CreatedByUserId);

        db.ChangeTracker.Clear();
        await new StudyService(db, Alice).ArchiveAsync(id, (await new StudyService(db).GetAsync(id))!.ConcurrencyToken);
        var archived = Assert.Single(await NewEventsAsync(db, seen));
        Assert.Equal((AuditActions.StudyArchive, "u-alice", (Guid?)id), (archived.Action, archived.UserId, archived.StudyId));
        Assert.Equal("u-alice", (await new StudyService(db).GetAsync(id))!.UpdatedByUserId);
    }

    [Fact]
    public async Task FailedOperation_WritesNoEvent_AndAuditWriteFailure_RollsBackTheOperation()
    {
        await using var database = await Task026Database.CreateAsync();
        await using var db = database.Context();
        var request = Task026Data.GrrRequest("AUD-FAIL");
        var id = await new StudyService(db, Alice).CreateAsync(request);
        var count = await db.AuditEvents.CountAsync();
        var study = (await new StudyService(db).GetAsync(id))!;

        // Thao tác nghiệp vụ lỗi (token cũ, Study đã lưu trữ): không có sự kiện Success nào.
        db.ChangeTracker.Clear();
        await Assert.ThrowsAnyAsync<Exception>(() => new StudyService(db, Bob).UpdateAsync(id, request, Guid.NewGuid()));
        db.ChangeTracker.Clear();
        await Assert.ThrowsAnyAsync<Exception>(() => new StudyService(db, Bob).ArchiveAsync(id, Guid.NewGuid()));
        db.ChangeTracker.Clear();
        Assert.Equal(count, await db.AuditEvents.CountAsync());
        Assert.Equal("u-alice", (await new StudyService(db).GetAsync(id))!.UpdatedByUserId);

        // Ghi sự kiện lỗi → toàn bộ thao tác hoàn tác (cùng giao dịch): Study không được tạo/sửa.
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        await Task026Data.ExecuteAsync(connection, "CREATE TRIGGER TR_Test_FailAudit BEFORE INSERT ON AuditEvents BEGIN SELECT RAISE(ABORT, 'kiem thu loi ghi nhat ky'); END;");
        var studies = await db.AnalysisStudies.CountAsync();
        db.ChangeTracker.Clear();
        await Assert.ThrowsAnyAsync<Exception>(() => new StudyService(db, Bob).CreateAsync(Task026Data.GrrRequest("AUD-FAIL-2")));
        db.ChangeTracker.Clear();
        request.Name = "Không được lưu";
        await Assert.ThrowsAnyAsync<Exception>(() => new StudyService(db, Bob).UpdateAsync(id, request, study.ConcurrencyToken));
        db.ChangeTracker.Clear();
        var (loaded, rows) = await new GrrWorksheetService(db, audit: Bob).LoadAsync(id);
        await Assert.ThrowsAnyAsync<Exception>(() => new GrrWorksheetService(db, audit: Bob).SaveAsync(id, loaded.ConcurrencyToken,
            rows.Select((r, i) => r with { Measurement = i + 1 }).ToList()));
        db.ChangeTracker.Clear();
        Assert.Equal(studies, await db.AnalysisStudies.CountAsync());
        var after = (await new StudyService(db).GetAsync(id))!;
        Assert.Equal((study.Name, study.DatasetVersion, study.ConcurrencyToken), (after.Name, after.DatasetVersion, after.ConcurrencyToken));
        Assert.Equal(0, await db.GrrObservations.CountAsync(x => x.StudyId == id));
        Assert.Equal(count, await db.AuditEvents.CountAsync());
        await Task026Data.ExecuteAsync(connection, "DROP TRIGGER TR_Test_FailAudit");
    }

    // ---------- Worksheet, phân tích ----------

    [Fact]
    public async Task GrrWorksheet_SaveImportAnalyze_RecordEvents_AndRunExecutor_ReuseKeepsOriginalExecutor()
    {
        await using var database = await Task026Database.CreateAsync();
        await using var db = database.Context();
        var id = await new StudyService(db, Alice).CreateAsync(Task026Data.GrrRequest("AUD-GRR"));
        var seen = (await db.AuditEvents.AsNoTracking().Select(x => x.Id).ToListAsync()).ToHashSet();
        var alice = new GrrWorksheetService(db, audit: Alice);
        var (study, rows) = await alice.LoadAsync(id);
        decimal[] values = [6.25m, 8.25m, 7.75m, 9.75m, 9.75m, 11.75m, 12.25m, 14.25m];
        await alice.SaveAsync(id, study.ConcurrencyToken, rows.Select((r, i) => r with { Measurement = i < 3 ? values[i] : null }).ToList());
        var save = Assert.Single(await NewEventsAsync(db, seen));
        Assert.Equal((AuditActions.WorksheetSave, "u-alice", (Guid?)id, (long?)2), (save.Action, save.UserId, save.StudyId, save.DatasetVersion));
        Assert.Contains("\"changedCells\":3", save.Details);
        Assert.DoesNotContain("6.25", save.Details); // không chứa giá trị đo

        // Lưu không đổi ô: vẫn đúng một sự kiện (changedCells 0), Study không đổi.
        db.ChangeTracker.Clear();
        (study, rows) = await alice.LoadAsync(id);
        var unchanged = await StudiesAsync(database);
        await new GrrWorksheetService(db, audit: Bob).SaveAsync(id, study.ConcurrencyToken, rows);
        var noop = Assert.Single(await NewEventsAsync(db, seen));
        Assert.Equal((AuditActions.WorksheetSave, "u-bob", (long?)2), (noop.Action, noop.UserId, noop.DatasetVersion));
        Assert.Contains("\"changedCells\":0", noop.Details);
        Assert.Equal(unchanged, await StudiesAsync(database));

        // Xác nhận nhập tệp.
        db.ChangeTracker.Clear();
        (study, rows) = await alice.LoadAsync(id);
        await new GrrWorksheetService(db, audit: Bob).ImportAsync(id, study.ConcurrencyToken, rows.Select((r, i) => r with { Measurement = values[i] }).ToList(),
            "csv", 8, true);
        var import = Assert.Single(await NewEventsAsync(db, seen));
        Assert.Equal((AuditActions.WorksheetImportConfirm, "u-bob", (long?)3), (import.Action, import.UserId, import.DatasetVersion));
        Assert.Contains("\"format\":\"csv\"", import.Details);
        Assert.Contains("\"importedRows\":8", import.Details);
        Assert.Contains("\"changedCells\":5", import.Details);
        Assert.Equal("u-bob", (await new StudyService(db).GetAsync(id))!.UpdatedByUserId);

        // Phân tích: run ghi người thực hiện; sự kiện Analysis.Run có RunId và phiên bản dữ liệu.
        db.ChangeTracker.Clear();
        var ready = await alice.GetReadinessAsync(id);
        var runId = await alice.AnalyzeAsync(id, ready.ConcurrencyToken, ready.DatasetVersion, default);
        var run = Assert.Single(await NewEventsAsync(db, seen));
        Assert.Equal((AuditActions.AnalysisRun, "u-alice", (Guid?)id, (Guid?)runId, (long?)3), (run.Action, run.UserId, run.StudyId, run.RunId, run.DatasetVersion));
        Assert.Equal("u-alice", (await db.GrrAnalysisRuns.AsNoTracking().SingleAsync(x => x.Id == runId)).ExecutedByUserId);
        Assert.Equal("u-alice", (await alice.GetAnalysisAsync(id, runId, default))!.ExecutedByUserId);
        Assert.Equal("u-alice", (await alice.GetHistoryAsync(id, 1, default))!.Entries.Single().ExecutedByUserId);

        // Phân tích lại cùng phiên bản dữ liệu bởi người khác: dùng lại run cũ, người thực hiện của run giữ nguyên; sự kiện ReuseRun của Bob.
        db.ChangeTracker.Clear();
        ready = await alice.GetReadinessAsync(id);
        var again = await new GrrWorksheetService(db, audit: Bob).AnalyzeAsync(id, ready.ConcurrencyToken, ready.DatasetVersion, default);
        Assert.Equal(runId, again);
        var reuse = Assert.Single(await NewEventsAsync(db, seen));
        Assert.Equal((AuditActions.AnalysisReuseRun, "u-bob", (Guid?)runId), (reuse.Action, reuse.UserId, reuse.RunId));
        Assert.Equal("u-alice", (await db.GrrAnalysisRuns.AsNoTracking().SingleAsync(x => x.Id == runId)).ExecutedByUserId);
        Assert.Equal(1, await db.GrrAnalysisRuns.CountAsync(x => x.StudyId == id));
    }

    [Fact]
    public async Task ArrWorksheet_SaveImportAnalyze_RecordEvents_AndRunExecutor()
    {
        await using var database = await Task026Database.CreateAsync();
        await using var db = database.Context();
        var id = await new StudyService(db, Alice).CreateAsync(new StudySaveRequest
        {
            Code = "AUD-ARR", Name = "AR&R kiểm toán", ModelCode = "T035", ProcessCode = "ARR-035", ProcessName = "Kiểm toán",
            Type = StudyType.Arr, AnalysisMethod = AnalysisMethodCatalog.AttributeAgreement, NumberOfParts = 2, NumberOfAppraisers = 2, NumberOfTrials = 1
        });
        var seen = (await db.AuditEvents.AsNoTracking().Select(x => x.Id).ToListAsync()).ToHashSet();
        var worksheet = new ArrWorksheetService(db, Bob);
        var initial = (await worksheet.LoadAsync(id, 1, default)).Study;
        await worksheet.SaveAsync(id, 1, initial.ConcurrencyToken, new Dictionary<string, string[]>
        {
            ["reference.1"] = ["OK"], ["reference.2"] = ["NG"], ["assessment.1.1.1"] = ["OK"],
            ["assessment.1.2.1"] = ["OK"], ["assessment.2.1.1"] = ["NG"], ["assessment.2.2.1"] = ["NG"]
        }, default);
        var save = Assert.Single(await NewEventsAsync(db, seen));
        Assert.Equal((AuditActions.WorksheetSave, "u-bob", (Guid?)id), (save.Action, save.UserId, save.StudyId));
        Assert.Contains("\"kind\":\"ARR\"", save.Details);
        Assert.Contains("\"changedCells\":6", save.Details);

        db.ChangeTracker.Clear();
        var current = (await worksheet.LoadAsync(id, 1, default)).Study;
        var file = new ArrFileData([
            new ArrFileRow(2, new ArrFileKey(1, 2, 1), false), new ArrFileRow(3, new ArrFileKey(2, 1, 1), true),
            new ArrFileRow(4, new ArrFileKey(2, 2, 1), false)], []);
        await new ArrWorksheetService(db, Alice).ImportAsync(id, current.ConcurrencyToken, file, true, default);
        var import = Assert.Single(await NewEventsAsync(db, seen));
        Assert.Equal((AuditActions.WorksheetImportConfirm, "u-alice"), (import.Action, import.UserId));
        Assert.Contains("\"importedRows\":3", import.Details);
        Assert.Contains("\"changedCells\":2", import.Details);
        Assert.Contains("\"overwrite\":true", import.Details);

        db.ChangeTracker.Clear();
        current = (await worksheet.LoadAsync(id, 1, default)).Study;
        var analysis = new ArrAnalysisService(db, new ArrWorksheetService(db), new AttributeAgreementCalculator(), audit: Alice);
        var runId = await analysis.AnalyzeAsync(id, current.ConcurrencyToken, current.DatasetVersion, default);
        var run = Assert.Single(await NewEventsAsync(db, seen));
        Assert.Equal((AuditActions.AnalysisRun, "u-alice", (Guid?)runId), (run.Action, run.UserId, run.RunId));
        Assert.Equal("u-alice", (await analysis.GetAsync(id, runId, default))!.Run.ExecutedByUserId);
    }

    // ---------- Báo cáo ----------

    [Fact]
    public async Task ReportIssue_SetsGeneratedBy_AndWritesReportExportEvent()
    {
        await using var database = await Task026Database.CreateAsync();
        await using var db = database.Context();
        var (study, run) = await Task026Data.GrrWithRunAsync(db, "AUD-REP");
        var seen = (await db.AuditEvents.AsNoTracking().Select(x => x.Id).ToListAsync()).ToHashSet();
        var worksheet = new ArrWorksheetService(db);
        var service = new ReportVersionService(db, new GrrWorksheetService(db), new ArrAnalysisService(db, worksheet, new AttributeAgreementCalculator()),
            new DelegateRenderer(), new ReportStorageOptions(),
            new FixedClock(Task026Data.Now), new CapturingLogger<ReportVersionService>(), Alice);
        var issued = (await service.IssueAsync("grr", study, run, "pdf", default))!;
        var record = await db.ReportRecords.AsNoTracking().SingleAsync(x => x.Id == issued.Id);
        Assert.Equal("u-alice", record.GeneratedByUserId);
        var entry = Assert.Single(await NewEventsAsync(db, seen));
        Assert.Equal((AuditActions.ReportExport, "u-alice", (Guid?)study, (Guid?)run), (entry.Action, entry.UserId, entry.StudyId, entry.RunId));
        Assert.Contains($"\"reportCode\":\"{issued.ReportCode}\"", entry.Details);
        Assert.Contains($"\"sha256\":\"{record.Sha256}\"", entry.Details);
    }

    // ---------- Quản trị tài khoản ----------

    [Fact]
    public async Task UserAdministration_WritesEvents_ForCreateEditRoleResetLockReactivateUnlock_AndPasswordChange()
    {
        await using var database = await Task026Database.CreateAsync();
        await using var provider = Provider(database.ConnectionString, new TestCurrentUser("u-admin", "quan.tri"));
        string id;
        await using (var scope = provider.CreateAsyncScope())
        {
            var accounts = scope.ServiceProvider.GetRequiredService<UserAdministrationService>();
            id = await accounts.CreateAsync("nguoi.dung", "Người dùng", [Roles.Viewer], "mat-khau-tam-01", false);
            var stamp = (await accounts.GetAsync(id))!.ConcurrencyStamp;
            await accounts.UpdateAsync(id, stamp, "Tên mới", [Roles.Viewer]);
            stamp = (await accounts.GetAsync(id))!.ConcurrencyStamp;
            await accounts.UpdateAsync(id, stamp, "Tên mới", [Roles.Viewer, Roles.DataEntry]);
            stamp = (await accounts.GetAsync(id))!.ConcurrencyStamp;
            await accounts.ResetPasswordAsync(id, stamp, "mat-khau-tam-02");
            stamp = (await accounts.GetAsync(id))!.ConcurrencyStamp;
            await accounts.SetActiveAsync(id, stamp, false);
            stamp = (await accounts.GetAsync(id))!.ConcurrencyStamp;
            await accounts.SetActiveAsync(id, stamp, true);
            stamp = (await accounts.GetAsync(id))!.ConcurrencyStamp;
            await accounts.UnlockAsync(id, stamp);
        }
        await using (var db = database.Context())
        {
            var events = await EventsAsync(db);
            Assert.Equal([AuditActions.UserCreate, AuditActions.UserEdit, AuditActions.UserRoleChange, AuditActions.UserResetPassword,
                AuditActions.UserLock, AuditActions.UserReactivate, AuditActions.UserUnlock], events.Select(x => x.Action).ToArray());
            Assert.All(events, e => Assert.Equal(("u-admin", "quan.tri", AuditOutcomes.Success), (e.UserId, e.UserName, e.Outcome)));
            Assert.All(events, e => Assert.Contains(id, e.Details));
            Assert.All(events, e => Assert.DoesNotContain("mat-khau", e.Details)); // không ghi mật khẩu
            Assert.Contains("\"rolesAdded\":[\"" + Roles.DataEntry + "\"]", events[2].Details);
            Assert.Contains("Tên mới", events[1].Details);
        }

        // Đổi mật khẩu của chính mình: thành công / sai mật khẩu ghi sự kiện của chính người đó.
        await using var self = Provider(database.ConnectionString, new TestCurrentUser(id, "nguoi.dung"));
        await using (var scope = self.CreateAsyncScope())
        {
            var accounts = scope.ServiceProvider.GetRequiredService<UserAdministrationService>();
            await Assert.ThrowsAsync<UserAdministrationException>(() => accounts.ChangeOwnPasswordAsync(id, "sai-mat-khau-99", "mat-khau-moi-0001"));
            await accounts.ChangeOwnPasswordAsync(id, "mat-khau-tam-02", "mat-khau-moi-0001");
        }
        await using (var db = database.Context())
        {
            var events = (await EventsAsync(db)).TakeLast(2).ToList();
            Assert.Equal((AuditActions.AuthPasswordChangeFailed, AuditOutcomes.Failed, id), (events[0].Action, events[0].Outcome, events[0].UserId));
            Assert.Equal((AuditActions.AuthPasswordChange, AuditOutcomes.Success, id), (events[1].Action, events[1].Outcome, events[1].UserId));
            Assert.All(events, e => Assert.DoesNotContain("mat-khau", e.Details));
        }
    }

    private static ServiceProvider Provider(string connectionString, ICurrentUser user)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AnalyzerDbContext>(o => o.UseSqlite(connectionString));
        services.AddAnalyzerIdentityCore();
        services.AddScoped(_ => user);
        services.AddSingleton<IAuditRequestContext>(new TestAudit.FixedRequest());
        services.AddSingleton(TimeProvider.System);
        services.AddScoped<AuditTrail>();
        services.AddScoped<UserAdministrationService>();
        return services.BuildServiceProvider();
    }

    // ---------- Chi tiết và giới hạn tần suất ----------

    [Fact]
    public void SerializeDetails_IsCompactJson_KeepsVietnamese_AndTruncatesWithinLimit()
    {
        Assert.Equal("{}", AuditTrail.SerializeDetails(null));
        Assert.Equal("{\"tenMoi\":\"Đo lường\",\"soO\":3}", AuditTrail.SerializeDetails(new { TenMoi = "Đo lường", SoO = 3, BoQua = (string?)null }));
        var big = new { text = string.Concat(Enumerable.Repeat("Ừ😀", 4000)) };
        var json = AuditTrail.SerializeDetails(big);
        Assert.True(Encoding.UTF8.GetByteCount(json) <= AuditEvent.DetailsMaxBytes);
        using var document = JsonDocument.Parse(json);
        Assert.True(document.RootElement.GetProperty("truncated").GetBoolean());
        Assert.True(document.RootElement.GetProperty("originalBytes").GetInt32() > AuditEvent.DetailsMaxBytes);
        Assert.StartsWith("{\"text\":\"Ừ", document.RootElement.GetProperty("partial").GetString()); // chữ Việt không bị mã hóa \u
    }

    [Fact]
    public void FailureThrottle_Allows30PerMinutePerKey_CountsSuppressed_AndBoundsKeys()
    {
        var clock = new FixedClock(Task026Data.Now);
        var throttle = new AuditFailureThrottle(clock);
        for (var i = 0; i < AuditFailureThrottle.MaxEventsPerWindow; i++)
        {
            Assert.True(throttle.TryEnter("ip:10.0.0.1", out var suppressed));
            Assert.Equal(0, suppressed);
        }
        Assert.False(throttle.TryEnter("ip:10.0.0.1", out _));
        Assert.False(throttle.TryEnter("ip:10.0.0.1", out _));
        Assert.True(throttle.TryEnter("ip:10.0.0.2", out _)); // khóa khác không bị ảnh hưởng
        clock.Now += AuditFailureThrottle.Window;
        Assert.True(throttle.TryEnter("ip:10.0.0.1", out var suppressedBefore));
        Assert.Equal(2, suppressedBefore);

        // Số khóa có chặn trên: đầy thì dọn khóa hết hạn; chưa hết hạn thì dồn vào khóa tràn chung.
        var many = new AuditFailureThrottle(clock);
        for (var i = 0; i < AuditFailureThrottle.MaxKeys + 500; i++) many.TryEnter("k" + i, out _);
        Assert.True(many.KeyCount <= AuditFailureThrottle.MaxKeys + 1);
        clock.Now += AuditFailureThrottle.Window;
        Assert.True(many.TryEnter("moi", out _));
        Assert.True(many.KeyCount <= 2);
    }

    private static async Task<List<string>> StudiesAsync(Task026Database database)
    {
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        return await Task026Data.DumpAsync(connection, "AnalysisStudies");
    }
}
