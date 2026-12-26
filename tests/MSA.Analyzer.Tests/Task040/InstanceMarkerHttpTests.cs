using System.Diagnostics;
using System.Net;
using System.Text;
using Microsoft.Data.Sqlite;
using MSA.Analyzer.Infrastructure.Data.WriteGate;
using MSA.Analyzer.Tests.DevFix031a;
using MSA.Analyzer.Tests.Hosting;
using MSA.Analyzer.Tests.Http;
using MSA.Analyzer.Tests.Task032;
using MSA.Backup;

namespace MSA.Analyzer.Tests.Task040;

/// <summary>
/// TASK-040 (ADR-003 §4.5.10, IM-D1): ứng dụng chạy thật với <c>Database:WriteGate:Enabled=false</c> (công tắc rollback) vẫn ghi dấu vết
/// <c>.instance</c>; <c>MSA.Backup restore</c> vì vậy vẫn từ chối khi ứng dụng nhàn rỗi (kịch bản BUG-039 với cổng tắt, AC-1); hai thể hiện
/// vẫn cảnh báo (AC-2); không ghi được tệp thì Warning L4 mà ứng dụng vẫn phục vụ (AC-6).
/// </summary>
[Collection(DevFix031aHttpCollection.Name)]
public sealed class InstanceMarkerHttpTests
{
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

