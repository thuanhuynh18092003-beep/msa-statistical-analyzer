using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Migrations;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Tests.Task031;
using MSA.Backup;

namespace MSA.Analyzer.Tests.Task032;

/// <summary>
/// TASK-032 (ADR-004 §4.7, PO-T3, PO-T7): công cụ <c>tools/MSA.Backup</c> — sao lưu trực tuyến khi đang ghi, kiểm tra <c>integrity_check</c>,
/// SHA-256, nhật ký, xoay vòng, khôi phục an toàn, dòng lệnh.
/// </summary>
public sealed class BackupToolTests
{
    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now.ToUniversalTime();
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.CreateCustomTimeZone("T032", now.Offset, "T032", "T032");
    }

    private static readonly DateTimeOffset Now = new(2026, 12, 21, 10, 0, 0, TimeSpan.FromHours(7));

    private static AnalyzerDbContext Context(string database) =>
        new(new DbContextOptionsBuilder<AnalyzerDbContext>().UseSqlite($"Data Source={database};Pooling=False").Options);

    private static async Task<string> CreateDatabaseAsync(Task032Support.TempDir temp, int studies)
    {
        var database = temp.Combine("data", "msa-analyzer.db");
        Directory.CreateDirectory(Path.GetDirectoryName(database)!);
        await using var db = Context(database);
        await db.Database.MigrateAsync();
        for (var i = 0; i < studies; i++) await new StudyService(db).CreateAsync(Task031Db.GrrRequest($"BK-{i}"));
        return database;
    }

    private static int Cli(out string output, out string error, params string[] args)
    {
        using var o = new StringWriter();
        using var e = new StringWriter();
        var code = BackupCli.Run(args, o, e);
        (output, error) = (o.ToString(), e.ToString());
        return code;
    }

    // Lỗi thật gặp khi chạy lặp (21/12/2026): sao lưu lúc có người ghi nhận 261 (SQLITE_BUSY_RECOVERY) và thất bại ngay vì chỉ thử lại khi mã = 5/6.
    [Theory]
    [InlineData(5, true)]
    [InlineData(6, true)]
    [InlineData(261, true)]  // SQLITE_BUSY_RECOVERY
    [InlineData(517, true)]  // SQLITE_BUSY_SNAPSHOT
    [InlineData(773, true)]  // SQLITE_BUSY_TIMEOUT
    [InlineData(262, true)]  // SQLITE_LOCKED_SHAREDCACHE
    [InlineData(1, false)]
    [InlineData(11, false)]  // SQLITE_CORRUPT
    [InlineData(14, false)]  // SQLITE_CANTOPEN
    [InlineData(266, false)] // SQLITE_IOERR_READ
    public void IsBusy_RetriesBusyAndLocked_IncludingExtendedCodes(int code, bool expected) =>
        Assert.Equal(expected, SqliteBackupTool.IsBusy(code));

    [Fact]
    public async Task Backup_CreatesVerifiedCopy_WithShaSidecar_AndJournal()
    {
        using var temp = new Task032Support.TempDir();
        var database = await CreateDatabaseAsync(temp, 3);
        var target = temp.Combine("backup");
        var result = SqliteBackupTool.Backup(database, target, BackupKind.Daily, time: new FixedTime(Now));

        Assert.True(result.Success, result.Error);
        Assert.Equal(Path.Combine(target, "msa-analyzer_daily_20261221_100000.db"), result.FilePath);
        Assert.Equal("ok", result.Verification!.IntegrityCheck);
        Assert.Equal(0, result.Verification.ForeignKeyViolations);
        Assert.Equal(3, result.Verification.Counts["AnalysisStudies"]);
        Assert.Equal(0, result.Verification.Counts["GrrAnalysisRuns"]);
        Assert.StartsWith("2026", result.Verification.LastMigration);
        Assert.Equal(SqliteBackupTool.Sha256(result.FilePath!), result.Sha256);
        Assert.Equal(new FileInfo(result.FilePath!).Length, result.SizeBytes);
        Assert.Equal($"{result.Sha256}  msa-analyzer_daily_20261221_100000.db\n", await File.ReadAllTextAsync(result.FilePath + ".sha256"));
        // Không còn tệp tạm/-wal/-shm cạnh bản sao.
        Assert.Equal(new[] { "backup-log.txt", "msa-analyzer_daily_20261221_100000.db", "msa-analyzer_daily_20261221_100000.db.sha256" },
            Directory.GetFiles(target).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray());
        var journal = await File.ReadAllLinesAsync(Path.Combine(target, SqliteBackupTool.JournalFileName));
        Assert.StartsWith("# Nhật ký sao lưu MSA", journal[0]);
        var columns = journal[1].Split('\t');
        Assert.Equal(new[] { "2026-12-21T10:00:00+07:00", "OK", "daily", "msa-analyzer_daily_20261221_100000.db" }, columns[..4]);
        Assert.Equal(result.Sha256, columns[5]);
        Assert.Equal("ok", columns[6]);
        Assert.Equal("AnalysisStudies=3;GrrAnalysisRuns=0;ArrAnalysisRuns=0;ReportRecords=0", columns[9]);
        // Bản sao giữ chế độ WAL như CSDL gốc (byte 18–19 của header = 2).
        var header = new byte[20];
        await using (var stream = File.OpenRead(result.FilePath!)) await stream.ReadExactlyAsync(header);
        Assert.Equal(2, header[18]);
        // Nguồn không đổi dữ liệu.
        await using var check = Context(database);
        Assert.Equal(3, await check.AnalysisStudies.CountAsync());
    }

    /// <summary>ADR-004 §4.7, tiêu chí TASK-032: bản sao đạt <c>integrity_check=ok</c> trong khi ứng dụng (qua cổng ghi) đang ghi liên tục.</summary>
    [Fact]
    public async Task Backup_WhileWritesAreRunning_IsConsistent_AndWritersSeeNoErrors()
    {
        using var temp = new Task032Support.TempDir();
        var database = await CreateDatabaseAsync(temp, 20);
        var stop = new CancellationTokenSource();
        var written = 0;
        var errors = new List<Exception>();
        var writers = Enumerable.Range(0, 3).Select(w => OtherUser.Start(async () =>
        {
            var n = 0;
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    await using var db = new AnalyzerDbContext(new DbContextOptionsBuilder<AnalyzerDbContext>()
                        .UseSqlite($"Data Source={database};Default Timeout=30").Options);
                    await new StudyService(db).CreateAsync(Task031Db.GrrRequest($"W{w}-{n++}"));
                    Interlocked.Increment(ref written);
                }
                catch (Exception e)
                {
                    lock (errors) errors.Add(e);
                }
            }
        })).ToArray();
        while (Volatile.Read(ref written) < 30) await Task.Delay(10);
        var before = Volatile.Read(ref written);

        // Ít nhất 3 bản; tiếp tục (tối đa 50) tới khi có ghi hoàn tất trong lúc sao lưu — không phụ thuộc tốc độ tương đối của máy.
        var results = new List<BackupResult>();
        while (results.Count < 3 || (Volatile.Read(ref written) == before && results.Count < 50))
            results.Add(await Task.Run(() => SqliteBackupTool.Backup(database, temp.Combine("backup"), BackupKind.Intraday, keep: 100)));
        var after = Volatile.Read(ref written);
        stop.Cancel();
        await Task.WhenAll(writers);

        Assert.Empty(errors);
        Assert.True(after > before, "Phải có ghi trong lúc sao lưu.");
        foreach (var result in results)
        {
            Assert.True(result.Success, result.Error);
            Assert.Equal("ok", result.Verification!.IntegrityCheck);
            Assert.Equal(0, result.Verification.ForeignKeyViolations);
            var studies = result.Verification.Counts["AnalysisStudies"];
            // Bộ đếm tăng sau khi commit, nên trần cộng thêm số người ghi (3) đang ở giữa commit và tăng bộ đếm.
            Assert.InRange(studies, 20 + before, 20 + after + 3);
            // Ảnh nhất quán: mỗi Study có đủ cấu hình (không có Study "nửa chừng").
            await using var copy = Context(result.FilePath!);
            Assert.Equal(studies, await copy.StudyConfigurations.CountAsync());
        }
        SqliteConnection.ClearAllPools();
    }

    [Fact]
    public async Task Backup_MissingSource_FailsWithoutCreatingFiles_Exit3()
    {
        using var temp = new Task032Support.TempDir();
        var missing = temp.Combine("data", "khong-co.db");
        var target = temp.Combine("backup");
        Assert.Equal(BackupCli.Failed, Cli(out _, out var error, "backup", "--database", missing, "--target", target));
        Assert.Contains("Không thấy tệp CSDL nguồn", error);
        Assert.False(File.Exists(missing));
        Assert.False(Directory.Exists(Path.GetDirectoryName(missing)));
        await Task.CompletedTask;
    }

    /// <summary>CSDL có trang mồ côi (xóa mục chỉ mục khỏi <c>sqlite_master</c>): truy vấn chạy bình thường, chỉ <c>integrity_check</c> báo lỗi.</summary>
    private static async Task CreateOrphanPagesDatabaseAsync(string database)
    {
        await using (var c = new SqliteConnection($"Data Source={database};Pooling=False"))
        {
            await c.OpenAsync();
            await using var cmd = c.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE t(x TEXT); CREATE INDEX ix ON t(x);
                WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 3000) INSERT INTO t SELECT printf('%040d', i) FROM n;
                PRAGMA writable_schema = ON; DELETE FROM sqlite_master WHERE name = 'ix'; PRAGMA writable_schema = OFF;
                """;
            await cmd.ExecuteNonQueryAsync();
        }
        SqliteConnection.ClearAllPools();
    }

    /// <summary>
    /// Hỏng "êm" (mutation M28): trang mồ côi sau khi xóa mục chỉ mục khỏi <c>sqlite_master</c> — mọi truy vấn vẫn chạy, chỉ
    /// <c>integrity_check</c> báo lỗi. Bản sao phải bị coi là không hợp lệ chỉ nhờ <c>integrity_check</c>.
    /// </summary>
    [Fact]
    public async Task IntegrityCheckFailure_WithoutQueryErrors_IsInvalid()
    {
        using var temp = new Task032Support.TempDir();
        var database = temp.Combine("orphan.db");
        await CreateOrphanPagesDatabaseAsync(database);

        var verification = SqliteBackupTool.Verify(database);
        Assert.Null(verification.Error);
        Assert.Equal(0, verification.ForeignKeyViolations);
        Assert.NotEqual("ok", verification.IntegrityCheck);
        Assert.Contains("never used", verification.IntegrityCheck);
        Assert.False(verification.IsValid);
        var target = temp.Combine("backup");
        Assert.Equal(BackupCli.Invalid, Cli(out _, out var error, "backup", "--database", database, "--target", target));
        Assert.Contains("never used", error);
        Assert.Single(Directory.GetFiles(target, "*.db.invalid"));
        Assert.Equal(BackupCli.Invalid, Cli(out _, out _, "verify", "--file", database));
    }

    /// <summary>Vi phạm khóa ngoại (mutation M29): <c>integrity_check=ok</c> nhưng <c>foreign_key_check</c> có dòng → không hợp lệ.</summary>
    [Fact]
    public async Task ForeignKeyViolation_WithIntegrityOk_IsInvalid()
    {
        using var temp = new Task032Support.TempDir();
        var database = temp.Combine("fk.db");
        await using (var c = new SqliteConnection($"Data Source={database};Pooling=False;Foreign Keys=False"))
        {
            await c.OpenAsync();
            await using var cmd = c.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE parent(id INTEGER PRIMARY KEY); CREATE TABLE child(id INTEGER PRIMARY KEY, parent_id INTEGER REFERENCES parent(id));
                INSERT INTO parent VALUES (1); INSERT INTO child VALUES (1, 1), (2, 99);
                """;
            await cmd.ExecuteNonQueryAsync();
        }
        SqliteConnection.ClearAllPools();

        var verification = SqliteBackupTool.Verify(database);
        Assert.Null(verification.Error);
        Assert.Equal("ok", verification.IntegrityCheck);
        Assert.Equal(1, verification.ForeignKeyViolations);
        Assert.False(verification.IsValid);
        Assert.Equal(BackupCli.Invalid, Cli(out _, out var error, "backup", "--database", database, "--target", temp.Combine("backup")));
        Assert.Contains("foreign_key_check=1", error);
    }

    /// <summary>Bản sao hỏng (trang dữ liệu bị ghi đè) bị phát hiện: đổi tên <c>.invalid</c>, nhật ký LOI, mã thoát 1, không xoay vòng.</summary>
    [Fact]
    public async Task CorruptSource_ProducesInvalidCopy_Exit1_AndKeepsOldBackups()
    {
        using var temp = new Task032Support.TempDir();
        var database = await CreateDatabaseAsync(temp, 200);
        await using (var c = new SqliteConnection($"Data Source={database};Pooling=False"))
        {
            await c.OpenAsync();
            await using var cmd = c.CreateCommand();
            cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE); PRAGMA journal_mode=DELETE;";
            await cmd.ExecuteNonQueryAsync();
        }
        var target = Directory.CreateDirectory(temp.Combine("backup")).FullName;
        var old = Path.Combine(target, "msa-analyzer_daily_20200101_000000.db");
        await File.WriteAllTextAsync(old, "bản cũ");
        // Ghi đè giữa tệp (không chạm trang 1): integrity_check phải báo lỗi.
        var length = new FileInfo(database).Length;
        Assert.True(length > 16 * 4096, $"CSDL thử quá nhỏ ({length} B).");
        await using (var stream = new FileStream(database, FileMode.Open, FileAccess.Write))
        {
            stream.Seek(length / 2 / 4096 * 4096, SeekOrigin.Begin);
            stream.Write(Enumerable.Repeat((byte)0x5A, 3 * 4096).ToArray());
        }

        Assert.False(SqliteBackupTool.Verify(database).IsValid);
        Assert.Equal(BackupCli.Invalid, Cli(out _, out var error, "backup", "--database", database, "--target", target, "--keep", "1"));
        Assert.Contains("Bản sao không hợp lệ", error);
        var invalid = Assert.Single(Directory.GetFiles(target, "*.invalid"));
        Assert.EndsWith(".db.invalid", invalid);
        Assert.True(File.Exists(old), "Không được xoay vòng khi bản sao mới không hợp lệ.");
        Assert.Empty(Directory.GetFiles(target, "*.sha256"));
        var journal = await File.ReadAllLinesAsync(Path.Combine(target, SqliteBackupTool.JournalFileName));
        Assert.Equal("LOI", journal[^1].Split('\t')[1]);
        // TASK-044 (OBS-44-1): integrity_check nhiều dòng (CSDL hỏng nhiều trang) vẫn ghi trên đúng một dòng 12 cột.
        Assert.All(journal.Where(l => !l.StartsWith('#')), l => Assert.Equal(12, l.Split('\t').Length));
    }

    [Fact]
    public void Prune_KeepsNewestPerKind_IntradayByDays_AndNeverTouchesOtherFiles()
    {
        using var temp = new Task032Support.TempDir();
        var dir = Directory.CreateDirectory(temp.Combine("backup")).FullName;
        string Make(string name)
        {
            var path = Path.Combine(dir, name);
            File.WriteAllText(path, "x");
            File.WriteAllText(path + ".sha256", "x");
            return path;
        }
        var daily = Enumerable.Range(1, 16).Select(d => Make($"msa-analyzer_daily_202612{d:00}_233000.db")).ToArray();
        var sameSecond = Make("msa-analyzer_daily_20261216_233000_2.db");
        var intraday = new[] { "20261214_100000", "20261215_100000", "20261215_140000", "20261220_220000", "20261221_100000" }
            .Select(s => Make($"msa-analyzer_intraday_{s}.db")).ToArray();
        var others = new[]
        {
            Make("msa-analyzer_weekly_20200101_000000.db"), Make("khac_daily_20200101_000000.db"),
            Make("msa-analyzer_daily_20200101_000000.db.invalid"), Make("ghi-chu.txt")
        };

        var deletedDaily = SqliteBackupTool.Prune(dir, "msa-analyzer", BackupKind.Daily, 14, Now);
        // 17 bản hằng ngày → giữ 14 mới nhất (bản _2 cùng giây với 16/12 xếp mới hơn).
        Assert.Equal(daily[..3].Order().ToArray(), deletedDaily.Order().ToArray());
        Assert.True(File.Exists(sameSecond));
        Assert.All(deletedDaily, d => Assert.False(File.Exists(d + ".sha256")));

        // Bản trong ngày: giữ 7 ngày (15/12–21/12), xóa 14/12.
        var deletedIntraday = SqliteBackupTool.Prune(dir, "msa-analyzer", BackupKind.Intraday, 7, Now);
        Assert.Equal(new[] { intraday[0] }, deletedIntraday);
        Assert.All(intraday[1..], f => Assert.True(File.Exists(f)));
        Assert.All(others, f => Assert.True(File.Exists(f), f));

        // Bản vừa tạo không bao giờ bị xóa, kể cả khi số giữ lại nhỏ.
        var deleted = SqliteBackupTool.Prune(dir, "msa-analyzer", BackupKind.Weekly, 1, Now, keepPath: others[0]);
        Assert.Empty(deleted);
        Assert.Throws<ArgumentOutOfRangeException>(() => SqliteBackupTool.Prune(dir, "msa-analyzer", BackupKind.Daily, 0, Now));
        Assert.Equal(5, SqliteBackupTool.DefaultKeep(BackupKind.PreDeploy));
        Assert.Equal(12, SqliteBackupTool.DefaultKeep(BackupKind.Monthly));
        Assert.Equal(8, SqliteBackupTool.DefaultKeep(BackupKind.Weekly));
        Assert.Equal(14, SqliteBackupTool.DefaultKeep(BackupKind.Daily));
        Assert.Equal(7, SqliteBackupTool.DefaultKeep(BackupKind.Intraday));
    }

    [Fact]
    public async Task Backup_WithKeep_RotatesSameKind_AndWarnsWhenRowCountDecreases()
    {
        using var temp = new Task032Support.TempDir();
        var database = await CreateDatabaseAsync(temp, 3);
        var target = temp.Combine("backup");
        var first = SqliteBackupTool.Backup(database, target, BackupKind.PreDeploy, keep: 2, time: new FixedTime(Now));
        var second = SqliteBackupTool.Backup(database, target, BackupKind.PreDeploy, keep: 2, time: new FixedTime(Now));
        Assert.Null(second.Warning);
        Assert.EndsWith("_predeploy_20261221_100000_2.db", second.FilePath);
        await using (var c = new SqliteConnection($"Data Source={database};Pooling=False"))
        {
            await c.OpenAsync();
            await using var cmd = c.CreateCommand();
            // TASK-042: DELETE Study bị TR_AnalysisStudies_NoDelete chặn. Mô phỏng mất dòng (cảnh báo của MSA.Backup dành cho ca này, ví dụ người có
            // quyền ghi tệp gỡ trigger) bằng cách tạm gỡ trigger rồi dựng lại ngay trong cùng giao dịch — chỉ trong test (tiền lệ AuditHttpTests, TASK-041).
            cmd.CommandText = "BEGIN; " + $"DROP TRIGGER \"{StudyGuardTriggers.DeleteGuardName}\"; " +
                              "DELETE FROM StudyConfigurations WHERE StudyId IN (SELECT Id FROM AnalysisStudies WHERE Code LIKE '%BK-0%'); " +
                              "DELETE FROM AnalysisStudies WHERE Code LIKE '%BK-0%'; " + StudyGuardTriggers.CreateDeleteGuard + " COMMIT;";
            Assert.True(await cmd.ExecuteNonQueryAsync() > 0);
            cmd.CommandText = $"SELECT COUNT(*) FROM sqlite_master WHERE type = 'trigger' AND name = '{StudyGuardTriggers.DeleteGuardName}'";
            Assert.Equal(1L, (long)(await cmd.ExecuteScalarAsync())!); // trigger đã dựng lại
        }
        var third = SqliteBackupTool.Backup(database, target, BackupKind.PreDeploy, keep: 2, time: new FixedTime(Now.AddMinutes(1)));
        Assert.True(third.Success);
        Assert.Contains("số dòng giảm so với bản sao trước", third.Warning);
        Assert.Contains("AnalysisStudies 3 → 2", third.Warning);
        Assert.Equal(new[] { first.FilePath! }, third.Pruned);
        Assert.Equal(2, Directory.GetFiles(target, "*_predeploy_*.db").Length);
    }

    [Fact]
    public async Task Checkpoint_TruncatesWal_AfterBackup()
    {
        using var temp = new Task032Support.TempDir();
        var database = await CreateDatabaseAsync(temp, 5);
        await using (var hold = new SqliteConnection($"Data Source={database};Pooling=False"))
        {
            // Giữ một kết nối để WAL không bị checkpoint/xóa khi đóng kết nối ghi cuối.
            await hold.OpenAsync();
            await using (var read = hold.CreateCommand()) { read.CommandText = "SELECT COUNT(*) FROM sqlite_master"; await read.ExecuteScalarAsync(); }
            await using (var db = Context(database)) await new StudyService(db).CreateAsync(Task031Db.GrrRequest("BK-WAL"));
            Assert.True(new FileInfo(database + "-wal").Length > 0);
            Assert.Equal(BackupCli.Ok, Cli(out var output, out _, "backup", "--database", database, "--target", temp.Combine("b"), "--checkpoint"));
            Assert.Contains("Checkpoint: busy=0", output);
            Assert.Equal(0, new FileInfo(database + "-wal").Length);
        }
    }

    [Fact]
    public async Task Restore_RefusesWhileDatabaseOpen_ThenRestores_KeepingPreviousFiles()
    {
        using var temp = new Task032Support.TempDir();
        var database = await CreateDatabaseAsync(temp, 4);
        var backup = SqliteBackupTool.Backup(database, temp.Combine("backup"), BackupKind.Daily, time: new FixedTime(Now));
        Assert.True(backup.Success);
        await using (var db = Context(database)) await new StudyService(db).CreateAsync(Task031Db.GrrRequest("BK-SAU"));
        var currentSha = SqliteBackupTool.Sha256(database);

        // Ứng dụng còn mở CSDL → từ chối, không đổi gì.
        await using (var open = new SqliteConnection($"Data Source={database}"))
        {
            await open.OpenAsync();
            Assert.Equal(BackupCli.Failed, Cli(out _, out var error, "restore", "--backup", backup.FilePath!, "--database", database));
            Assert.Contains("CSDL đang được mở bởi tiến trình khác", error);
        }
        SqliteConnection.ClearAllPools();
        Assert.Equal(currentSha, SqliteBackupTool.Sha256(database));
        Assert.Empty(Directory.GetDirectories(Path.GetDirectoryName(database)!, "_before_restore_*"));
        Assert.False(File.Exists(database + ".restoring"));

        Assert.Equal(BackupCli.Ok, Cli(out var output, out _, "restore", "--backup", backup.FilePath!, "--database", database));
        Assert.Contains("CSDL trước khôi phục được giữ tại", output);
        var kept = Assert.Single(Directory.GetDirectories(Path.GetDirectoryName(database)!, "_before_restore_*"));
        Assert.Equal(currentSha, SqliteBackupTool.Sha256(Path.Combine(kept, "msa-analyzer.db")));
        await using (var db = Context(database))
        {
            Assert.Equal(4, await db.AnalysisStudies.CountAsync());
            Assert.False(await db.AnalysisStudies.AnyAsync(x => x.Code == "BK-SAU"));
        }
        await using (var c = new SqliteConnection($"Data Source={database};Pooling=False"))
        {
            await c.OpenAsync();
            await using var cmd = c.CreateCommand();
            cmd.CommandText = "PRAGMA journal_mode";
            Assert.Equal("wal", (string?)await cmd.ExecuteScalarAsync());
        }
        // Bản sao không bị sửa khi khôi phục.
        Assert.Equal(backup.Sha256, SqliteBackupTool.Sha256(backup.FilePath!));
        SqliteConnection.ClearAllPools();
    }

    /// <summary>
    /// Mutation M36: bản sao không hợp lệ (không có tệp .sha256 để chặn sớm) phải bị từ chối <b>trước</b> khi đụng tới CSDL đích —
    /// CSDL đích giữ nguyên byte, không có thư mục <c>_before_restore_*</c>, không còn tệp tạm.
    /// </summary>
    [Fact]
    public async Task Restore_InvalidBackup_IsRefusedBeforeTouchingTarget()
    {
        using var temp = new Task032Support.TempDir();
        var database = await CreateDatabaseAsync(temp, 3);
        SqliteConnection.ClearAllPools();
        var before = SqliteBackupTool.Sha256(database);
        var invalid = temp.Combine("orphan-backup.db");
        await CreateOrphanPagesDatabaseAsync(invalid);

        // DEV-FIX-032A (SR-032-04): thiếu .sha256 bị từ chối trước tiên; cho phép thiếu để kiểm đúng lớp chặn bản sao không hợp lệ.
        Assert.Equal(BackupCli.Invalid, Cli(out _, out var error, "restore", "--backup", invalid, "--database", database, "--allow-missing-sha256"));
        Assert.Contains("Bản sao không hợp lệ", error);
        Assert.Equal(before, SqliteBackupTool.Sha256(database));
        var directory = Path.GetDirectoryName(database)!;
        Assert.Empty(Directory.GetDirectories(directory, "_before_restore_*"));
        Assert.Empty(Directory.GetFiles(directory, "*.restoring*"));
        Assert.True(SqliteBackupTool.Verify(database).IsValid);
    }

    [Fact]
    public async Task Restore_RejectsShaMismatch_AndMissingBackup()
    {
        using var temp = new Task032Support.TempDir();
        var database = await CreateDatabaseAsync(temp, 1);
        var backup = SqliteBackupTool.Backup(database, temp.Combine("backup"), BackupKind.Daily);
        await File.WriteAllTextAsync(backup.FilePath + ".sha256", new string('0', 64) + "  x.db\n");
        var target = temp.Combine("restore", "r.db");
        Assert.Equal(BackupCli.Failed, Cli(out _, out var error, "restore", "--backup", backup.FilePath!, "--database", target));
        Assert.Contains("SHA-256 của bản sao", error);
        Assert.False(File.Exists(target));
        Assert.Equal(BackupCli.Failed, Cli(out _, out error, "restore", "--backup", temp.Combine("khong-co.db"), "--database", target));
        Assert.Contains("Không thấy bản sao", error);
    }

    [Fact]
    public async Task Cli_Usage_AndVerify()
    {
        Assert.Equal(BackupCli.Usage, Cli(out var help, out _));
        Assert.Contains("MSA.Backup", help);
        Assert.Equal(BackupCli.Ok, Cli(out _, out _, "--help"));
        Assert.Equal(BackupCli.Usage, Cli(out _, out var error, "xoa"));
        Assert.Contains("Lệnh không hợp lệ", error);
        Assert.Equal(BackupCli.Usage, Cli(out _, out error, "backup", "--database", "a.db", "--target", "b", "--kind", "hourly"));
        Assert.Contains("--kind 'hourly' không hợp lệ", error);
        Assert.Equal(BackupCli.Usage, Cli(out _, out error, "backup", "--database", "a.db", "--target", "b", "--keep", "0"));
        Assert.Equal(BackupCli.Usage, Cli(out _, out error, "backup", "--database", "a.db"));
        Assert.Contains("Thiếu --target", error);
        Assert.Equal(BackupCli.Usage, Cli(out _, out error, "verify", "--file", "a.db", "--force"));
        Assert.Contains("Tham số không hỗ trợ", error);
        Assert.Equal(BackupCli.Usage, Cli(out _, out error, "verify", "--file", "a", "--file", "b"));

        using var temp = new Task032Support.TempDir();
        var database = await CreateDatabaseAsync(temp, 2);
        Assert.Equal(BackupCli.Ok, Cli(out var output, out _, "verify", "--file", database));
        Assert.Contains("KẾT QUẢ: HỢP LỆ", output);
        Assert.Contains("AnalysisStudies=2", output);
        Assert.Equal(BackupCli.Failed, Cli(out _, out _, "verify", "--file", temp.Combine("khong-co.db")));
        Assert.False(File.Exists(temp.Combine("khong-co.db")));
        var notDb = temp.Combine("rac.db");
        await File.WriteAllTextAsync(notDb, "không phải SQLite " + new string('x', 5000));
        Assert.Equal(BackupCli.Invalid, Cli(out output, out _, "verify", "--file", notDb));
        Assert.Contains("KẾT QUẢ: KHÔNG HỢP LỆ", output);
        _ = CultureInfo.InvariantCulture;
    }
}
