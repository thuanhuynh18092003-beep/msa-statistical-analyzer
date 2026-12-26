using System.Net;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Tests.Http;
using MSA.Analyzer.Tests.Task026;
using MSA.Analyzer.Tests.Task031;
using MSA.Analyzer.Tests.Task032;
using MSA.Analyzer.Web.Hosting;

namespace MSA.Analyzer.Tests.DevFix067;

/// <summary>
/// DEV-FIX-067, phần khởi động ứng dụng:
/// BUG-067 — không tạo <c>&lt;content root&gt;\App_Data</c> vô điều kiện (gói chỉ Read &amp; Execute, CSDL ở thư mục khác);
/// BUG-071 — CSDL có sẵn ở chế độ journal <c>delete</c> được chuyển sang WAL khi khởi động.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class DevFix067StartupTests
{
    /// <summary>Quyền tạo tệp (WriteData) và tạo thư mục con (AppendData) trên chính thư mục — như gói chỉ Read &amp; Execute (ADR-004 §4.1).</summary>
    private const FileSystemRights CreateChildren = FileSystemRights.WriteData | FileSystemRights.AppendData;

    // ---------- BUG-067 ----------

    /// <summary>
    /// BUG-067 (F-033-01): content root không cho tạo thư mục con, CSDL ở thư mục khác → khởi động được, <c>/healthz</c> 200, không có <c>App_Data</c>.
    /// Mã cũ: <c>Directory.CreateDirectory(&lt;content root&gt;\App_Data)</c> ném <see cref="UnauthorizedAccessException"/>, tiến trình dừng trước khi mở cổng.
    /// </summary>
    [Fact]
    [SupportedOSPlatform("windows")]
    public async Task Process_ContentRootReadAndExecuteOnly_DatabaseElsewhere_StartsWithoutAppData()
    {
        using var temp = new Task032Support.TempDir();
        var root = Directory.CreateDirectory(temp.Combine("goi")).FullName;
        using (new DevFix067Support.DirectoryDeny(root, (CreateChildren, InheritanceFlags.None, PropagationFlags.None)))
        {
            // Điều kiện tái hiện: không tạo được thư mục con trong content root.
            Assert.Throws<UnauthorizedAccessException>(() => Directory.CreateDirectory(Path.Combine(root, "probe")));
            await using var app = await WebAppProcess.StartAsync(["--contentRoot", root]);
            using var client = app.CreateAnonymousClient();
            using var health = await client.GetAsync("/healthz");
            Assert.Equal(HttpStatusCode.OK, health.StatusCode);
            Assert.False(Directory.Exists(Path.Combine(root, "App_Data")), "Không được tạo App_Data khi CSDL nằm ở thư mục khác.");
            Assert.Empty(Directory.GetFileSystemEntries(root));
            Assert.True(File.Exists(app.DatabasePath), "CSDL phải được tạo ở thư mục dữ liệu đã cấu hình.");
        }
    }

    /// <summary>BUG-067 (không thoái lui): chuỗi kết nối mặc định/tương đối <c>App_Data/…</c> → vẫn tạo <c>App_Data</c> dưới content root và tệp CSDL trong đó.</summary>
    [Fact]
    public async Task Process_RelativeAppDataDatabase_StillCreatesAppDataUnderContentRoot()
    {
        using var temp = new Task032Support.TempDir();
        var root = Directory.CreateDirectory(temp.Combine("goi")).FullName;
        await using (var app = await WebAppProcess.StartAsync(["--contentRoot", root], "Data Source=App_Data/msa-analyzer.db;Default Timeout=30"))
        {
            using var client = app.CreateAnonymousClient();
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/healthz")).StatusCode);
        }
        Assert.True(File.Exists(Path.Combine(root, "App_Data", "msa-analyzer.db")));
    }

    /// <summary>
    /// BUG-067 mục "thông báo rõ khi thực sự không ghi được": thư mục CSDL chưa có và không tạo được → mã 1, một dòng tiếng Việt nêu thư mục, nguyên nhân
    /// và cách xử lý; không "Unhandled exception", không stack trace; không có tệp nào được tạo.
    /// </summary>
    [Fact]
    [SupportedOSPlatform("windows")]
    public async Task Process_DatabaseDirectoryNotCreatable_Exit1_OneLineVietnamese()
    {
        using var temp = new Task032Support.TempDir();
        var root = Directory.CreateDirectory(temp.Combine("goi")).FullName;
        var databaseDirectory = Path.Combine(root, "du-lieu");
        DevFix067Support.ProcessResult result;
        using (new DevFix067Support.DirectoryDeny(root, (CreateChildren, InheritanceFlags.None, PropagationFlags.None)))
            result = await DevFix067Support.RunAsync(temp.Path, null, "--urls", "http://127.0.0.1:0", "--environment", "Production",
                "--webroot", TestWebRoot.Path, "--ConnectionStrings:AnalyzerDatabase", $"Data Source={Path.Combine(databaseDirectory, "msa-analyzer.db")}");
        var detail = $"exit={result.Exit}\n{result.Output}\n{result.Error}";
        Assert.True(result.Exit == 1, detail);
        var line = Assert.Single(result.Error.TrimEnd().Split('\n'), l => l.Contains("Không tạo được thư mục CSDL", StringComparison.Ordinal));
        Assert.StartsWith($"Không tạo được thư mục CSDL {databaseDirectory} (tài khoản chạy ứng dụng không có quyền tạo thư mục ở đó, UnauthorizedAccessException)",
            line.Trim());
        Assert.Contains("cấp quyền Modify cho tài khoản chạy ứng dụng", line);
        Assert.Contains("ConnectionStrings__AnalyzerDatabase", line);
        Assert.DoesNotContain("Unhandled exception", result.Error);
        Assert.DoesNotContain("   at ", result.Error);
        Assert.Empty(Directory.GetFileSystemEntries(root));
    }

    /// <summary>BUG-067: thư mục CSDL đã có (kể cả khi thư mục cha chỉ Read &amp; Execute) → không gọi tạo, không lỗi; bộ nhớ/không có Data Source → bỏ qua.</summary>
    [Fact]
    [SupportedOSPlatform("windows")]
    public void EnsureDatabaseDirectory_ExistingOrNotApplicable_NoCreateNoError()
    {
        using var temp = new Task032Support.TempDir();
        var root = Directory.CreateDirectory(temp.Combine("goi")).FullName;
        var existing = Directory.CreateDirectory(Path.Combine(root, "App_Data")).FullName;
        using (new DevFix067Support.DirectoryDeny(root, (CreateChildren, InheritanceFlags.None, PropagationFlags.None)))
        {
            Assert.Null(AppPaths.EnsureDatabaseDirectory($"Data Source={Path.Combine(existing, "x.db")}"));
            var missing = Path.Combine(root, "khac");
            var failure = AppPaths.EnsureDatabaseDirectory($"Data Source={Path.Combine(missing, "x.db")}");
            Assert.NotNull(failure);
            Assert.StartsWith($"Không tạo được thư mục CSDL {missing} (", failure);
            Assert.False(Directory.Exists(missing));
        }
        Assert.Null(AppPaths.EnsureDatabaseDirectory("Data Source=:memory:"));
        Assert.Null(AppPaths.EnsureDatabaseDirectory("Data Source=x;Mode=Memory"));
        Assert.Null(AppPaths.EnsureDatabaseDirectory(""));
        var created = Path.Combine(temp.Path, "moi", "con");
        Assert.Null(AppPaths.EnsureDatabaseDirectory($"Data Source={Path.Combine(created, "x.db")}"));
        Assert.True(Directory.Exists(created));
    }

    // ---------- BUG-071 ----------

    private static async Task<string> MigratedDatabaseInDeleteModeAsync(Task032Support.TempDir temp, string code)
    {
        var database = temp.Combine("data", "msa-analyzer.db");
        Directory.CreateDirectory(Path.GetDirectoryName(database)!);
        await using (var db = new AnalyzerDbContext(new DbContextOptionsBuilder<AnalyzerDbContext>().UseSqlite($"Data Source={database}").Options))
        {
            await db.Database.MigrateAsync();
            await new StudyService(db).CreateAsync(Task031Db.GrrRequest(code));
        }
        SqliteConnection.ClearAllPools();
        // Như bản sao VACUUM INTO / tệp từ công cụ ngoài: chế độ rollback journal.
        Assert.Equal("delete", JournalMode(database, "PRAGMA journal_mode = DELETE"));
        Assert.Equal("delete", JournalMode(database));
        return database;
    }

    private static string? JournalMode(string database, string sql = "PRAGMA journal_mode")
    {
        using var connection = new SqliteConnection($"Data Source={database};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar() as string;
    }

    private static long Count(string database, string table)
    {
        using var connection = new SqliteConnection($"Data Source={database};Mode=ReadOnly;Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM \"{table}\"";
        return (long)command.ExecuteScalar()!;
    }

    /// <summary>
    /// BUG-071 (F-033-10): CSDL đã migrate ở chế độ <c>delete</c> → ứng dụng khởi động xong thì CSDL ở WAL, log Information nêu chế độ cũ, dữ liệu không đổi.
    /// Mã cũ: chế độ vẫn là <c>delete</c>, không log gì.
    /// </summary>
    [Fact]
    public async Task Process_ExistingDatabaseInDeleteMode_SwitchedToWal_OnStartup()
    {
        using var temp = new Task032Support.TempDir();
        var database = await MigratedDatabaseInDeleteModeAsync(temp, "DF67-WAL");
        var studies = Count(database, "AnalysisStudies");
        await using (var app = await WebAppProcess.StartAsync(connectionString: $"Data Source={database};Default Timeout=30"))
        {
            await app.WaitForLogAsync("đang ở chế độ journal 'delete'; đã chuyển sang WAL");
            using var client = app.CreateAnonymousClient();
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/healthz")).StatusCode);
            Assert.Equal("wal", JournalMode(database));
        }
        SqliteConnection.ClearAllPools();
        Assert.Equal("wal", JournalMode(database));
        Assert.Equal(studies, Count(database, "AnalysisStudies"));
    }

    /// <summary>BUG-071: hàm đặt WAL — delete → wal (Information, dữ liệu giữ nguyên); đã WAL → không ghi, không log; bộ nhớ → bỏ qua.</summary>
    [Fact]
    public async Task EnsureWal_DeleteToWal_ThenNoOp()
    {
        using var temp = new Task032Support.TempDir();
        var database = await MigratedDatabaseInDeleteModeAsync(temp, "DF67-U1");
        var studies = Count(database, "AnalysisStudies");
        var logger = new CapturingLogger<DevFix067StartupTests>();
        var first = SqliteJournalMode.EnsureWal($"Data Source={database}", logger);
        Assert.Equal(new SqliteJournalMode.Outcome("delete", "wal", true), first);
        var info = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Information, info.Level);
        Assert.Contains($"CSDL {database} đang ở chế độ journal 'delete'; đã chuyển sang WAL", info.Message);
        Assert.Equal("wal", JournalMode(database));
        Assert.Equal(studies, Count(database, "AnalysisStudies"));

        var bytes = File.ReadAllBytes(database);
        var second = SqliteJournalMode.EnsureWal($"Data Source={database}", logger);
        Assert.Equal(new SqliteJournalMode.Outcome("wal", "wal", false), second);
        Assert.Single(logger.Entries);
        Assert.Equal(bytes, File.ReadAllBytes(database));

        Assert.Equal(new SqliteJournalMode.Outcome(null, null, false), SqliteJournalMode.EnsureWal("Data Source=:memory:", logger));
        Assert.Single(logger.Entries);
    }

    /// <summary>BUG-071: tệp CSDL chỉ đọc (thuộc tính ReadOnly) ở chế độ delete → không ném lỗi, không đổi tệp, log Warning (không chặn khởi động).</summary>
    [Fact]
    public async Task EnsureWal_ReadOnlyFile_WarnsWithoutThrowing_FileUnchanged()
    {
        using var temp = new Task032Support.TempDir();
        var database = await MigratedDatabaseInDeleteModeAsync(temp, "DF67-U2");
        var before = File.ReadAllBytes(database);
        File.SetAttributes(database, File.GetAttributes(database) | FileAttributes.ReadOnly);
        try
        {
            var logger = new CapturingLogger<DevFix067StartupTests>();
            var outcome = SqliteJournalMode.EnsureWal($"Data Source={database}", logger);
            Assert.False(outcome.Changed);
            Assert.Equal("delete", outcome.Before);
            var warning = Assert.Single(logger.Entries);
            Assert.Equal(LogLevel.Warning, warning.Level);
            Assert.Contains(database, warning.Message);
            Assert.Contains("WAL", warning.Message);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.SetAttributes(database, File.GetAttributes(database) & ~FileAttributes.ReadOnly);
        }
        Assert.Equal(before, File.ReadAllBytes(database));
        Assert.Equal("delete", JournalMode(database));
    }
}
