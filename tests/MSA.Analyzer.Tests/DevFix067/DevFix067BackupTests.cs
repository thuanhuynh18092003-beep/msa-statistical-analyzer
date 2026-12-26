using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Tests.Hosting;
using MSA.Analyzer.Tests.Task031;
using MSA.Analyzer.Tests.Task032;
using MSA.Backup;

namespace MSA.Analyzer.Tests.DevFix067;

/// <summary>
/// DEV-FIX-067, phần <c>MSA.Backup</c>:
/// BUG-045 — tài khoản bị chặn quyền XÓA trong thư mục CSDL (ACE Deny DE/DC): trước đây chép xong bản sao rồi mới thất bại, báo "Đã hoàn tác…
/// Có thể khởi động lại ứng dụng" nhưng để lại <c>.restoring</c> (bản chép toàn bộ dữ liệu) và nêu sai nguyên nhân ("không tạo được tệp tạm").
/// BUG-072 — gói publish Release của <c>MSA.Backup</c> có <c>MSA.Backup.pdb</c>.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class DevFix067BackupTests
{
    private const FileSystemRights DeleteRights = FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles;
    private const InheritanceFlags Inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;

    /// <summary>CSDL thật (migration, 2 Study), bản sao daily có <c>.sha256</c>; tùy chọn: thêm dữ liệu nằm trong <c>-wal</c> chưa checkpoint.</summary>
    private static async Task<(string Database, string Backup)> PrepareAsync(Task032Support.TempDir temp, bool keepWal)
    {
        var database = temp.Combine("data", "msa-analyzer.db");
        Directory.CreateDirectory(Path.GetDirectoryName(database)!);
        await using (var db = new AnalyzerDbContext(new DbContextOptionsBuilder<AnalyzerDbContext>().UseSqlite($"Data Source={database}").Options))
        {
            await db.Database.MigrateAsync();
            await new StudyService(db).CreateAsync(Task031Db.GrrRequest("DF67-1"));
            await new StudyService(db).CreateAsync(Task031Db.GrrRequest("DF67-2"));
        }
        SqliteConnection.ClearAllPools();
        var result = SqliteBackupTool.Backup(database, temp.Combine("backup"), BackupKind.Daily);
        Assert.True(result.Success, result.Error);
        SqliteConnection.ClearAllPools();
        if (keepWal)
        {
            await using (var connection = new SqliteConnection($"Data Source={database};Pooling=False"))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = "PRAGMA wal_autocheckpoint=0; CREATE TABLE df67 (x); INSERT INTO df67 VALUES (1);";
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

    /// <summary>Tệp của CSDL (không tính tệp tạm <c>.restoring*</c>) và SHA-256.</summary>
    private static Dictionary<string, string> DatabaseFiles(string directory) =>
        Directory.GetFiles(directory).Where(f => !Path.GetFileName(f).Contains(".restoring", StringComparison.Ordinal))
            .ToDictionary(f => Path.GetFileName(f), f => SqliteBackupTool.Sha256(f));

    private static int Cli(out string output, out string error, params string[] args)
    {
        using var o = new StringWriter();
        using var e = new StringWriter();
        var code = BackupCli.Run(args, o, e);
        (output, error) = (o.ToString(), e.ToString());
        return code;
    }

    public static TheoryData<string, bool> DeleteDenied => new()
    {
        { "C1 (OI)(CI)(DE,DC)", true },
        { "C2 (OI)(CI)(DE,DC), CSDL sạch", false },
        { "C5 (DC) + (OI)(IO)(DE)", true },
    };

    private static (FileSystemRights, InheritanceFlags, PropagationFlags)[] Rules(string scenario) => scenario.StartsWith("C5", StringComparison.Ordinal)
        ? [(FileSystemRights.DeleteSubdirectoriesAndFiles, InheritanceFlags.None, PropagationFlags.None),
           (FileSystemRights.Delete, InheritanceFlags.ObjectInherit, PropagationFlags.InheritOnly)]
        : [(DeleteRights, Inherit, PropagationFlags.None)];

    /// <summary>
    /// BUG-045 (C1, C2, C5 của QC-RETEST-040A): thiếu quyền xóa → từ chối TRƯỚC khi chép bản sao, mã 3, tiếng Việt nêu đúng nguyên nhân (quyền xóa/thay
    /// tệp) và cách xử lý, "chưa thay đổi gì"; CSDL, <c>-wal</c>, <c>-shm</c> trùng byte; không có bản chép dữ liệu nào nằm lại (tối đa một tệp rỗng
    /// được báo rõ); không <c>_before_restore_*</c>. Mã cũ: <c>.restoring</c> = toàn bộ bản sao nằm lại, thông điệp "không tạo được tệp tạm".
    /// </summary>
    [Theory]
    [MemberData(nameof(DeleteDenied))]
    [SupportedOSPlatform("windows")]
    public async Task Restore_DeleteDenied_RefusedEarly_NoDataCopyLeft_CorrectCause(string scenario, bool keepWal)
    {
        using var temp = new Task032Support.TempDir();
        var (database, backup) = await PrepareAsync(temp, keepWal);
        var directory = Path.GetDirectoryName(database)!;
        var before = DatabaseFiles(directory);
        int code;
        string output, error;
        using (new DevFix067Support.DirectoryDeny(directory, Rules(scenario)))
        {
            // Điều kiện tái hiện: tạo được tệp mới nhưng không xóa được nó.
            var probe = Path.Combine(directory, "probe.tmp");
            File.WriteAllText(probe, "x");
            Assert.Throws<UnauthorizedAccessException>(() => File.Delete(probe));
            code = Cli(out output, out error, "restore", "--backup", backup, "--database", database);
            Assert.Throws<UnauthorizedAccessException>(() => File.Delete(probe));
        }
        File.Delete(Path.Combine(directory, "probe.tmp"));
        var detail = $"{scenario}: exit={code}\n{output}\n{error}";
        Assert.True(code == BackupCli.Failed, detail);
        Assert.Contains($"Tài khoản đang chạy công cụ không có quyền xóa/thay tệp trong thư mục CSDL {directory}", error);
        Assert.Contains("chưa thay đổi gì", error);
        Assert.Contains("Cấp quyền Modify (gồm quyền xóa)", error);
        Assert.DoesNotContain("không tạo được tệp tạm", error);
        Assert.DoesNotContain("Access to the path", error);
        Assert.DoesNotContain("Có thể khởi động lại", error);
        Assert.Equal(before, DatabaseFiles(directory));
        Assert.Empty(Directory.GetDirectories(directory, "_before_restore_*"));
        foreach (var left in Directory.GetFiles(directory, "*.restoring*"))
        {
            // Chỉ có thể là tệp rỗng của bước kiểm quyền, và phải được báo.
            Assert.True(new FileInfo(left).Length == 0, $"{scenario}: còn {Path.GetFileName(left)} {new FileInfo(left).Length} B.\n{error}");
            Assert.Contains($"Còn tệp tạm rỗng {Path.GetFileName(left)} (0 byte, không chứa dữ liệu)", error);
        }
        Assert.DoesNotContain(Directory.GetFiles(directory), f => f.EndsWith(".restoring-wal", StringComparison.Ordinal) ||
            f.EndsWith(".restoring-shm", StringComparison.Ordinal));
    }

    /// <summary>Đối chứng C3 (Deny DC chỉ trên thư mục): quyền DELETE trên chính tệp vẫn cho thay tệp → khôi phục thành công, không sót tệp tạm.</summary>
    [Fact]
    [SupportedOSPlatform("windows")]
    public async Task Restore_DeleteChildDeniedOnDirectoryOnly_StillRestores()
    {
        using var temp = new Task032Support.TempDir();
        var (database, backup) = await PrepareAsync(temp, keepWal: true);
        var directory = Path.GetDirectoryName(database)!;
        int code;
        string output, error;
        using (new DevFix067Support.DirectoryDeny(directory, (FileSystemRights.DeleteSubdirectoriesAndFiles, InheritanceFlags.None, PropagationFlags.None)))
            code = Cli(out output, out error, "restore", "--backup", backup, "--database", database);
        Assert.True(code == BackupCli.Ok, $"exit={code}\n{output}\n{error}");
        Assert.Contains("Đã khôi phục vào:", output);
        Assert.Empty(Directory.GetFiles(directory, "*.restoring*"));
    }

    /// <summary>
    /// BUG-045 mục 2: lỗi quyền ở bước chuyển/thay tệp (sau khi đã tạo thư mục giữ lại) nêu đúng nguyên nhân "không có quyền xóa/thay tệp", không
    /// phải "không tạo được tệp tạm/thư mục giữ lại"; vẫn hoàn tác, trùng byte. Mã cũ: mọi lỗi quyền ở đây đều nhận câu "không tạo được tệp tạm…".
    /// </summary>
    [Theory]
    [InlineData("sidecars-moved")]
    [InlineData("replaced")]
    public async Task Restore_PermissionErrorWhileMovingFiles_NamesDeleteCause_RollsBack(string step)
    {
        using var temp = new Task032Support.TempDir();
        var (database, backup) = await PrepareAsync(temp, keepWal: true);
        var directory = Path.GetDirectoryName(database)!;
        var before = DatabaseFiles(directory);
        SqliteBackupTool.FaultInjection.Value = s => { if (s == step) throw new UnauthorizedAccessException("Access to the path is denied."); };
        int code;
        string error;
        try { code = Cli(out _, out error, "restore", "--backup", backup, "--database", database); }
        finally { SqliteBackupTool.FaultInjection.Value = null; }
        Assert.Equal(BackupCli.Failed, code);
        Assert.Contains($"Khôi phục thất bại khi chuyển tệp: Tài khoản đang chạy công cụ không có quyền xóa/thay tệp trong thư mục CSDL {directory}", error);
        Assert.DoesNotContain("không tạo được tệp tạm", error);
        Assert.DoesNotContain("Access to the path", error);
        Assert.Contains("Đã hoàn tác", error);
        Assert.Equal(before, DatabaseFiles(directory));
        Assert.Empty(Directory.GetFiles(directory, "*.restoring*"));
        Assert.Empty(Directory.GetDirectories(directory, "_before_restore_*"));
    }

    /// <summary>
    /// BUG-045 mục 1: bước kiểm quyền đạt nhưng cuối cùng vẫn không xóa được <c>.restoring</c> (ở đây: tiến trình khác giữ tệp không chia sẻ quyền xóa)
    /// → kết quả nêu rõ tệp tạm còn lại (bản chép toàn bộ dữ liệu), nơi nằm và cách xử lý; "Có thể khởi động lại ứng dụng" không đứng một mình.
    /// Mã cũ: chỉ "Đã hoàn tác… Có thể khởi động lại ứng dụng.", không nhắc tệp tạm.
    /// </summary>
    [Fact]
    public async Task Restore_StagingCannotBeDeleted_ResultWarnsAboutLeftoverCopy()
    {
        using var temp = new Task032Support.TempDir();
        var (database, backup) = await PrepareAsync(temp, keepWal: false);
        var directory = Path.GetDirectoryName(database)!;
        var before = DatabaseFiles(directory);
        var staging = database + ".restoring";
        FileStream? held = null;
        SqliteBackupTool.FaultInjection.Value = s =>
        {
            if (s == "staged") held = new FileStream(staging, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        };
        int code;
        string error;
        try
        {
            code = Cli(out _, out error, "restore", "--backup", backup, "--database", database);
            Assert.True(File.Exists(staging), "Điều kiện tái hiện: tệp tạm còn lại khi công cụ trả kết quả.");
        }
        finally
        {
            SqliteBackupTool.FaultInjection.Value = null;
            held?.Dispose();
        }
        Assert.Equal(BackupCli.Failed, code);
        Assert.Contains("Đã hoàn tác", error);
        Assert.Contains($"CẢNH BÁO: còn tệp tạm msa-analyzer.db.restoring trong thư mục CSDL {directory} (bản chép toàn bộ dữ liệu của bản sao)", error);
        Assert.Contains("xóa tay các tệp tạm này rồi mới khởi động lại ứng dụng", error);
        Assert.DoesNotContain("Có thể khởi động lại ứng dụng.", error);
        Assert.Contains("Có thể khởi động lại ứng dụng sau khi xóa tay tệp tạm nêu dưới đây.", error);
        File.Delete(staging);
        Assert.Equal(before, DatabaseFiles(directory));
    }

    /// <summary>BUG-072 (F-033-05): gói publish Release của MSA.Backup không có tệp <c>.pdb</c> (như SP-14 của gói web).</summary>
    [Fact]
    public async Task BackupTool_ReleasePublish_HasNoSymbols()
    {
        var output = TestTempDirectories.Create("msa-publish-");
        try
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "MSA.StatisticalAnalyzer.slnx"))) root = root.Parent;
            Assert.NotNull(root);
            var project = Path.Combine(root.FullName, "tools", "MSA.Backup", "MSA.Backup.csproj");
            var info = new ProcessStartInfo("dotnet")
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            foreach (var arg in new[] { "publish", project, "-c", "Release", "--no-build", "--nologo", "-o", Path.Combine(output, "backup"),
                         "-nodeReuse:false", "--disable-build-servers" })
                info.ArgumentList.Add(arg);
            info.Environment["MSBUILDDISABLENODEREUSE"] = "1";
            info.Environment["MSBUILDNODEHANDSHAKESALT"] = "msa-devfix067-" + Guid.NewGuid().ToString("N");
            var result = await PublishPackageTests.RunAsync(info, PublishPackageTests.PublishTimeout);
            Assert.True(result.ExitCode == 0, $"dotnet publish thoát với mã {result.ExitCode}.\n{result.Output}");
            var files = Directory.GetFiles(Path.Combine(output, "backup"), "*", SearchOption.AllDirectories).Select(Path.GetFileName).ToArray();
            Assert.Contains("MSA.Backup.dll", files);
            Assert.DoesNotContain(files, f => f!.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase));
            // Bản build (không publish) vẫn giữ .pdb để chẩn đoán/test.
            Assert.True(File.Exists(Path.Combine(AppContext.BaseDirectory, "MSA.Backup.pdb")));
        }
        finally
        {
            TestTempDirectories.TryDelete(output);
        }
    }
}