    /// <summary>
    /// Dừng êm tiến trình ứng dụng: gửi Ctrl+Break (SIGQUIT; Ctrl+C có thể bị tiến trình con thừa hưởng cờ bỏ qua) vào console riêng (ẩn) của nó qua một PowerShell gắn vào console đó
    /// (<c>AttachConsole</c> + <c>GenerateConsoleCtrlEvent</c>), như người vận hành bấm Ctrl+Break trong cửa sổ console. Ứng dụng chạy <c>ApplicationStopping</c> → ghi <c>stopped=</c>.
    /// </summary>
    private static async Task GracefulStopAsync(int processId)
    {
        // BUG-061 (TASK-042): lấy handle tiến trình ứng dụng TRƯỚC khi gửi Ctrl+Break. Trước đây gọi GetProcessById sau khi PowerShell thoát;
        // khi ứng dụng dừng êm nhanh hơn (~300 ms + thời gian PowerShell thoát) thì tiến trình đã mất → ArgumentException "is not running".
        // Truy cập SafeHandle mở handle ngay (Process mở handle lười), nên WaitForExitAsync sau đó dùng đúng handle này dù tiến trình đã thoát.
        using var app = Process.GetProcessById(processId);
        _ = app.SafeHandle;
        var script =
            "Add-Type -Namespace T040 -Name K -MemberDefinition '" +
            "[DllImport(\"kernel32.dll\")] public static extern bool FreeConsole();" +
            "[DllImport(\"kernel32.dll\")] public static extern bool AttachConsole(uint p);" +
            "[DllImport(\"kernel32.dll\")] public static extern bool SetConsoleCtrlHandler(System.IntPtr h, bool add);" +
            "[DllImport(\"kernel32.dll\")] public static extern bool GenerateConsoleCtrlEvent(uint e, uint g);';" +
            "[void][T040.K]::FreeConsole();" +
            $"if (-not [T040.K]::AttachConsole({processId})) {{ exit 2 }};" +
            "[void][T040.K]::SetConsoleCtrlHandler([System.IntPtr]::Zero, $true);" +
            "if (-not [T040.K]::GenerateConsoleCtrlEvent(1, 0)) { exit 3 };" +
            "Start-Sleep -Milliseconds 300; exit 0";
        var powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var info = new ProcessStartInfo(powershell) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(script)) })
            info.ArgumentList.Add(arg);
        using (var sender = Process.Start(info)!)
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(1));
            await sender.WaitForExitAsync(limit.Token);
            // Ctrl+Break không bỏ qua được bằng SetConsoleCtrlHandler(null, true): chính PowerShell cũng nhận và thoát với 0xC000013A (STATUS_CONTROL_C_EXIT).
            Assert.True(sender.ExitCode is 0 or unchecked((int)0xC000013A), $"Không gửi được Ctrl+Break tới tiến trình {processId} (mã {sender.ExitCode}).");
        }
        using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await app.WaitForExitAsync(wait.Token);
    }

    private static Dictionary<string, string> Read(string marker) =>
        File.ReadAllText(marker).Split('\n').Select(l => l.Split('=', 2)).Where(x => x.Length == 2)
            .GroupBy(x => x[0]).ToDictionary(g => g.Key, g => g.Last()[1]);

    /// <summary>
    /// AC-1 (T1, T2): cổng tắt → có <c>.instance</c> (pid, machine, started, updated) ngay khi khởi động; lặp lại kịch bản BUG-039
    /// (ứng dụng nhàn rỗi, <c>Pooling=False</c> nên không còn handle, xác nhận mở độc quyền được) → <c>restore</c> mã 3 "Ứng dụng còn đang chạy…",
    /// CSDL không đổi byte, không tạo <c>_before_restore_*</c>, không sót <c>.restoring</c>. Dừng êm (Ctrl+Break) → có <c>stopped=</c> → <c>restore</c> mã 0.
    /// </summary>
    [Fact]
    public async Task DisabledGate_IdleApp_RestoreRefused_ThenGracefulStop_RestoreSucceeds()
    {
        using var temp = new Task032Support.TempDir();
        var database = temp.Combine("MSAData", "msa-analyzer.db");
        var marker = SqliteBackupTool.InstanceMarkerPath(database);
        string backup;
        await using (var app = await WebAppProcess.StartAsync(["--Database:WriteGate:Enabled", "false"], $"Data Source={database};Pooling=False"))
        {
            var values = Read(marker);
            Assert.Equal(app.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture), values["pid"]);
            Assert.Equal(Environment.MachineName, values["machine"]);
            Assert.True(DateTimeOffset.TryParse(values["started"], System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind, out _));
            Assert.True(values.ContainsKey("updated"));
            Assert.False(values.ContainsKey("stopped"));

            using var client = app.CreateClient();
            var antiforgery = WebAppProcess.Antiforgery(await client.GetStringAsync("/Studies/Create"));
            using (var created = await client.PostAsync("/Studies/Create", new FormUrlEncodedContent(Task032Support.StudyForm(antiforgery, "TASK-040"))))
                Assert.Equal(HttpStatusCode.Redirect, created.StatusCode);
            var (backupExit, backupOutput) = await RunToolAsync("backup", "--database", database, "--target", temp.Combine("backup"), "--kind", "predeploy");
            Assert.True(backupExit == BackupCli.Ok, backupOutput);
            backup = Assert.Single(Directory.GetFiles(temp.Combine("backup"), "*.db"));

            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (SqliteBackupTool.InUse(database) is not null && DateTime.UtcNow < deadline) await Task.Delay(100);
            Assert.Null(SqliteBackupTool.InUse(database)); // điều kiện BUG-039: mở độc quyền được, dấu hiệu (a) không thấy
            var before = SqliteBackupTool.Sha256(database);

            var (exit, output) = await RunToolAsync("restore", "--backup", backup, "--database", database);
            Assert.True(exit == BackupCli.Failed, output);
            Assert.Contains("Ứng dụng còn đang chạy trên CSDL này", output);
            Assert.Contains($"tiến trình {app.ProcessId} ", output);
            Assert.Equal(before, SqliteBackupTool.Sha256(database));
            var directory = Path.GetDirectoryName(database)!;
            Assert.Empty(Directory.GetDirectories(directory, "_before_restore_*"));
            Assert.Empty(Directory.GetFiles(directory, "*.restoring*"));
            using (var studies = await client.GetAsync("/Studies")) Assert.Equal(HttpStatusCode.OK, studies.StatusCode);

            await GracefulStopAsync(app.ProcessId);
            Assert.Contains("stopped=", await File.ReadAllTextAsync(marker));
        }
        SqliteConnection.ClearAllPools();
        var (restored, restoreOutput) = await RunToolAsync("restore", "--backup", backup, "--database", database);
        Assert.True(restored == BackupCli.Ok, restoreOutput);
        Assert.Single(Directory.GetDirectories(Path.GetDirectoryName(database)!, "_before_restore_*"));
    }

    /// <summary>AC-2 (T3): hai thể hiện cùng tệp CSDL với cổng tắt → thể hiện thứ hai log Warning, cả hai khởi động và phục vụ <c>GET /Studies</c> 200.</summary>
    [Fact]
    public async Task DisabledGate_TwoInstancesOnSameDatabase_SecondWarns_BothServe()
    {
        await using var first = await WebAppProcess.StartAsync(["--Database:WriteGate:Enabled", "false"]);
        var marker = Path.ChangeExtension(first.DatabasePath, ".instance");
        Assert.Contains($"pid={first.ProcessId}\n", await File.ReadAllTextAsync(marker));
        await using var second = await WebAppProcess.StartAsync(["--Database:WriteGate:Enabled", "false"], $"Data Source={first.DatabasePath}");
        Assert.Contains(SqliteInstanceMarker.WarningMessage, second.Log);
        Assert.Contains($"tiến trình {first.ProcessId} ", second.Log);
        Assert.DoesNotContain(SqliteInstanceMarker.WarningMessage, first.Log[..first.Log.IndexOf("Now listening", StringComparison.Ordinal)]);
        foreach (var app in new[] { first, second })
        {
            using var client = app.CreateClient();
            using var response = await client.GetAsync("/Studies");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }

    /// <summary>
    /// AC-6 (L4) với ứng dụng thật: đường dẫn <c>.instance</c> bị một thư mục chiếm (không ghi được tệp) → đúng 1 Warning khi khởi động,
    /// nêu hệ quả với restore; ứng dụng vẫn khởi động và phục vụ. Chạy ở cả hai giá trị của công tắc cổng ghi.
    /// </summary>
    [Theory]
    [InlineData("true")]
    [InlineData("false")]
    public async Task MarkerNotWritable_OneWarning_AppStillServes(string gate)
    {
        using var temp = new Task032Support.TempDir();
        var database = temp.Combine("db", "msa-analyzer.db");
        Directory.CreateDirectory(SqliteBackupTool.InstanceMarkerPath(database));
        await using var app = await WebAppProcess.StartAsync(["--Database:WriteGate:Enabled", gate], $"Data Source={database}");
        using (var client = app.CreateClient())
        using (var response = await client.GetAsync("/Studies"))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var log = app.Log;
        var count = (log.Length - log.Replace(SqliteInstanceMarker.WriteFailureMessage, "", StringComparison.Ordinal).Length) /
                    SqliteInstanceMarker.WriteFailureMessage.Length;
        Assert.Equal(1, count);
        Assert.Contains("MSA.Backup restore sẽ không nhận biết được ứng dụng đang chạy khi nhàn rỗi", log);
    }
}
