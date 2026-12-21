using System.Diagnostics;
using System.Net;
using System.Text;
using Microsoft.Data.Sqlite;
using MSA.Analyzer.Tests.Hosting;
using MSA.Analyzer.Tests.Http;
using MSA.Backup;
using Xunit.Abstractions;

namespace MSA.Analyzer.Tests.Task032;

/// <summary>
/// TASK-032, tiêu chí hoàn thành: công cụ <c>MSA.Backup</c> (chạy như tiến trình riêng, đúng cách Task Scheduler gọi) tạo bản sao
/// <c>integrity_check=ok</c> trong khi ứng dụng đang nhận ghi qua HTTP; sau đó dừng ứng dụng, khôi phục bản sao và ứng dụng chạy được trên bản khôi phục.
/// </summary>
public sealed class BackupRestoreEndToEndTests(ITestOutputHelper output)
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

    private static async Task<int> CountStudiesAsync(string database)
    {
        await using var connection = new SqliteConnection($"Data Source={database};Mode=ReadOnly;Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM AnalysisStudies";
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }

    [Fact]
    public async Task OnlineBackupDuringHttpWrites_IsValid_AndRestoredCopyRunsTheApplication()
    {
        using var temp = new Task032Support.TempDir();
        var database = temp.Combine("MSAData", "msa-analyzer.db");
        var backupDir = temp.Combine("MSABackup");
        string backupFile;
        int created;
        await using (var app = await WebAppProcess.StartAsync(connectionString: $"Data Source={database};Default Timeout=30"))
        {
            using var stop = new CancellationTokenSource();
            var errors = new List<string>();
            var count = 0;
            var writers = Enumerable.Range(0, 3).Select(w => Task.Run(async () =>
            {
                using var client = app.CreateClient();
                var antiforgery = WebAppProcess.Antiforgery(await client.GetStringAsync("/Studies/Create"));
                for (var i = 0; !stop.IsCancellationRequested; i++)
                {
                    using var response = await client.PostAsync("/Studies/Create",
                        new FormUrlEncodedContent(Task032Support.StudyForm(antiforgery, $"Sao lưu khi ghi {w}-{i}")));
                    if (response.StatusCode == HttpStatusCode.Redirect) Interlocked.Increment(ref count);
                    else lock (errors) errors.Add($"{w}-{i}: HTTP {(int)response.StatusCode}");
                }
            })).ToArray();
            // TASK-034: không chờ mãi nếu mọi luồng ghi đã dừng vì lỗi (lỗi của chúng hiện ở Task.WhenAll bên dưới).
            while (Volatile.Read(ref count) < 20 && !writers.All(t => t.IsCompleted)) await Task.Delay(20);
            if (writers.All(t => t.IsCompleted)) await Task.WhenAll(writers);
            var before = Volatile.Read(ref count);
            var backupWatch = Stopwatch.StartNew();
            var (exit, toolOutput) = await RunToolAsync("backup", "--database", database, "--target", backupDir, "--kind", "predeploy");
            backupWatch.Stop();
            var after = Volatile.Read(ref count);
            await Task.Delay(300);
            stop.Cancel();
            await Task.WhenAll(writers);

            Assert.True(exit == BackupCli.Ok, toolOutput);
            output.WriteLine($"Sao lưu (tiến trình MSA.Backup, gồm khởi động .NET): {backupWatch.ElapsedMilliseconds} ms; ứng dụng nhận {after - before} lần tạo Study trong lúc đó.\n{toolOutput}");
            Assert.Empty(errors);
            Assert.True(after > before, "Ứng dụng phải nhận ghi trong lúc sao lưu.");
            Assert.Contains("integrity_check=ok; foreign_key_check=0", toolOutput);
            backupFile = Assert.Single(Directory.GetFiles(backupDir, "msa-analyzer_predeploy_*.db"));
            var verification = SqliteBackupTool.Verify(backupFile);
            Assert.True(verification.IsValid, SqliteBackupTool.Describe(verification));
            Assert.InRange(verification.Counts["AnalysisStudies"], before, after + 3);
            created = Volatile.Read(ref count);
            Assert.Equal(created, await CountStudiesAsync(database));

            // Ứng dụng đang chạy: khôi phục bị từ chối, CSDL không bị đổi.
            var (refused, refusedOutput) = await RunToolAsync("restore", "--backup", backupFile, "--database", database);
            Assert.True(refused == BackupCli.Failed, refusedOutput);
            Assert.Contains("CSDL đang được mở bởi tiến trình khác", refusedOutput);
        }
        SqliteConnection.ClearAllPools();
        var expected = SqliteBackupTool.Verify(backupFile).Counts["AnalysisStudies"];
        Assert.True(expected < created, "Bản sao phải cũ hơn dữ liệu cuối (có ghi sau khi sao lưu).");

        // Ứng dụng đã dừng: khôi phục (đo thời gian, so với RTO ≤ 1 giờ của PO-T3).
        var watch = Stopwatch.StartNew();
        var (restored, restoreOutput) = await RunToolAsync("restore", "--backup", backupFile, "--database", database);
        watch.Stop();
        Assert.True(restored == BackupCli.Ok, restoreOutput);
        output.WriteLine($"Khôi phục (tiến trình MSA.Backup, ứng dụng đã dừng): {watch.ElapsedMilliseconds} ms (RTO PO-T3 ≤ 1 giờ).\n{restoreOutput}");
        Assert.True(watch.Elapsed < TimeSpan.FromMinutes(2), $"Khôi phục mất {watch.Elapsed}.");
        Assert.Single(Directory.GetDirectories(Path.GetDirectoryName(database)!, "_before_restore_*"));
        Assert.Equal(expected, await CountStudiesAsync(database));

        await using (var app = await WebAppProcess.StartAsync(connectionString: $"Data Source={database};Default Timeout=30"))
        {
            using var client = app.CreateClient();
            Assert.Equal("Healthy", await client.GetStringAsync("/healthz"));
            using (var studies = await client.GetAsync("/Studies")) Assert.Equal(HttpStatusCode.OK, studies.StatusCode);
            using (var dashboard = await client.GetAsync("/Dashboard")) Assert.Equal(HttpStatusCode.OK, dashboard.StatusCode);
            // Ghi được trên bản khôi phục.
            var antiforgery = WebAppProcess.Antiforgery(await client.GetStringAsync("/Studies/Create"));
            using (var response = await client.PostAsync("/Studies/Create", new FormUrlEncodedContent(Task032Support.StudyForm(antiforgery, "Sau khôi phục"))))
                Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.DoesNotContain("fail:", app.Log);
        }
        SqliteConnection.ClearAllPools();
        Assert.Equal(expected + 1, await CountStudiesAsync(database));
    }
}
