using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Entities;
using MSA.Analyzer.Infrastructure.Migrations;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Tests.DevFix053;
using MSA.Analyzer.Tests.Task026;
using MSA.Analyzer.Tests.Task031;
using MSA.Analyzer.Tests.Task035;
using MSA.Analyzer.Tests.Task041;

namespace MSA.Analyzer.Tests.Task042;

/// <summary>
/// TASK-042 (QS-41-2, QS-41-4 của QC-TASK-041; <c>TASK-027-remaining-plan.md</c> mục TASK-042): <c>AnalysisStudies</c> không bị
/// <c>UPDATE OR REPLACE</c> đổi Code/Id/rowid sang của Study khác và không bị <c>DELETE</c>, với mọi tổ hợp <c>recursive_triggers</c>/<c>foreign_keys</c>;
/// sửa Study bằng ứng dụng (đổi tên, đổi mã chưa dùng, lưu trữ, nhân bản, lưu worksheet xóa ô) vẫn được; đua sửa mã trùng vẫn ra "Mã nghiên
/// cứu này đang được sử dụng."; đúng 20 trigger sau migrate; nâng cấp CSDL có dữ liệu từ TASK-041 giữ nguyên byte; Down chỉ gỡ 3 trigger.
/// </summary>
public sealed class StudyDeleteAndKeyGuardTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task UpdateOrReplaceKeyOrCode_AndDelete_AreRejected_AndNoTableChanges(bool recursiveTriggers, bool foreignKeys)
    {
        await using var database = await Task026Database.CreateAsync();
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        var seeded = await StudyGuard.SeedAsync(database.Context, connection, "T42M");
        await ReportGuard.SetPragmasAsync(connection, recursiveTriggers, foreignKeys);
        Assert.Equal(RunGuard.ExpectedTriggerNames(), await RunGuard.TriggerNamesAsync(connection));

        // 5 cặp × 15 lệnh UPDATE (Code/Id/rowid) + 2 Study × 4 lệnh đổi khóa của chính nó + 4 lệnh toàn bảng + 19 lệnh DELETE.
        Assert.Equal(106, await StudyGuard.AssertMatrixRejectedAsync(connection, seeded));
        // Ma trận chèn đè của TASK-041 (gồm QS-41-5) vẫn bị chặn trên cùng CSDL.
        Assert.Equal(122, await RunGuard.AssertAllTamperingRejectedAsync(connection, seeded.Runs));

        // Lệnh lỗi trong giao dịch tường minh rồi commit: không để lại thay đổi.
        var before = await RunGuard.SnapshotAsync(connection);
        await using (var transaction = connection.BeginTransaction())
        {
            foreach (var sql in new[]
                     {
                         $"DELETE FROM AnalysisStudies WHERE Id = {ReportGuard.Lit(seeded.NoRunA.Id)}",
                         $"UPDATE OR REPLACE AnalysisStudies SET Code = {ReportGuard.Lit(seeded.NoRunB.Code)} WHERE Id = {ReportGuard.Lit(seeded.NoRunA.Id)}"
                     })
            {
                await using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = sql;
                await Assert.ThrowsAsync<SqliteException>(() => command.ExecuteNonQueryAsync());
            }
            await transaction.CommitAsync();
        }
        RunGuard.AssertSame(before, await RunGuard.SnapshotAsync(connection), "giao dịch tường minh");
        Assert.Equal("ok", await ReportGuard.TextAsync(connection, "PRAGMA integrity_check"));
        Assert.Equal(0, await Task026Data.ScalarAsync(connection, "SELECT COUNT(*) FROM pragma_foreign_key_check"));
    }

    /// <summary>
    /// Ca của QC (QS-41-2, §8): Study chưa có run có cấu hình và dữ liệu đo; <c>UPDATE OR REPLACE</c> Study khác sang mã/rowid của nó, hoặc
    /// <c>DELETE</c> nó, với foreign_keys bật (mặc định của nhiều công cụ) và tắt — không còn mất Study, cấu hình hay số đo.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StudyWithoutRun_KeepsConfigurationAndMeasurements(bool foreignKeys)
    {
        await using var database = await Task026Database.CreateAsync();
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        var seeded = await StudyGuard.SeedAsync(database.Context, connection, "T42Q");
        await ReportGuard.SetPragmasAsync(connection, recursiveTriggers: false, foreignKeys);
        var victim = $"StudyId = {ReportGuard.Lit(seeded.NoRunB.Id)}";
        async Task<(long Studies, long Observations, long Configurations)> Counts() =>
            (await Task026Data.ScalarAsync(connection, $"SELECT COUNT(*) FROM AnalysisStudies WHERE Id = {ReportGuard.Lit(seeded.NoRunB.Id)}"),
             await Task026Data.ScalarAsync(connection, $"SELECT COUNT(*) FROM GrrObservations WHERE {victim}"),
             await Task026Data.ScalarAsync(connection, $"SELECT COUNT(*) FROM StudyConfigurations WHERE {victim}"));
        Assert.Equal((1L, 8L, 1L), await Counts());
        var attacker = $"Id = {ReportGuard.Lit(seeded.NoRunA.Id)}";
        foreach (var (sql, message) in new[]
                 {
                     ($"UPDATE OR REPLACE AnalysisStudies SET Code = {ReportGuard.Lit(seeded.NoRunB.Code)} WHERE {attacker}", AnalysisRunTriggers.StudiesCodeMessage),
                     ($"UPDATE OR REPLACE AnalysisStudies SET Code = {ReportGuard.Lit(seeded.NoRunB.Code.ToLowerInvariant())} WHERE {attacker}", AnalysisRunTriggers.StudiesCodeMessage),
                     ($"UPDATE OR REPLACE AnalysisStudies SET rowid = {seeded.NoRunB.Rowid} WHERE {attacker}", AnalysisRunTriggers.StudyMessage),
                     ($"UPDATE OR REPLACE AnalysisStudies SET Id = {ReportGuard.Lit(seeded.NoRunB.Id)} WHERE {attacker}", AnalysisRunTriggers.StudyMessage),
                     ($"DELETE FROM AnalysisStudies WHERE Id = {ReportGuard.Lit(seeded.NoRunB.Id)}", StudyGuardTriggers.DeleteMessage),
                 })
        {
            var error = await Assert.ThrowsAsync<SqliteException>(() => Task026Data.ExecuteAsync(connection, sql));
            Assert.True(error.Message.Contains(message, StringComparison.Ordinal), $"{sql}: {error.Message}");
            Assert.Equal((1L, 8L, 1L), await Counts());
        }
        // Study có run: DELETE với foreign_keys tắt từng để lại run mồ côi (QS-41-4) — nay bị chặn, run còn gắn Study.
        var error2 = await Assert.ThrowsAsync<SqliteException>(() =>
            Task026Data.ExecuteAsync(connection, $"DELETE FROM AnalysisStudies WHERE Id = {ReportGuard.Lit(seeded.GrrRunA.Id)}"));
        Assert.Contains(StudyGuardTriggers.DeleteMessage, error2.Message);
        Assert.Equal(1, await Task026Data.ScalarAsync(connection, $"SELECT COUNT(*) FROM AnalysisStudies WHERE Id = {ReportGuard.Lit(seeded.GrrRunA.Id)}"));
    }

    /// <summary>
    /// Không chặn UPDATE thường (Không làm của đặc tả): UPDATE giữ nguyên khóa/mã hoặc đổi hoa/thường mã của chính Study, kể cả dạng
    /// <c>UPDATE OR REPLACE</c> và dạng ghi lại mọi cột như lưới sửa của công cụ ngoài, vẫn được ở cả 4 tổ hợp PRAGMA; run không đổi.
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task UpdatesKeepingOwnKeyAndCode_AreNotBlocked(bool recursiveTriggers, bool foreignKeys)
    {
        await using var database = await Task026Database.CreateAsync();
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        var seeded = await StudyGuard.SeedAsync(database.Context, connection, "T42P");
        await ReportGuard.SetPragmasAsync(connection, recursiveTriggers, foreignKeys);
        var grrRuns = await ReportGuard.DumpWithRowidAsync(connection, "GrrAnalysisRuns");
        var arrRuns = await ReportGuard.DumpWithRowidAsync(connection, "ArrAnalysisRuns");
        var observations = await ReportGuard.DumpWithRowidAsync(connection, "GrrObservations");
        foreach (var x in new[] { seeded.GrrRunA, seeded.NoRunA })
        {
            var self = $"Id = {ReportGuard.Lit(x.Id)}";
            foreach (var sql in new[]
                     {
                         $"UPDATE AnalysisStudies SET Code = Code, Name = 'Ghi lại mã' WHERE {self}",
                         $"UPDATE AnalysisStudies SET Code = lower(Code) WHERE {self}",
                         $"UPDATE OR REPLACE AnalysisStudies SET Code = upper(Code), Description = 'sửa' WHERE {self}",
                         $"UPDATE OR REPLACE AnalysisStudies SET Id = Id, rowid = rowid, Code = Code WHERE {self}",
                         $"UPDATE AnalysisStudies SET Code = {ReportGuard.Lit(x.Code + "-MOI")} WHERE {self}",
                         $"UPDATE AnalysisStudies SET Code = {ReportGuard.Lit(x.Code)} WHERE {self}",
                     })
                Assert.True(await Task026Data.ExecuteAsync(connection, sql) == 1, sql);
            Assert.Equal(x.Code, await ReportGuard.TextAsync(connection, $"SELECT Code FROM AnalysisStudies WHERE {self}"));
            Assert.Equal(x.Rowid, await Task026Data.ScalarAsync(connection, $"SELECT rowid FROM AnalysisStudies WHERE {self}"));
        }
        Assert.Equal(6, await Task026Data.ExecuteAsync(connection, "UPDATE AnalysisStudies SET Description = 'toàn bảng', Code = Code"));
        Assert.Equal(grrRuns, await ReportGuard.DumpWithRowidAsync(connection, "GrrAnalysisRuns"));
        Assert.Equal(arrRuns, await ReportGuard.DumpWithRowidAsync(connection, "ArrAnalysisRuns"));
        Assert.Equal(observations, await ReportGuard.DumpWithRowidAsync(connection, "GrrObservations"));
    }

    /// <summary>
    /// Đường sửa Study của ứng dụng trên CSDL có trigger: đổi tên (giữ mã), đổi mã sang mã chưa dùng (Study đã có run), lưu trữ, nhân bản,
    /// lưu worksheet có xóa ô (DELETE bảng con không bị chặn), phân tích lại.
    /// </summary>
    [Fact]
    public async Task ApplicationStudyEdits_StillWork_WithGuards()
    {
        await using var database = await Task031Db.CreateAsync();
        var (grr, token, version) = await database.SeedGrrAsync("T42A-GRR");
        await using (var db = database.Context()) await new GrrWorksheetService(db).AnalyzeAsync(grr, token, version, default);
        await using (var db = database.Context())
        {
            var studies = new StudyService(db);
            // Đổi tên, giữ mã.
            var rename = Task031Db.GrrRequest("T42A-GRR");
            rename.ProcessName = "Tên mới TASK-042";
            await studies.UpdateAsync(grr, rename, (await database.StudyAsync(grr)).Token);
            db.ChangeTracker.Clear();
            Assert.Equal(("T42A-GRR", "Tên mới TASK-042"),
                await db.AnalysisStudies.Where(x => x.Id == grr).Select(x => ValueTuple.Create(x.Code, x.Name)).SingleAsync());
            db.ChangeTracker.Clear();
            // Đổi mã sang mã chưa dùng (khác hoa/thường của chính nó cũng được).
            await studies.UpdateAsync(grr, Task031Db.GrrRequest("T42A-GRR-MOI"), (await database.StudyAsync(grr)).Token);
            db.ChangeTracker.Clear();
            await studies.UpdateAsync(grr, Task031Db.GrrRequest("t42a-grr-moi"), (await database.StudyAsync(grr)).Token);
            db.ChangeTracker.Clear();
        }
        await using (var db = database.Context())
            Assert.Equal("T42A-GRR-MOI", await db.AnalysisStudies.Where(x => x.Id == grr).Select(x => x.Code).SingleAsync());

        // Lưu worksheet có xóa một ô → DELETE GrrObservations (bảng con) vẫn được; phân tích lại tạo run mới.
        Guid copy;
        await using (var db = database.Context())
        {
            copy = await new StudyService(db).DuplicateAsync(grr);
            db.ChangeTracker.Clear();
            var (other, otherToken, _) = await database.SeedGrrAsync("T42A-XOA");
            var service = new GrrWorksheetService(db);
            var (loaded, rows) = await service.LoadAsync(other);
            Assert.Equal(8, rows.Count(r => r.Measurement.HasValue));
            await service.SaveAsync(other, loaded.ConcurrencyToken, rows.Select((r, i) => i == 0 ? r with { Measurement = null } : r).ToList());
            db.ChangeTracker.Clear();
            Assert.Equal(7, await db.GrrObservations.CountAsync(x => x.StudyId == other));
            Assert.NotEqual(otherToken, (await database.StudyAsync(other)).Token);
        }
        await using (var db = database.Context())
        {
            var studies = new StudyService(db);
            await studies.ArchiveAsync(grr, (await database.StudyAsync(grr)).Token);
            db.ChangeTracker.Clear();
            await studies.ArchiveAsync(copy, (await database.StudyAsync(copy)).Token);
        }
        Assert.True((await database.StudyAsync(grr)).Archived);
        Assert.True((await database.StudyAsync(copy)).Archived);
        Assert.Equal((1, 0), await database.RunCountsAsync(grr)); // lưu trữ mềm không đụng run
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        Assert.Equal(RunGuard.ExpectedTriggerNames(), await RunGuard.TriggerNamesAsync(connection));
    }

    /// <summary>
    /// Đua sửa mã: kiểm trước <c>AnyAsync</c> của <c>StudyService.UpdateAsync</c> qua được, người khác đổi mã của Study khác sang đúng mã đó ngay
    /// trước lúc ghi (cùng giao dịch, khác hoa/thường) → trigger <c>TR_AnalysisStudies_NoCodeClash</c> bắt (1811, đúng chữ chỉ mục) → người dùng
    /// vẫn nhận "Mã nghiên cứu này đang được sử dụng."; giao dịch bị bỏ, hai Study giữ mã cũ. Kiểm trước vẫn ra "Mã nghiên cứu 'X' đã tồn tại.".
    /// </summary>
    [Fact]
    public async Task RacingCodeUpdate_StillReportsCodeInUse()
    {
        await using var database = await Task031Db.CreateAsync();
        Guid target, other;
        await using (var db = database.Context())
        {
            target = await new StudyService(db).CreateAsync(Task031Db.GrrRequest("T42R-DICH"));
            other = await new StudyService(db).CreateAsync(Task031Db.GrrRequest("T42R-KHAC"));
        }
        var current = (await database.StudyAsync(target)).Token;
        await using (var db = database.Context())
        {
            var duplicate = await Assert.ThrowsAsync<StudyOperationException>(() =>
                new StudyService(db).UpdateAsync(target, Task031Db.GrrRequest("t42r-khac"), current));
            Assert.Equal("Mã nghiên cứu 'T42R-KHAC' đã tồn tại.", duplicate.Message);
        }
        var racer = new CodeRacer(other);
        var token = (await database.StudyAsync(target)).Token;
        await using (var db = database.Context(racer))
        {
            var error = await Assert.ThrowsAsync<StudyOperationException>(() => new StudyService(db).UpdateAsync(target, Task031Db.GrrRequest("T42R-DUA"), token));
            Assert.Equal("Mã nghiên cứu này đang được sử dụng.", error.Message);
        }
        Assert.True(racer.Updated);
        Assert.Equal(AnalysisRunTriggers.StudiesCodeMessage, racer.Violation!.Message.Split('\'')[1]);
        Assert.Equal(19, racer.Violation.SqliteErrorCode);
        Assert.Equal(1811, racer.Violation.SqliteExtendedErrorCode); // trigger, không phải chỉ mục (2067)
        await using (var db = database.Context())
        {
            Assert.Equal("T42R-DICH", await db.AnalysisStudies.Where(x => x.Id == target).Select(x => x.Code).SingleAsync());
            Assert.Equal("T42R-KHAC", await db.AnalysisStudies.Where(x => x.Id == other).Select(x => x.Code).SingleAsync());
        }
        Assert.Equal(token, (await database.StudyAsync(target)).Token);
    }

    /// <summary>Ngay trước khi EF ghi Study đang sửa có đổi Code, đổi (trong cùng giao dịch) Code của Study <paramref name="other"/> sang mã đó viết thường.</summary>
    private sealed class CodeRacer(Guid other) : SaveChangesInterceptor
    {
        public bool Updated { get; private set; }
        public SqliteException? Violation { get; private set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var context = (AnalyzerDbContext)eventData.Context!;
            var modified = context.ChangeTracker.Entries<AnalysisStudy>()
                .Where(x => x.State == EntityState.Modified && x.Property(p => p.Code).IsModified).Select(x => x.Entity.Code).ToList();
            if (!Updated && modified.Count == 1)
            {
                Updated = true;
                await context.Database.ExecuteSqlRawAsync("UPDATE AnalysisStudies SET Code = {0} WHERE Id = {1}",
                    [modified[0].ToLowerInvariant(), other.ToString().ToUpperInvariant()], cancellationToken);
            }
            return result;
        }

        public override Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
        {
            if (eventData.Exception is DbUpdateException { InnerException: SqliteException e }) Violation ??= e;
            return Task.CompletedTask;
        }
    }

    /// <summary>Sau migrate CSDL mới: tập tên trigger bằng đúng 20 tên (17 của TASK-041 + 3), đúng bảng; migration cuối là TASK-042.</summary>
    [Fact]
    public async Task FreshMigrate_HasExactlyTwentyGuardTriggers()
    {
        await using var database = await Task026Database.CreateAsync();
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        Assert.Equal(20, StudyGuardTriggers.AllGuardNames.Length);
        Assert.Equal(20, StudyGuardTriggers.AllGuardNames.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(RunGuard.ExpectedTriggerNames(), await RunGuard.TriggerNamesAsync(connection));
        Assert.Equal(
            ["TR_AnalysisStudies_NoCodeClash", "TR_AnalysisStudies_NoDelete", "TR_AnalysisStudies_NoKeyChange", "TR_AnalysisStudies_NoReplace", "TR_AnalysisStudies_NoReplaceCode"],
            (await RunGuard.TriggerNamesAsync(connection)).Where(n => n.StartsWith("TR_AnalysisStudies_", StringComparison.Ordinal)));
        Assert.Equal(5, await Task026Data.ScalarAsync(connection, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'trigger' AND tbl_name = 'AnalysisStudies'"));
        foreach (var name in StudyGuardTriggers.NewNames)
            Assert.Equal(1, await Task026Data.ScalarAsync(connection,
                $"SELECT COUNT(*) FROM sqlite_master WHERE type = 'trigger' AND tbl_name = 'AnalysisStudies' AND name = '{name}'"));
        Assert.Contains("BEFORE DELETE ON \"AnalysisStudies\"", await RunGuard.TriggerSqlAsync(connection, StudyGuardTriggers.DeleteGuardName), StringComparison.Ordinal);
        Assert.Contains("BEFORE UPDATE OF \"Code\" ON \"AnalysisStudies\"", await RunGuard.TriggerSqlAsync(connection, StudyGuardTriggers.CodeClashGuardName), StringComparison.Ordinal);
        await using var db = database.Context();
        Assert.Contains(StudyGuardTriggers.MigrationId, await db.Database.GetAppliedMigrationsAsync()); // TASK-044: migration cuối là AddQrLabels (Task044)
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
    }

    [Fact]
    public void TriggerSql_MatchesSpec_AndDownOnlyRemovesOwnTriggers()
    {
        Assert.Equal("Nghiên cứu không được xóa; hãy dùng Lưu trữ trong ứng dụng.", StudyGuardTriggers.DeleteMessage);
        Assert.Equal("UNIQUE constraint failed: AnalysisStudies.Code", AnalysisRunTriggers.StudiesCodeMessage);
        Assert.Equal(
            "CREATE TRIGGER \"TR_AnalysisStudies_NoKeyChange\" BEFORE UPDATE ON \"AnalysisStudies\" WHEN NEW.\"Id\" IS NOT OLD.\"Id\" OR NEW.rowid IS NOT OLD.rowid " +
            $"BEGIN SELECT RAISE(ABORT, '{AnalysisRunTriggers.StudyMessage}'); END;", StudyGuardTriggers.CreateKeyChangeGuard);
        Assert.Equal(
            "CREATE TRIGGER \"TR_AnalysisStudies_NoCodeClash\" BEFORE UPDATE OF \"Code\" ON \"AnalysisStudies\" WHEN NEW.\"Id\" IS OLD.\"Id\" AND NEW.rowid IS OLD.rowid " +
            "AND EXISTS (SELECT 1 FROM \"AnalysisStudies\" WHERE \"Code\" = NEW.\"Code\" COLLATE NOCASE AND \"Id\" IS NOT OLD.\"Id\") " +
            "BEGIN SELECT RAISE(ABORT, 'UNIQUE constraint failed: AnalysisStudies.Code'); END;", StudyGuardTriggers.CreateCodeClashGuard);
        Assert.Equal(
            "CREATE TRIGGER \"TR_AnalysisStudies_NoDelete\" BEFORE DELETE ON \"AnalysisStudies\" BEGIN SELECT RAISE(ABORT, 'Nghiên cứu không được xóa; hãy dùng Lưu trữ trong ứng dụng.'); END;",
            StudyGuardTriggers.CreateDeleteGuard);
        Assert.Equal([StudyGuardTriggers.CreateKeyChangeGuard, StudyGuardTriggers.CreateCodeClashGuard, StudyGuardTriggers.CreateDeleteGuard], StudyGuardTriggers.Up);
        Assert.Equal(StudyGuardTriggers.NewNames.Select(n => $"DROP TRIGGER IF EXISTS \"{n}\";"), StudyGuardTriggers.Down);
        Assert.Empty(StudyGuardTriggers.NewNames.Intersect(AnalysisRunTriggers.AllGuardNames));
        // Chỉ tạo/gỡ trigger: mỗi lệnh Up là một CREATE TRIGGER có thân duy nhất SELECT RAISE(ABORT, …) (không DDL bảng/chỉ mục, không DML).
        Assert.All(StudyGuardTriggers.Up, sql =>
        {
            Assert.StartsWith("CREATE TRIGGER \"TR_AnalysisStudies_", sql, StringComparison.Ordinal);
            Assert.EndsWith("'); END;", sql, StringComparison.Ordinal);
            Assert.Equal(1, System.Text.RegularExpressions.Regex.Count(sql, @"\bBEGIN SELECT RAISE\(ABORT, '"));
            Assert.Equal(1, System.Text.RegularExpressions.Regex.Count(sql, @"\bEND;"));
        });
        Assert.All(StudyGuardTriggers.Down, sql => Assert.StartsWith("DROP TRIGGER IF EXISTS \"TR_AnalysisStudies_", sql, StringComparison.Ordinal));
        // Không trigger trên bảng con (Không làm của đặc tả).
        Assert.All(StudyGuardTriggers.Up, sql => Assert.Contains("ON \"AnalysisStudies\"", sql, StringComparison.Ordinal));
    }

    /// <summary>
    /// Nâng cấp từ CSDL ở <c>accept/TASK-041</c> (migration cuối <c>AnalysisRunAppendOnlyGuard</c>, 17 trigger) có dữ liệu (Study có/không run,
    /// dữ liệu đo, báo cáo, kiểm toán): migration chờ duy nhất là TASK-042; mười bảng dữ liệu giữ nguyên byte (cả rowid, kiểu lưu); đủ 20
    /// trigger; ma trận bị chặn. Down (bản sao) về TASK-041: đúng 17 trigger, dữ liệu giữ nguyên; ở trạng thái đó DELETE Study chưa run và
    /// <c>UPDATE OR REPLACE</c> trùng mã lại xóa Study cùng dữ liệu đo (đối chứng: trigger mới là thứ chặn).
    /// </summary>
    [Fact]
    public async Task Upgrade_FromTask041Database_KeepsAllData_AddsThreeTriggers_AndDownRestoresTask041Triggers()
    {
        await using var database = new Task026Database();
        Directory.CreateDirectory(database.Directory);
        await using (var db = database.Context()) await db.GetService<IMigrator>().MigrateAsync(AnalysisRunTriggers.MigrationId);
        await using var seedDatabase = await Task026Database.CreateAsync();
        await using var seedConnection = new SqliteConnection(seedDatabase.ConnectionString);
        await seedConnection.OpenAsync();
        var seeded = await StudyGuard.SeedAsync(seedDatabase.Context, seedConnection, "T42U");
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        await LegacySchema.CopyIntersectingAsync(seedDatabase.FilePath, connection);
        var previousTriggers = await RunGuard.TriggerNamesAsync(connection);
        Assert.Equal([.. AnalysisRunTriggers.AllGuardNames.Order(StringComparer.Ordinal)], previousTriggers);
        var before = await RunGuard.SnapshotAsync(connection);
        Assert.True(before["AnalysisStudies"].Count == 6 && before["GrrObservations"].Count == 32 && before["GrrAnalysisRuns"].Count == 3 &&
                    before["ArrAnalysisRuns"].Count == 2 && before["ReportRecords"].Count == 1 && before["AuditEvents"].Count > 0,
            "dữ liệu cũ: " + string.Join(", ", before.Select(t => $"{t.Key}={t.Value.Count}")));
        Assert.Equal((await RunGuard.SnapshotAsync(seedConnection))["GrrObservations"].Count, before["GrrObservations"].Count);
        // Rowid/Code lấy lại trên CSDL đích (chép theo cột, không chép rowid).
        seeded = seeded with
        {
            GrrRunA = await StudyGuard.InfoAsync(connection, seeded.GrrRunA.Name, seeded.GrrRunA.Id),
            GrrRunB = await StudyGuard.InfoAsync(connection, seeded.GrrRunB.Name, seeded.GrrRunB.Id),
            ArrRun = await StudyGuard.InfoAsync(connection, seeded.ArrRun.Name, seeded.ArrRun.Id),
            NoRunA = await StudyGuard.InfoAsync(connection, seeded.NoRunA.Name, seeded.NoRunA.Id),
            NoRunB = await StudyGuard.InfoAsync(connection, seeded.NoRunB.Name, seeded.NoRunB.Id)
        };

        await using (var db = database.Context())
        {
            Assert.Equal([StudyGuardTriggers.MigrationId, QrLabelTriggers.MigrationId], await db.Database.GetPendingMigrationsAsync()); // TASK-044 thêm AddQrLabels
            await db.Database.MigrateAsync();
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        }
        Assert.Equal(RunGuard.ExpectedTriggerNames(), await RunGuard.TriggerNamesAsync(connection));
        RunGuard.AssertSame(before, await RunGuard.SnapshotAsync(connection), "nâng cấp");
        Assert.Equal("ok", await ReportGuard.TextAsync(connection, "PRAGMA integrity_check"));
        Assert.Equal(0, await Task026Data.ScalarAsync(connection, "SELECT COUNT(*) FROM pragma_foreign_key_check"));
        await ReportGuard.SetPragmasAsync(connection, recursiveTriggers: false, foreignKeys: true);
        Assert.Equal(106, await StudyGuard.AssertMatrixRejectedAsync(connection, seeded));

        var downCopy = Path.Combine(database.Directory, "down.db");
        await using (var copy = new SqliteConnection($"Data Source={downCopy};Pooling=False"))
        {
            await copy.OpenAsync();
            connection.BackupDatabase(copy);
        }
        await using (var db = new AnalyzerDbContext(new DbContextOptionsBuilder<AnalyzerDbContext>().UseSqlite($"Data Source={downCopy};Pooling=False").Options))
            await db.GetService<IMigrator>().MigrateAsync(AnalysisRunTriggers.MigrationId);
        await using (var down = new SqliteConnection($"Data Source={downCopy};Pooling=False"))
        {
            await down.OpenAsync();
            Assert.Equal(previousTriggers, await RunGuard.TriggerNamesAsync(down));
            RunGuard.AssertSame(before, await RunGuard.SnapshotAsync(down), "Down");
            await ReportGuard.SetPragmasAsync(down, recursiveTriggers: false, foreignKeys: true);
            var b = ReportGuard.Lit(seeded.NoRunB.Id);
            Assert.Equal(1, await Task026Data.ExecuteAsync(down,
                $"UPDATE OR REPLACE AnalysisStudies SET Code = {ReportGuard.Lit(seeded.NoRunB.Code)} WHERE Id = {ReportGuard.Lit(seeded.NoRunA.Id)}"));
            Assert.Equal(0, await Task026Data.ScalarAsync(down, $"SELECT COUNT(*) FROM AnalysisStudies WHERE Id = {b}"));
            Assert.Equal(0, await Task026Data.ScalarAsync(down, $"SELECT COUNT(*) FROM GrrObservations WHERE StudyId = {b}"));
            Assert.Equal(1, await Task026Data.ExecuteAsync(down, $"DELETE FROM AnalysisStudies WHERE Id = {ReportGuard.Lit(seeded.NoRunA.Id)}"));
            Assert.Equal(0, await Task026Data.ScalarAsync(down, $"SELECT COUNT(*) FROM GrrObservations WHERE StudyId = {ReportGuard.Lit(seeded.NoRunA.Id)}"));
        }
        SqliteConnection.ClearAllPools();
    }

    /// <summary>Sau Down TASK-042 rồi migrate lại (bản sao): đúng 20 trigger, dữ liệu không đổi (Up chạy lại được trên CSDL đã có dữ liệu).</summary>
    [Fact]
    public async Task DownThenUp_OnCopy_RestoresTwentyTriggers_DataUnchanged()
    {
        await using var database = await Task026Database.CreateAsync();
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        await StudyGuard.SeedAsync(database.Context, connection, "T42D");
        var before = await RunGuard.SnapshotAsync(connection);
        await using (var db = database.Context()) await db.GetService<IMigrator>().MigrateAsync(AnalysisRunTriggers.MigrationId);
        Assert.Equal([.. AnalysisRunTriggers.AllGuardNames.Order(StringComparer.Ordinal)], await RunGuard.TriggerNamesAsync(connection));
        await using (var db = database.Context()) await db.Database.MigrateAsync();
        Assert.Equal(RunGuard.ExpectedTriggerNames(), await RunGuard.TriggerNamesAsync(connection));
        RunGuard.AssertSame(before, await RunGuard.SnapshotAsync(connection), "Down rồi Up");
    }
}
