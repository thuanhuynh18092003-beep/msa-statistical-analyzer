using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Data.WriteGate;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Tests.Hosting;
using MSA.Analyzer.Tests.Http;
using MSA.Analyzer.Tests.Task031;
using MSA.Analyzer.Tests.Task032;
using MSA.Backup;

namespace MSA.Analyzer.Tests.DevFix032a;

/// <summary>
/// DEV-FIX-032A: an toàn của <c>MSA.Backup restore</c>.
/// <list type="bullet">
/// <item>BUG-039: từ chối khi ứng dụng còn chạy nhưng nhàn rỗi (pool đã nhả handle tệp CSDL) — nhận biết qua tệp <c>&lt;CSDL&gt;.instance</c>.</item>
/// <item>SR-032-04: thiếu tệp <c>.sha256</c> thì từ chối, trừ khi có <c>--allow-missing-sha256</c> (in cảnh báo).</item>
/// <item>SR-032-05: lỗi giữa chừng khi chuyển tệp thì hoàn tác, đích không bao giờ thiếu <c>.db</c>.</item>
/// </list>
/// </summary>
public sealed class RestoreSafetyTests
{
    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now.ToUniversalTime();
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.CreateCustomTimeZone("DF032A", now.Offset, "DF032A", "DF032A");
    }

    private static readonly DateTimeOffset Now = new(2026, 12, 21, 10, 0, 0, TimeSpan.FromHours(7));

    /// <summary>CSDL thật (migration) có <paramref name="studies"/> Study; kết nối có pool như ứng dụng, rồi xóa pool.</summary>
    private static async Task<string> CreateDatabaseAsync(Task032Support.TempDir temp, int studies)
    {
        var database = temp.Combine("data", "msa-analyzer.db");
        Directory.CreateDirectory(Path.GetDirectoryName(database)!);
        await using (var db = new AnalyzerDbContext(new DbContextOptionsBuilder<AnalyzerDbContext>().UseSqlite($"Data Source={database}").Options))
        {
            await db.Database.MigrateAsync();
            for (var i = 0; i < studies; i++) await new StudyService(db).CreateAsync(Task031Db.GrrRequest($"RS-{i}"));
        }
        SqliteConnection.ClearAllPools();
        return database;
    }

    private static string Backup(string database, Task032Support.TempDir temp)
    {
        var result = SqliteBackupTool.Backup(database, temp.Combine("backup"), BackupKind.Daily, time: new FixedTime(Now));
        Assert.True(result.Success, result.Error);
        return result.FilePath!;
    }

    private static int Cli(out string output, out string error, params string[] args)
    {
        using var o = new StringWriter();
        using var e = new StringWriter();
        var code = BackupCli.Run(args, o, e);
        (output, error) = (o.ToString(), e.ToString());
        return code;
    }

    private static async Task<(int ExitCode, string Output)> RunToolAsync(params string[] args)
    {
        var info = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        info.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "MSA.Backup.dll"));
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var job = ChildProcessJob.Create();
        using var process = Process.Start(info)!;
        job.Assign(process);
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await process.WaitForExitAsync(limit.Token);
        return (process.ExitCode, await stdout + await stderr);
    }

    /// <summary>Thư mục CSDL không có <c>_before_restore_*</c>, không còn tệp tạm <c>.restoring</c>.</summary>
    private static void AssertTargetDirectoryUntouched(string database)
    {
        var directory = Path.GetDirectoryName(database)!;
        Assert.Empty(Directory.GetDirectories(directory, "_before_restore_*"));
        Assert.Empty(Directory.GetFiles(directory, "*.restoring*"));
    }

    // ---------- BUG-039 ----------

    /// <summary>
    /// BUG-039 (trong tiến trình): ứng dụng đã dùng CSDL qua pool rồi nhàn rỗi; <see cref="SqliteConnection.ClearAllPools"/> giả lập pool đóng
    /// kết nối nhàn rỗi (QC đo được sau ~323–338 s) → không còn handle nào, kiểm handle cũ không nhận ra. Dấu vết <c>.instance</c> của tiến trình
    /// đang sống phải làm restore bị từ chối, CSDL không đổi. Dừng êm (<c>stopped=</c>) thì khôi phục được.
    /// </summary>
    [Fact]
    public async Task Restore_IsRefused_WhenAppIdleAndPoolReleasedFiles_ButInstanceMarkerAlive()
    {
        using var temp = new Task032Support.TempDir();
        var database = await CreateDatabaseAsync(temp, 3);
        var backup = Backup(database, temp);
        var marker = SqliteInstanceMarker.Start($"Data Source={database}", NullLogger.Instance)!;
        try
        {
            // "Ứng dụng" ghi rồi nhàn rỗi: kết nối có pool, đóng, pool nhả tệp.
            await using (var db = new AnalyzerDbContext(new DbContextOptionsBuilder<AnalyzerDbContext>().UseSqlite($"Data Source={database}").Options))
                await new StudyService(db).CreateAsync(Task031Db.GrrRequest("RS-SAU"));
            SqliteConnection.ClearAllPools();
            Assert.Null(SqliteBackupTool.InUse(database)); // điều kiện của BUG-039: không còn handle nào
            Assert.False(File.Exists(database + "-wal"));
            var before = SqliteBackupTool.Sha256(database);

            Assert.Equal(BackupCli.Failed, Cli(out _, out var error, "restore", "--backup", backup, "--database", database));
            Assert.Contains("Ứng dụng còn đang chạy trên CSDL này", error);
            Assert.Contains($"tiến trình {Environment.ProcessId} trên máy {Environment.MachineName}", error);
            Assert.Contains("msa-analyzer.instance", error);
            Assert.Equal(before, SqliteBackupTool.Sha256(database));
            AssertTargetDirectoryUntouched(database);
        }
        finally
        {
            marker.Dispose();
        }
        // Ứng dụng dừng êm: dấu vết có stopped= → khôi phục chạy.
        Assert.Contains("stopped=", await File.ReadAllTextAsync(SqliteBackupTool.InstanceMarkerPath(database)));
        Assert.Equal(BackupCli.Ok, Cli(out var output, out var stderr, "restore", "--backup", backup, "--database", database));
        Assert.Contains("Đã khôi phục vào", output);
        Assert.Equal(string.Empty, stderr);
        Assert.Equal(3, SqliteBackupTool.Verify(database).Counts["AnalysisStudies"]);
    }

    /// <summary>
    /// BUG-039 (hai tiến trình thật, đúng như QC tái hiện): ứng dụng web chạy Production với <c>Pooling=False</c> — sau mỗi yêu cầu không giữ
    /// handle nào trên tệp CSDL, tương đương trạng thái nhàn rỗi sau khi pool dọn kết nối mà không phải chờ 5 phút. <c>MSA.Backup restore</c>
    /// (tiến trình riêng) phải trả mã 3, CSDL không đổi, ứng dụng vẫn phục vụ; dừng ứng dụng rồi khôi phục thì được.
    /// </summary>
    [Fact]
    public async Task Restore_IsRefused_WhileWebAppRunsIdleWithoutFileHandles_SeparateProcesses()
    {
        using var temp = new Task032Support.TempDir();
        var database = temp.Combine("MSAData", "msa-analyzer.db");
        string backup;
        await using (var app = await WebAppProcess.StartAsync(connectionString: $"Data Source={database};Pooling=False"))
        {
            using var client = app.CreateClient();
            var antiforgery = WebAppProcess.Antiforgery(await client.GetStringAsync("/Studies/Create"));
            using (var created = await client.PostAsync("/Studies/Create", new FormUrlEncodedContent(Task032Support.StudyForm(antiforgery, "BUG-039"))))
                Assert.Equal(HttpStatusCode.Redirect, created.StatusCode);
            var (backupExit, backupOutput) = await RunToolAsync("backup", "--database", database, "--target", temp.Combine("backup"), "--kind", "predeploy");
            Assert.True(backupExit == BackupCli.Ok, backupOutput);
            backup = Assert.Single(Directory.GetFiles(temp.Combine("backup"), "*.db"));

            // Ứng dụng nhàn rỗi: chờ tới khi không còn handle trên tệp CSDL (điều kiện BUG-039).
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (SqliteBackupTool.InUse(database) is not null && DateTime.UtcNow < deadline) await Task.Delay(100);
            Assert.Null(SqliteBackupTool.InUse(database));
            var before = SqliteBackupTool.Sha256(database);

            var (exit, toolOutput) = await RunToolAsync("restore", "--backup", backup, "--database", database);
            Assert.True(exit == BackupCli.Failed, toolOutput);
            Assert.Contains("Ứng dụng còn đang chạy trên CSDL này", toolOutput);
            Assert.Contains($"tiến trình {app.ProcessId} ", toolOutput);
            Assert.Equal(before, SqliteBackupTool.Sha256(database));
            AssertTargetDirectoryUntouched(database);
            // Ứng dụng vẫn chạy bình thường trên CSDL cũ.
            using (var studies = await client.GetAsync("/Studies")) Assert.Equal(HttpStatusCode.OK, studies.StatusCode);
        }
        SqliteConnection.ClearAllPools();
        var (restored, restoreOutput) = await RunToolAsync("restore", "--backup", backup, "--database", database);
        Assert.True(restored == BackupCli.Ok, restoreOutput);
        Assert.Single(Directory.GetDirectories(Path.GetDirectoryName(database)!, "_before_restore_*"));
    }

    private static string WriteMarker(Task032Support.TempDir temp, string text)
    {
        var database = temp.Combine("m", "msa-analyzer.db");
        Directory.CreateDirectory(Path.GetDirectoryName(database)!);
        File.WriteAllText(SqliteBackupTool.InstanceMarkerPath(database), text, new UTF8Encoding(false));
        return database;
    }

    private static string Marker(int pid, string machine, DateTimeOffset started, DateTimeOffset updated, bool stopped = false) =>
        string.Create(CultureInfo.InvariantCulture, $"pid={pid}\nmachine={machine}\nstarted={started:o}\nupdated={updated:o}\n") +
        (stopped ? string.Create(CultureInfo.InvariantCulture, $"stopped={updated:o}\n") : "");

    [Fact]
    public void RunningInstance_ReadsMarker_SameMachineByPid_OtherMachineByFreshness()
    {
        using var temp = new Task032Support.TempDir();
        var me = Environment.ProcessId;
        var host = Environment.MachineName;
        var processStart = new DateTimeOffset(Process.GetCurrentProcess().StartTime.ToUniversalTime(), TimeSpan.Zero);
        var now = DateTimeOffset.UtcNow;

        // Không có tệp dấu vết: không kết luận gì (chỉ còn kiểm handle).
        Assert.Null(SqliteBackupTool.RunningInstance(temp.Combine("khong-co", "x.db")));
        // Cùng máy, PID sống, dấu vết ghi sau khi tiến trình khởi động → còn chạy, kể cả dấu vết đã cũ (ứng dụng treo nhịp tim).
        Assert.NotNull(SqliteBackupTool.RunningInstance(WriteMarker(temp, Marker(me, host, processStart.AddSeconds(2), now.AddHours(-3)))));
        // Viết thường/hoa tên máy không quan trọng.
        Assert.NotNull(SqliteBackupTool.RunningInstance(WriteMarker(temp, Marker(me, host.ToLowerInvariant(), processStart.AddSeconds(2), now))));
        // Dừng êm (stopped=) → không còn chạy.
        Assert.Null(SqliteBackupTool.RunningInstance(WriteMarker(temp, Marker(me, host, processStart.AddSeconds(2), now, stopped: true))));
        // PID bị dùng lại: tiến trình mang PID đó khởi động sau dấu vết của ứng dụng đã chết → không còn chạy.
        Assert.Null(SqliteBackupTool.RunningInstance(WriteMarker(temp, Marker(me, host, processStart.AddHours(-1), now))));
        // PID không còn tồn tại.
        using (var finished = Process.Start(new ProcessStartInfo("cmd.exe", "/d /c exit 0") { CreateNoWindow = true, UseShellExecute = false })!)
        {
            finished.WaitForExit();
            var dead = finished.Id;
            Assert.Null(SqliteBackupTool.RunningInstance(WriteMarker(temp, Marker(dead, host, now.AddMinutes(-1), now))));
        }
        // Máy khác (CSDL trên thư mục chia sẻ): theo độ mới của updated.
        var fixedNow = new FixedTime(now);
        Assert.NotNull(SqliteBackupTool.RunningInstance(WriteMarker(temp, Marker(4242, "MAY-KHAC", now.AddDays(-1), now.AddSeconds(-90))), fixedNow));
        Assert.Null(SqliteBackupTool.RunningInstance(WriteMarker(temp, Marker(4242, "MAY-KHAC", now.AddDays(-1), now.AddSeconds(-150))), fixedNow));
        // Tệp hỏng: từ chối (an toàn) và hướng dẫn cách xử lý.
        Assert.Contains("Không đọc được tệp dấu vết tiến trình", SqliteBackupTool.RunningInstance(WriteMarker(temp, "rác\n")));
        Assert.Contains("sai định dạng", SqliteBackupTool.RunningInstance(WriteMarker(temp, $"pid={me}\nmachine={host}\nstarted=hôm qua\nupdated=x\n")));
        // Cùng quy ước tên với SqliteInstanceMarker của ứng dụng.
        var database = temp.Combine("m", "msa-analyzer.db");
        Assert.Equal(SqliteInstanceMarker.MarkerPathFor($"Data Source={database}"), SqliteBackupTool.InstanceMarkerPath(database));
    }

    // ---------- SR-032-04 ----------

    [Fact]
    public async Task Restore_WithoutShaSidecar_IsRefused_UnlessAllowed_ThenWarns()
    {
        using var temp = new Task032Support.TempDir();
        var database = await CreateDatabaseAsync(temp, 2);
        var backup = Backup(database, temp);
        File.Delete(backup + SqliteBackupTool.ShaExtension);
        var before = SqliteBackupTool.Sha256(database);

        Assert.Equal(BackupCli.Failed, Cli(out _, out var error, "restore", "--backup", backup, "--database", database));
        Assert.Contains("Thiếu tệp", error);
        Assert.Contains(".sha256", error);
        Assert.Contains("--allow-missing-sha256", error);
        Assert.Equal(before, SqliteBackupTool.Sha256(database));
        AssertTargetDirectoryUntouched(database);

        // Tham số là cờ, không nhận giá trị.
        Assert.Equal(BackupCli.Usage, Cli(out _, out error, "restore", "--backup", backup, "--database", database, "--allow-missing-sha256", "yes"));
        Assert.Contains("không nhận giá trị", error);

        Assert.Equal(BackupCli.Ok, Cli(out var output, out error, "restore", "--backup", backup, "--database", database, "--allow-missing-sha256"));
        Assert.Contains("CẢNH BÁO: không có tệp", error);
        Assert.Contains(SqliteBackupTool.Sha256(backup), error);
        Assert.Contains("Đã khôi phục vào", output);
        Assert.Contains("--allow-missing-sha256", BackupCli.Help);
    }

    // ---------- SR-032-05 ----------

    /// <summary>
    /// Lỗi I/O giữa chừng (đã chuyển <c>-wal</c>/<c>-shm</c>, chưa thay CSDL; hoặc đã thay CSDL, chưa bật WAL): hoàn tác. CSDL đích và
    /// <c>-wal</c>/<c>-shm</c> trở lại đúng byte cũ, không còn thư mục <c>_before_restore_*</c> rỗng hay tệp tạm, mã thoát 3.
    /// </summary>
    [Theory]
    [InlineData("sidecars-moved")]
    [InlineData("replaced")]
    public async Task Restore_FailureMidway_RollsBack_TargetNeverMissing(string failAt)
    {
        using var temp = new Task032Support.TempDir();
        var database = await CreateDatabaseAsync(temp, 3);
        var backup = Backup(database, temp);
        // Thêm dữ liệu sau bản sao, và tệp -wal/-shm còn sót (ứng dụng dừng đột ngột) để kiểm cả việc đưa chúng về chỗ cũ.
        await using (var db = new AnalyzerDbContext(new DbContextOptionsBuilder<AnalyzerDbContext>().UseSqlite($"Data Source={database};Pooling=False").Options))
            await new StudyService(db).CreateAsync(Task031Db.GrrRequest("RS-SAU"));
        await File.WriteAllBytesAsync(database + "-wal", Enumerable.Range(0, 64).Select(i => (byte)i).ToArray());
        await File.WriteAllBytesAsync(database + "-shm", Enumerable.Range(0, 32).Select(i => (byte)(255 - i)).ToArray());
        var shas = new[] { database, database + "-wal", database + "-shm" }.ToDictionary(f => f, SqliteBackupTool.Sha256);

        var seen = new List<string>();
        SqliteBackupTool.FaultInjection.Value = step =>
        {
            seen.Add(step);
            // Lúc chèn lỗi, đường dẫn CSDL vẫn phải có tệp (File.Replace, không có khoảng trống).
            Assert.True(File.Exists(database), $"Đích thiếu .db ở bước {step}.");
            if (step == failAt) throw new IOException($"Giả lập lỗi I/O ở bước {step}");
        };
        int code;
        string error;
        try { code = Cli(out _, out error, "restore", "--backup", backup, "--database", database); }
        finally { SqliteBackupTool.FaultInjection.Value = null; }

        Assert.Equal(BackupCli.Failed, code);
        Assert.Contains(failAt, seen);
        Assert.Contains($"Giả lập lỗi I/O ở bước {failAt}", error);
        Assert.Contains("Đã hoàn tác", error);
        foreach (var (file, sha) in shas) Assert.Equal(sha, SqliteBackupTool.Sha256(file));
        AssertTargetDirectoryUntouched(database);
        File.Delete(database + "-wal");
        File.Delete(database + "-shm");
        Assert.Equal(4, SqliteBackupTool.Verify(database).Counts["AnalysisStudies"]);

        // Không có lỗi thì khôi phục được bình thường sau lần hoàn tác.
        Assert.Equal(BackupCli.Ok, Cli(out _, out _, "restore", "--backup", backup, "--database", database));
        Assert.Equal(3, SqliteBackupTool.Verify(database).Counts["AnalysisStudies"]);
    }

    /// <summary>Đích chưa có CSDL (máy mới): lỗi sau khi đặt bản khôi phục thì trả về đúng trạng thái trước — không có tệp CSDL dở dang.</summary>
    [Fact]
    public async Task Restore_FailureAfterPlacingIntoEmptyTarget_RemovesPartialDatabase()
    {
        using var temp = new Task032Support.TempDir();
        var source = await CreateDatabaseAsync(temp, 1);
        var backup = Backup(source, temp);
        var target = temp.Combine("moi", "msa-analyzer.db");
        SqliteBackupTool.FaultInjection.Value = step => { if (step == "replaced") throw new IOException("Giả lập ổ đầy"); };
        try { Assert.Equal(BackupCli.Failed, Cli(out _, out var error, "restore", "--backup", backup, "--database", target)); }
        finally { SqliteBackupTool.FaultInjection.Value = null; }
        Assert.False(File.Exists(target));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(target)!));
    }

    /// <summary>Hai lần khôi phục trong cùng một giây không ghi đè thư mục <c>_before_restore_*</c> của lần trước.</summary>
    [Fact]
    public async Task Restore_TwiceInSameSecond_KeepsBothPreviousCopies()
    {
        using var temp = new Task032Support.TempDir();
        var database = await CreateDatabaseAsync(temp, 2);
        var backup = Backup(database, temp);
        var time = new FixedTime(Now);
        var first = SqliteBackupTool.Restore(backup, database, time);
        var second = SqliteBackupTool.Restore(backup, database, time);
        Assert.True(first.Success, first.Error);
        Assert.True(second.Success, second.Error);
        Assert.EndsWith("_before_restore_20261221_100000", first.PreviousFilesDirectory);
        Assert.EndsWith("_before_restore_20261221_100000_2", second.PreviousFilesDirectory);
        Assert.True(File.Exists(Path.Combine(first.PreviousFilesDirectory!, "msa-analyzer.db")));
        Assert.True(File.Exists(Path.Combine(second.PreviousFilesDirectory!, "msa-analyzer.db")));
    }

    /// <summary>Trong lúc chuyển tệp, công cụ giữ khóa chặn: ứng dụng (SQLite) không mở được CSDL cũ, nên không ghi được vào tệp đang bị thay.</summary>
    [Fact]
    public async Task Restore_HoldsBlockingLock_DuringFileSwap()
    {
        using var temp = new Task032Support.TempDir();
        var database = await CreateDatabaseAsync(temp, 2);
        var backup = Backup(database, temp);
        Exception? openError = null;
        SqliteBackupTool.FaultInjection.Value = step =>
        {
            if (step != "sidecars-moved") return;
            try
            {
                using var c = new SqliteConnection($"Data Source={database};Pooling=False");
                c.Open();
                using var cmd = c.CreateCommand();
                cmd.CommandText = "SELECT COUNT(*) FROM AnalysisStudies";
                cmd.ExecuteScalar();
            }
            catch (SqliteException e) { openError = e; }
        };
        try { Assert.Equal(BackupCli.Ok, Cli(out _, out _, "restore", "--backup", backup, "--database", database)); }
        finally { SqliteBackupTool.FaultInjection.Value = null; }
        var sqlite = Assert.IsType<SqliteException>(openError);
        Assert.Equal(14, sqlite.SqliteErrorCode); // SQLITE_CANTOPEN: không mở được, cũng không tạo CSDL mới
        SqliteConnection.ClearAllPools();
        Assert.True(SqliteBackupTool.Verify(database).IsValid);
    }
}
