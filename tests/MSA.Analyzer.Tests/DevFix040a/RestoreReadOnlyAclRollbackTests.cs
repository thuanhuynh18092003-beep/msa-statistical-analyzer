using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Data.WriteGate;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Tests.Task031;
using MSA.Analyzer.Tests.Task032;
using MSA.Backup;

namespace MSA.Analyzer.Tests.DevFix040a;

/// <summary>
/// DEV-FIX-040A (QC-TASK-040): an toàn của <c>MSA.Backup restore</c>.
/// <list type="bullet">
/// <item>BUG-042: bản sao mang thuộc tính ReadOnly (chép từ CD/USB/NAS) — <c>File.Copy</c> giữ thuộc tính nên <c>.restoring</c> ReadOnly:
/// khi bị từ chối thì sót <c>.restoring</c>; khi "thành công" thì CSDL đích ReadOnly, ứng dụng dừng ở <c>MigrateAsync</c>.</item>
/// <item>BUG-044: thiếu quyền ghi ở cấp thư mục CSDL (ACE Deny trên thư mục, kế thừa hoặc không) → lỗi tiếng Anh "Access to the path … .restoring".</item>
/// <item>BUG-043: ngoại lệ ngoài IO/UAE/Sqlite sau khi đã chuyển <c>-wal</c>/<c>-shm</c> không được hoàn tác; dòng lệnh không bắt;
/// <c>ArgumentException</c> lúc chạy bị báo là lỗi tham số (mã 2).</item>
/// </list>
/// </summary>
public sealed class RestoreReadOnlyAclRollbackTests
{
    private static readonly string[] SidecarSuffixes = ["", "-wal", "-shm"];

