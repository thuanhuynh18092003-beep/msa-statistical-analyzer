using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Tests.Task031;
using MSA.Analyzer.Tests.Task032;
using MSA.Backup;

namespace MSA.Analyzer.Tests.Task040;

/// <summary>
/// TASK-040 AC-7 (ADR-004 §4.7 "Khôi phục an toàn"): <c>restore</c> vào CSDL đích có thuộc tính ReadOnly hoặc tài khoản không có quyền ghi →
/// mã 3, thông điệp tiếng Việt nêu tên tệp, nguyên nhân và hướng dẫn; không còn <c>.restoring</c>; CSDL và <c>-wal</c>/<c>-shm</c> trùng byte.
/// Trước TASK-040: "LỖI: Access to the path '…' is denied." (tiếng Anh) và sót <c>msa-analyzer.db.restoring</c> (đã tái hiện).
/// Tổng quát: mọi đường thoát sau khi đã tạo <c>.restoring</c> đều xóa tệp tạm, kể cả ngoại lệ không mong đợi.
/// </summary>
public sealed class RestoreTargetNotWritableTests
{
    private static async Task<(string Database, string Backup)> PrepareAsync(Task032Support.TempDir temp, bool keepWal)
    {
        var database = temp.Combine("data", "msa-analyzer.db");
        Directory.CreateDirectory(Path.GetDirectoryName(database)!);
        await using (var db = new AnalyzerDbContext(new DbContextOptionsBuilder<AnalyzerDbContext>().UseSqlite($"Data Source={database}").Options))
        {
            await db.Database.MigrateAsync();
            await new StudyService(db).CreateAsync(Task031Db.GrrRequest("T040-1"));
        }
        SqliteConnection.ClearAllPools();
        var result = SqliteBackupTool.Backup(database, temp.Combine("backup"), BackupKind.Daily);
        Assert.True(result.Success, result.Error);
        SqliteConnection.ClearAllPools();
        if (keepWal)
        {
            // Tạo -wal/-shm còn dữ liệu (như sau sự cố): chép đúng byte rồi đặt lại cạnh CSDL sau khi đóng kết nối.
            await using (var connection = new SqliteConnection($"Data Source={database};Pooling=False"))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = "PRAGMA wal_autocheckpoint=0; CREATE TABLE IF NOT EXISTS t040 (x); INSERT INTO t040 VALUES (1);";
                await command.ExecuteNonQueryAsync();
                CopyShared(database + "-wal", temp.Combine("wal.copy"));
                CopyShared(database + "-shm", temp.Combine("shm.copy"));
            }
            File.Copy(temp.Combine("wal.copy"), database + "-wal", overwrite: true);
            File.Copy(temp.Combine("shm.copy"), database + "-shm", overwrite: true);
        }
        return (database, result.FilePath!);
    }

    private static void CopyShared(string source, string destination)
    {
        using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var output = File.Create(destination);
        input.CopyTo(output);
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

    private static void AssertNothingChanged(string database, Dictionary<string, string> before)
    {
        var directory = Path.GetDirectoryName(database)!;
        Assert.Empty(Directory.GetFiles(directory, "*.restoring*"));
        Assert.Empty(Directory.GetDirectories(directory, "_before_restore_*"));
        Assert.Equal(before, Snapshot(directory));
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("", true)]
    [InlineData("-wal", true)]
    [InlineData("-shm", true)]
    public async Task Restore_IntoReadOnlyTarget_RefusedInVietnamese_NoStagingLeft_FilesByteIdentical(string suffix, bool keepWal)
    {
        using var temp = new Task032Support.TempDir();
        var (database, backup) = await PrepareAsync(temp, keepWal);
        var readOnly = database + suffix;
        File.SetAttributes(readOnly, File.GetAttributes(readOnly) | FileAttributes.ReadOnly);
        try
        {
            var before = Snapshot(Path.GetDirectoryName(database)!);
            Assert.Equal(BackupCli.Failed, Cli(out var output, out var error, "restore", "--backup", backup, "--database", database));
            Assert.Equal(string.Empty, output);
            Assert.Contains($"Tệp CSDL đích {Path.GetFileName(readOnly)} có thuộc tính chỉ đọc (ReadOnly)", error);
            Assert.Contains("chưa thay đổi gì", error);
            Assert.Contains($"attrib -R \"{readOnly}\"", error);
            Assert.Contains("backup-restore.md §2", error);
            Assert.DoesNotContain("Access to the path", error);
            AssertNothingChanged(database, before);
            Assert.True(File.GetAttributes(readOnly).HasFlag(FileAttributes.ReadOnly));
        }
        finally
        {
            File.SetAttributes(readOnly, File.GetAttributes(readOnly) & ~FileAttributes.ReadOnly);
        }
        // Bỏ thuộc tính chỉ đọc → khôi phục được.
        Assert.Equal(BackupCli.Ok, Cli(out var ok, out _, "restore", "--backup", backup, "--database", database));
        Assert.Contains("Đã khôi phục vào", ok);
    }

    /// <summary>Tài khoản đang chạy không có quyền ghi tệp đích (ACE Deny WriteData cho chính tài khoản này).</summary>
    [Fact]
    [SupportedOSPlatform("windows")]
    public async Task Restore_WhenAccountCannotWriteTarget_RefusedInVietnamese_NoStagingLeft()
    {
        using var temp = new Task032Support.TempDir();
        var (database, backup) = await PrepareAsync(temp, keepWal: false);
        var file = new FileInfo(database);
        var user = WindowsIdentity.GetCurrent().User!;
        var deny = new FileSystemAccessRule(user, FileSystemRights.WriteData | FileSystemRights.AppendData, AccessControlType.Deny);
        var acl = file.GetAccessControl();
        acl.AddAccessRule(deny);
        file.SetAccessControl(acl);
        try
        {
            var before = Snapshot(Path.GetDirectoryName(database)!);
            Assert.Equal(BackupCli.Failed, Cli(out _, out var error, "restore", "--backup", backup, "--database", database));
            Assert.Contains("Tài khoản đang chạy công cụ không có quyền ghi tệp CSDL đích msa-analyzer.db", error);
            Assert.Contains("Cấp quyền Modify", error);
            Assert.Contains("chưa thay đổi gì", error);
            Assert.DoesNotContain("Access to the path", error);
            AssertNothingChanged(database, before);
        }
        finally
        {
            var restore = file.GetAccessControl();
            restore.RemoveAccessRule(deny);
            file.SetAccessControl(restore);
        }
    }

    /// <summary>
    /// Ngoại lệ không mong đợi sau khi đã chép <c>.restoring</c> → <c>.restoring</c> và <c>-wal</c>/<c>-shm</c> của nó không còn.
    /// Bước <c>staged</c> (chưa đụng tới CSDL đích): ngoại lệ lan ra như trước (dòng lệnh bắt — DEV-FIX-040A).
    /// Bước <c>sidecars-moved</c>: DEV-FIX-040A (BUG-043) đổi kỳ vọng — <c>Restore</c> không còn để ngoại lệ lan ra mà hoàn tác và trả kết quả thất bại
    /// ("Đã hoàn tác"); trước DEV-FIX-040A test này khẳng định ngoại lệ lan ra, đúng là hành vi lỗi của BUG-043.
    /// </summary>
    [Theory]
    [InlineData("staged")]
    [InlineData("sidecars-moved")]
    public async Task Restore_UnexpectedException_StillRemovesStagingFile(string step)
    {
        using var temp = new Task032Support.TempDir();
        var (database, backup) = await PrepareAsync(temp, keepWal: false);
        SqliteBackupTool.FaultInjection.Value = s =>
        {
            if (s == step) throw new InvalidOperationException("lỗi chèn " + s);
        };
        try
        {
            if (step == "staged")
            {
                var error = Assert.Throws<InvalidOperationException>(() => SqliteBackupTool.Restore(backup, database));
                Assert.Equal("lỗi chèn " + step, error.Message);
            }
            else
            {
                var result = SqliteBackupTool.Restore(backup, database);
                Assert.False(result.Success);
                Assert.Contains("InvalidOperationException: lỗi chèn " + step, result.Error);
                Assert.Contains("Đã hoàn tác", result.Error);
            }
        }
        finally
        {
            SqliteBackupTool.FaultInjection.Value = null;
        }
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(database)!, "*.restoring*"));
    }
}
