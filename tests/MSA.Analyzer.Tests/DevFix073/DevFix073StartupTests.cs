using System.Runtime.Versioning;
using System.Security.AccessControl;
using MSA.Analyzer.Tests.DevFix067;
using MSA.Analyzer.Tests.Http;
using MSA.Analyzer.Tests.Task032;
using MSA.Analyzer.Web.Hosting;

namespace MSA.Analyzer.Tests.DevFix073;

/// <summary>
/// DEV-FIX-073 (QS-067-1), phần khởi động: ca bắt đột biến Q01 (chỉ bắt <see cref="UnauthorizedAccessException"/> khi tạo thư mục CSDL) và
/// Q04 (không ghi log Critical khi không tạo được thư mục CSDL).
/// </summary>
public sealed class DevFix073StartupTests
{
    /// <summary>
    /// QS-067-1 (đột biến Q01): đường dẫn thư mục CSDL đã bị một <b>tệp</b> chiếm chỗ → <see cref="Directory.CreateDirectory(string)"/> ném
    /// <see cref="IOException"/> (tất định, không cần ACL) → thông điệp tiếng Việt "lỗi tệp hệ thống, IOException", không ném ra ngoài.
    /// </summary>
    [Fact]
    public void EnsureDatabaseDirectory_PathOccupiedByFile_IOException_ReturnsMessage()
    {
        using var temp = new Task032Support.TempDir();
        var occupied = temp.Combine("du-lieu");
        File.WriteAllText(occupied, "không phải thư mục");
        Assert.Throws<IOException>(() => Directory.CreateDirectory(occupied)); // điều kiện tái hiện
        var failure = AppPaths.EnsureDatabaseDirectory($"Data Source={Path.Combine(occupied, "msa-analyzer.db")}");
        Assert.NotNull(failure);
        Assert.StartsWith($"Không tạo được thư mục CSDL {occupied} (lỗi tệp hệ thống, IOException) nên ứng dụng dừng; chưa mở hay tạo tệp CSDL.", failure);
        Assert.True(File.Exists(occupied));
        Assert.Equal("không phải thư mục", File.ReadAllText(occupied));
    }

    /// <summary>
    /// QS-067-1 (đột biến Q04): không tạo được thư mục CSDL → thông điệp vừa ra stderr vừa vào log tệp ở mức Critical (<c>[FTL]</c>, danh mục
    /// triển khai), đã được đẩy ra tệp trước khi thoát mã 1.
    /// </summary>
    [Fact]
    [SupportedOSPlatform("windows")]
    public async Task Process_DatabaseDirectoryNotCreatable_LogsCriticalToFile()
    {
        using var temp = new Task032Support.TempDir();
        var root = Directory.CreateDirectory(temp.Combine("goi")).FullName;
        var logs = Directory.CreateDirectory(temp.Combine("logs")).FullName;
        var databaseDirectory = Path.Combine(root, "du-lieu");
        DevFix067Support.ProcessResult result;
        using (new DevFix067Support.DirectoryDeny(root, (FileSystemRights.WriteData | FileSystemRights.AppendData, InheritanceFlags.None, PropagationFlags.None)))
            result = await DevFix067Support.RunAsync(temp.Path, null, "--urls", "http://127.0.0.1:0", "--environment", "Production",
                "--webroot", TestWebRoot.Path, "--Logging:File:Path", Path.Combine(logs, "msa-.log"),
                "--ConnectionStrings:AnalyzerDatabase", $"Data Source={Path.Combine(databaseDirectory, "msa-analyzer.db")}");
        var detail = $"exit={result.Exit}\n{result.Output}\n{result.Error}";
        Assert.True(result.Exit == 1, detail);
        Assert.Contains($"Không tạo được thư mục CSDL {databaseDirectory}", result.Error);
        var lines = Directory.GetFiles(logs).SelectMany(File.ReadAllLines).ToList();
        var critical = Assert.Single(lines, l => l.Contains($"Không tạo được thư mục CSDL {databaseDirectory}", StringComparison.Ordinal));
        Assert.Contains("[FTL]", critical);
        Assert.Empty(Directory.GetFileSystemEntries(root));
    }
}