    /// <summary>CSDL thật (migration, 2 Study), bản sao daily có <c>.sha256</c>; tùy chọn: thêm 1 Study nằm trong <c>-wal</c> chưa checkpoint.</summary>
    private static async Task<(string Database, string Backup)> PrepareAsync(Task032Support.TempDir temp, bool keepWal)
    {
        var database = temp.Combine("data", "msa-analyzer.db");
        Directory.CreateDirectory(Path.GetDirectoryName(database)!);
        await using (var db = Context(database))
        {
            await db.Database.MigrateAsync();
            await new StudyService(db).CreateAsync(Task031Db.GrrRequest("DF40A-1"));
            await new StudyService(db).CreateAsync(Task031Db.GrrRequest("DF40A-2"));
        }
        SqliteConnection.ClearAllPools();
        var result = SqliteBackupTool.Backup(database, temp.Combine("backup"), BackupKind.Daily);
        Assert.True(result.Success, result.Error);
        SqliteConnection.ClearAllPools();
        if (keepWal)
        {
            // -wal/-shm còn dữ liệu đã commit (ứng dụng bị dừng cưỡng bức): chép đúng byte trong lúc kết nối còn mở rồi đặt lại cạnh CSDL.
            await using (var connection = new SqliteConnection($"Data Source={database};Pooling=False"))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = "PRAGMA wal_autocheckpoint=0; CREATE TABLE df40a (x); INSERT INTO df40a VALUES (1);";
                await command.ExecuteNonQueryAsync();
                CopyShared(database + "-wal", temp.Combine("wal.copy"));
                CopyShared(database + "-shm", temp.Combine("shm.copy"));
            }
            File.Copy(temp.Combine("wal.copy"), database + "-wal", overwrite: true);
            File.Copy(temp.Combine("shm.copy"), database + "-shm", overwrite: true);
        }
        return (database, result.FilePath!);
    }

    private static AnalyzerDbContext Context(string database) =>
        new(new DbContextOptionsBuilder<AnalyzerDbContext>().UseSqlite($"Data Source={database}").Options);

    private static void CopyShared(string source, string destination)
    {
        using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var output = File.Create(destination);
        input.CopyTo(output);
    }

    /// <summary>Bản sao và <c>.sha256</c> chép sang thư mục khác (như chép từ NAS/USB) rồi đặt thuộc tính ReadOnly cho bản sao (attrib +R).</summary>
    private static string ReadOnlyCopy(Task032Support.TempDir temp, string backup)
    {
        var directory = temp.Combine("usb");
        Directory.CreateDirectory(directory);
        var copy = Path.Combine(directory, Path.GetFileName(backup));
        File.Copy(backup, copy);
        File.Copy(backup + ".sha256", copy + ".sha256");
        File.SetAttributes(copy, File.GetAttributes(copy) | FileAttributes.ReadOnly);
        return copy;
    }

    private static void ClearReadOnly(string root)
    {
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, File.GetAttributes(file) & ~FileAttributes.ReadOnly);
    }

    private static Dictionary<string, string> Snapshot(string directory) =>
        Directory.GetFiles(directory).ToDictionary(f => Path.GetFileName(f), f => SqliteBackupTool.Sha256(f));

    private static int Cli(out string output, out string error, params string[] args)
    {
        using var o = new StringWriter();
        using var e = new StringWriter();
        var code = BackupCli.Run(args, o, e);
        (output, error) = (o.ToString(), e.ToString());
        return code;
    }

    private static void AssertNoStagingNoKeptDirectory(string database)
    {
        var directory = Path.GetDirectoryName(database)!;
        Assert.Empty(Directory.GetFiles(directory, "*.restoring*"));
        Assert.Empty(Directory.GetDirectories(directory, "_before_restore_*"));
    }

    /// <summary>CSDL đích ghi được như ứng dụng cần lúc khởi động: không ReadOnly, migration (khóa <c>__EFMigrationsLock</c>) và ghi một Study.</summary>
    private static async Task AssertApplicationCanStartAndWriteAsync(string database, string code)
    {
        Assert.False(File.GetAttributes(database).HasFlag(FileAttributes.ReadOnly), "CSDL đích sau khôi phục mang thuộc tính ReadOnly.");
        await using (var db = Context(database))
        {
            await db.Database.MigrateAsync(); // BUG-042 B3: SQLite Error 8 'attempt to write a readonly database' tại đây
            await new StudyService(db).CreateAsync(Task031Db.GrrRequest(code));
            Assert.True(await db.AnalysisStudies.AnyAsync(x => x.Code == code));
        }
        SqliteConnection.ClearAllPools();
    }

    // ---------- BUG-042 ----------

    /// <summary>BUG-042 ca A1: bản sao R, đích R (từ chối NotWritable) → mã 3, tiếng Việt, không còn <c>.restoring</c>, tệp trùng byte.</summary>
    [Fact]
    public async Task Bug042_ReadOnlyBackup_TargetReadOnly_Refused_NoStagingLeft()
    {
        using var temp = new Task032Support.TempDir();
        var (database, backup) = await PrepareAsync(temp, keepWal: false);
        var copy = ReadOnlyCopy(temp, backup);
        File.SetAttributes(database, File.GetAttributes(database) | FileAttributes.ReadOnly);
        try
        {
            var before = Snapshot(Path.GetDirectoryName(database)!);
            Assert.Equal(BackupCli.Failed, Cli(out _, out var error, "restore", "--backup", copy, "--database", database));
            Assert.Contains("có thuộc tính chỉ đọc (ReadOnly)", error);
            AssertNoStagingNoKeptDirectory(database);
            Assert.Equal(before, Snapshot(Path.GetDirectoryName(database)!));
        }
        finally
        {
            ClearReadOnly(temp.Path);
        }
    }

    /// <summary>
    /// DEV-FIX-040A (BUG-044 mục 1): quyền ghi trên tệp đích được kiểm <b>trước</b> khi chép bản sao — đích ReadOnly thì không có bước <c>staged</c>
    /// (không tạo bản chép toàn bộ dữ liệu cạnh CSDL).
    /// </summary>
    [Fact]
    public async Task TargetNotWritable_IsCheckedBeforeCopyingBackup()
    {
        using var temp = new Task032Support.TempDir();
        var (database, backup) = await PrepareAsync(temp, keepWal: false);
        File.SetAttributes(database, File.GetAttributes(database) | FileAttributes.ReadOnly);
        var seen = new List<string>();
        SqliteBackupTool.FaultInjection.Value = seen.Add;
        try
        {
            Assert.Equal(BackupCli.Failed, Cli(out _, out var error, "restore", "--backup", backup, "--database", database));
            Assert.Contains("có thuộc tính chỉ đọc (ReadOnly)", error);
            Assert.Empty(seen);
        }
        finally
        {
            SqliteBackupTool.FaultInjection.Value = null;
            ClearReadOnly(temp.Path);
        }
    }

    /// <summary>BUG-042 ca A2: bản sao R, ứng dụng còn chạy nhàn rỗi (dấu vết <c>.instance</c> sống) → mã 3, không còn <c>.restoring</c>.</summary>
    [Fact]
    public async Task Bug042_ReadOnlyBackup_RefusedRunningInstance_NoStagingLeft()
    {
        using var temp = new Task032Support.TempDir();
        var (database, backup) = await PrepareAsync(temp, keepWal: false);
        var copy = ReadOnlyCopy(temp, backup);
        var marker = SqliteInstanceMarker.Start($"Data Source={database}", NullLogger.Instance)!;
        try
        {
            var before = SqliteBackupTool.Sha256(database);
            Assert.Equal(BackupCli.Failed, Cli(out _, out var error, "restore", "--backup", copy, "--database", database));
            Assert.Contains("Ứng dụng còn đang chạy trên CSDL này", error);
            AssertNoStagingNoKeptDirectory(database);
            Assert.Equal(before, SqliteBackupTool.Sha256(database));
        }
        finally
        {
            marker.Dispose();
            ClearReadOnly(temp.Path);
        }
    }

    /// <summary>
    /// BUG-042 ca B1/B2/B3: bản sao R, ứng dụng đã dừng; đích có CSDL (kèm/không kèm <c>-wal</c>) hoặc chưa có CSDL → mã 0, CSDL đích không ReadOnly,
    /// ứng dụng chạy migration và ghi được; bản sao giữ nguyên byte và thuộc tính R; không còn <c>.restoring</c>.
    /// </summary>
    [Theory]
    [InlineData("co-csdl", false)]
    [InlineData("co-csdl", true)]
    [InlineData("chua-co-csdl", false)]
    public async Task Bug042_ReadOnlyBackup_Success_TargetWritable_AppStarts(string target, bool keepWal)
    {
        using var temp = new Task032Support.TempDir();
        var (source, backup) = await PrepareAsync(temp, keepWal);
        var copy = ReadOnlyCopy(temp, backup);
        var copySha = SqliteBackupTool.Sha256(copy);
        var database = target == "co-csdl" ? source : temp.Combine("moi", "msa-analyzer.db");
        try
        {
            Assert.Equal(BackupCli.Ok, Cli(out var output, out var error, "restore", "--backup", copy, "--database", database));
            Assert.Contains("Đã khôi phục vào", output);
            Assert.Equal(string.Empty, error);
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(database)!, "*.restoring*"));
            Assert.Equal(2, SqliteBackupTool.Verify(database).Counts["AnalysisStudies"]);
            await AssertApplicationCanStartAndWriteAsync(database, "DF40A-SAU");
            Assert.Equal(3, SqliteBackupTool.Verify(database).Counts["AnalysisStudies"]);
            Assert.Equal(copySha, SqliteBackupTool.Sha256(copy));
            Assert.True(File.GetAttributes(copy).HasFlag(FileAttributes.ReadOnly), "Không được đổi thuộc tính của bản sao.");
        }
        finally
        {
            ClearReadOnly(temp.Path);
        }
    }

    /// <summary>
    /// <c>.restoring</c> ReadOnly còn sót từ phiên bản công cụ trước DEV-FIX-040A (BUG-042 ca A) không chặn lần khôi phục sau:
    /// tệp tạm cũ được xóa, khôi phục thành công, không còn <c>.restoring</c>.
    /// </summary>
    [Fact]
    public async Task Bug042_LeftoverReadOnlyStagingFromOldTool_IsReplaced_RestoreSucceeds()
    {
        using var temp = new Task032Support.TempDir();
        var (database, backup) = await PrepareAsync(temp, keepWal: false);
        var staging = database + ".restoring";
        File.Copy(backup, staging);
        File.SetAttributes(staging, File.GetAttributes(staging) | FileAttributes.ReadOnly);
        try
        {
            Assert.Equal(BackupCli.Ok, Cli(out var output, out var error, "restore", "--backup", backup, "--database", database));
            Assert.Contains("Đã khôi phục vào", output);
            Assert.False(File.Exists(staging), error);
            await AssertApplicationCanStartAndWriteAsync(database, "DF40A-SOT");
        }
        finally
        {
            ClearReadOnly(temp.Path);
        }
    }

    /// <summary>
    /// BUG-042 mục 4: phòng nguồn ReadOnly khác — CSDL đích sau khi đặt bản khôi phục không ghi được (chèn: đặt R ở bước <c>replaced</c>) →
    /// không báo "Đã khôi phục"; hoàn tác (CSDL cũ và <c>-wal</c>/<c>-shm</c> trùng byte), mã 3, tiếng Việt.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Bug042_TargetNotWritableAfterReplace_RolledBack_Vietnamese(bool keepWal)
    {
        using var temp = new Task032Support.TempDir();
        var (database, backup) = await PrepareAsync(temp, keepWal);
        var directory = Path.GetDirectoryName(database)!;
        var before = Snapshot(directory);
        SqliteBackupTool.FaultInjection.Value = step =>
        {
            if (step == "replaced") File.SetAttributes(database, File.GetAttributes(database) | FileAttributes.ReadOnly);
        };
        int code;
        string output, error;
        try { code = Cli(out output, out error, "restore", "--backup", backup, "--database", database); }
        finally
        {
            SqliteBackupTool.FaultInjection.Value = null;
        }
        try
        {
            Assert.Equal(BackupCli.Failed, code);
            Assert.DoesNotContain("Đã khôi phục vào", output);
            Assert.Contains("CSDL đích msa-analyzer.db sau khi khôi phục không ghi được", error);
            Assert.Contains("Đã hoàn tác", error);
            Assert.DoesNotContain("attempt to write", error);
            AssertNoStagingNoKeptDirectory(database);
            Assert.Equal(before, Snapshot(directory));
            Assert.False(File.GetAttributes(database).HasFlag(FileAttributes.ReadOnly));
        }
        finally
        {
            ClearReadOnly(temp.Path);
        }
    }

    // ---------- BUG-044 ----------

    /// <summary>
    /// BUG-044: ACE Deny (WriteData = tạo tệp, AppendData = tạo thư mục con) cho chính tài khoản đang chạy, đặt trên thư mục CSDL:
    /// <c>thu-muc</c> = chỉ thư mục (RST-09a); <c>ke-thua</c> = (OI)(CI) kế thừa xuống <c>msa-analyzer.db</c> (RST-09b).
    /// Mong đợi: mã 3, tiếng Việt nêu tệp CSDL/thư mục, nguyên nhân và hướng dẫn cấp quyền Modify; không "Access to the path"; không <c>.restoring</c>; trùng byte.
    /// </summary>
    [Theory]
    [InlineData("thu-muc")]
    [InlineData("ke-thua")]
    [SupportedOSPlatform("windows")]
    public async Task Bug044_DirectoryDenyWrite_RefusedInVietnamese_NoStagingLeft(string scope)
    {
        using var temp = new Task032Support.TempDir();
        var (database, backup) = await PrepareAsync(temp, keepWal: false);
        var directory = Path.GetDirectoryName(database)!;
        var before = Snapshot(directory);
        var inheritance = scope == "ke-thua" ? InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit : InheritanceFlags.None;
        var deny = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.WriteData | FileSystemRights.AppendData,
            inheritance, PropagationFlags.None, AccessControlType.Deny);
        var info = new DirectoryInfo(directory);
        var acl = info.GetAccessControl();
        acl.AddAccessRule(deny);
        info.SetAccessControl(acl);
        int code;
        string error;
        try
        {
            // Điều kiện tái hiện: không tạo được tệp trong thư mục; ca kế thừa thì cả tệp CSDL cũng không ghi được.
            Assert.Throws<UnauthorizedAccessException>(() => File.Create(Path.Combine(directory, "probe.tmp")).Dispose());
            if (scope == "ke-thua")
                Assert.Throws<UnauthorizedAccessException>(() => new FileStream(database, FileMode.Open, FileAccess.Write).Dispose());
            code = Cli(out _, out error, "restore", "--backup", backup, "--database", database);
        }
        finally
        {
            var restore = info.GetAccessControl();
            restore.RemoveAccessRule(deny);
            info.SetAccessControl(restore);
        }
        Assert.Equal(BackupCli.Failed, code);
        Assert.DoesNotContain("Access to the path", error);
        Assert.Contains("Tài khoản đang chạy công cụ không có quyền ghi", error);
        Assert.Contains("msa-analyzer.db", error);
        Assert.Contains("Cấp quyền Modify cho tài khoản này trên thư mục " + directory, error);
        Assert.Contains("backup-restore.md §2", error);
        Assert.Contains("chưa thay đổi gì", error);
        AssertNoStagingNoKeptDirectory(database);
        Assert.Equal(before, Snapshot(directory));
    }

    /// <summary>
    /// BUG-044 mục 1 (thư mục <c>_before_restore_*</c>): Deny chỉ quyền tạo thư mục con (AppendData trên thư mục) — tệp tạm tạo được nhưng không tạo được
    /// thư mục giữ CSDL cũ → mã 3, tiếng Việt nêu thư mục và hướng dẫn, đã hoàn tác, trùng byte, không "Access to the path".
    /// </summary>
    [Fact]
    [SupportedOSPlatform("windows")]
    public async Task Bug044_DirectoryDenyCreateSubdirectory_RolledBackInVietnamese()
    {
        using var temp = new Task032Support.TempDir();
        var (database, backup) = await PrepareAsync(temp, keepWal: true);
        var directory = Path.GetDirectoryName(database)!;
        var before = Snapshot(directory);
        var deny = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.AppendData, AccessControlType.Deny);
        var info = new DirectoryInfo(directory);
        var acl = info.GetAccessControl();
        acl.AddAccessRule(deny);
        info.SetAccessControl(acl);
        int code;
        string error;
        try { code = Cli(out _, out error, "restore", "--backup", backup, "--database", database); }
        finally
        {
            var restore = info.GetAccessControl();
            restore.RemoveAccessRule(deny);
            info.SetAccessControl(restore);
        }
        Assert.Equal(BackupCli.Failed, code);
        Assert.DoesNotContain("Access to the path", error);
        Assert.Contains($"Tài khoản đang chạy công cụ không có quyền ghi trong thư mục CSDL {directory}", error);
        Assert.Contains("Cấp quyền Modify", error);
        Assert.Contains("Đã hoàn tác", error);
        AssertNoStagingNoKeptDirectory(database);
        Assert.Equal(before, Snapshot(directory));
    }

    // ---------- BUG-043 ----------

    private static Exception Make(string type, string message) => type switch
    {
        nameof(InvalidOperationException) => new InvalidOperationException(message),
        nameof(NotSupportedException) => new NotSupportedException(message),
        nameof(ArgumentException) => new ArgumentException(message),
        nameof(FormatException) => new FormatException(message),
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };

    /// <summary>
    /// BUG-043: ngoại lệ bất kỳ sau khi đã chuyển <c>-wal</c>/<c>-shm</c> (<c>sidecars-moved</c>) hoặc đã thay tệp CSDL (<c>replaced</c>) →
    /// hoàn tác: CSDL, <c>-wal</c>, <c>-shm</c> trùng byte (Study trong <c>-wal</c> còn thấy), mã 3 (kể cả <c>ArgumentException</c>, không phải mã 2),
    /// "Đã hoàn tác", nêu loại ngoại lệ; không <c>.restoring</c>, không <c>_before_restore_*</c>.
    /// </summary>
    [Theory]
    [InlineData("sidecars-moved", nameof(InvalidOperationException))]
    [InlineData("replaced", nameof(InvalidOperationException))]
    [InlineData("sidecars-moved", nameof(NotSupportedException))]
    [InlineData("sidecars-moved", nameof(ArgumentException))]
    [InlineData("replaced", nameof(FormatException))]
    public async Task Bug043_AnyExceptionAfterMovingFiles_RollsBack_ExitCode3(string step, string type)
    {
        using var temp = new Task032Support.TempDir();
        var (database, backup) = await PrepareAsync(temp, keepWal: true);
        var directory = Path.GetDirectoryName(database)!;
        var before = Snapshot(directory);
        foreach (var suffix in SidecarSuffixes) Assert.True(File.Exists(database + suffix));
        SqliteBackupTool.FaultInjection.Value = s => { if (s == step) throw Make(type, "lỗi chèn " + s); };
        int code;
        string output, error;
        try { code = Cli(out output, out error, "restore", "--backup", backup, "--database", database); }
        finally { SqliteBackupTool.FaultInjection.Value = null; }

        Assert.Equal(BackupCli.Failed, code);
        Assert.Equal(string.Empty, output);
        Assert.Contains($"{type}: lỗi chèn {step}", error);
        Assert.Contains("Đã hoàn tác", error);
        Assert.DoesNotContain("--help", error);
        AssertNoStagingNoKeptDirectory(database);
        Assert.Equal(before, Snapshot(directory));
        // Dữ liệu đã commit trong -wal vẫn còn (bảng df40a), tức -wal về đúng chỗ.
        await using (var connection = new SqliteConnection($"Data Source={database};Pooling=False"))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM df40a";
            Assert.Equal(1L, (long)(await command.ExecuteScalarAsync())!);
        }
        SqliteConnection.ClearAllPools();
    }

    /// <summary>
    /// BUG-043: ngoại lệ bất ngờ trước khi đụng tới CSDL đích (bước <c>staged</c>) → dòng lệnh bắt, báo tiếng Việt kèm loại ngoại lệ, mã 3
    /// (<c>ArgumentException</c> cũng mã 3, không hướng dẫn "--help"); không stack trace; CSDL trùng byte; không <c>.restoring</c>.
    /// </summary>
    [Theory]
    [InlineData(nameof(InvalidOperationException))]
    [InlineData(nameof(ArgumentException))]
    public async Task Bug043_UnexpectedExceptionBeforeTouchingTarget_CliReportsVietnamese_ExitCode3(string type)
    {
        using var temp = new Task032Support.TempDir();
        var (database, backup) = await PrepareAsync(temp, keepWal: true);
        var directory = Path.GetDirectoryName(database)!;
        var before = Snapshot(directory);
        SqliteBackupTool.FaultInjection.Value = s => { if (s == "staged") throw Make(type, "lỗi chèn staged"); };
        int code;
        string output, error;
        try { code = Cli(out output, out error, "restore", "--backup", backup, "--database", database); }
        finally { SqliteBackupTool.FaultInjection.Value = null; }

        Assert.Equal(BackupCli.Failed, code);
        Assert.Equal(string.Empty, output);
        Assert.Contains($"LỖI: Lỗi không mong đợi khi chạy lệnh restore ({type}: lỗi chèn staged)", error);
        Assert.Contains("backup-restore.md §5", error);
        Assert.DoesNotContain("--help", error);
        Assert.DoesNotContain("   at ", error);
        AssertNoStagingNoKeptDirectory(database);
        Assert.Equal(before, Snapshot(directory));
    }

    /// <summary>Lỗi tham số thật vẫn là mã 2 kèm hướng dẫn "--help" (không đổi hành vi đã nghiệm thu).</summary>
    [Theory]
    [InlineData("restore", "--backup", "a.db")]
    [InlineData("restore", "--backup", "a.db", "--database", "b.db", "--force")]
    [InlineData("backup", "--database", "a.db", "--target", "b", "--kind", "hourly")]
    [InlineData("backup", "--database", "a.db", "--target", "b", "--keep", "x")]
    public void UsageErrors_StillExitCode2(params string[] args)
    {
        Assert.Equal(BackupCli.Usage, Cli(out _, out var error, args));
        Assert.Contains("Chạy 'MSA.Backup --help' để xem cách dùng.", error);
    }
}
