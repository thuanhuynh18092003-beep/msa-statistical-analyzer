using System.Diagnostics;
using System.Net;
using System.Text;
using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Tests.Hosting;
using MSA.Analyzer.Tests.Http;
using MSA.Analyzer.Web.Hosting;

namespace MSA.Analyzer.Tests.Task034;

/// <summary>
/// TASK-034 (ADR-002 §4.5, §9 mục 7): lệnh <c>create-admin</c> chạy trên bản build thật (tiến trình con, CSDL tạm).
/// Tài khoản tạo ra là Quản trị và phải đổi mật khẩu ở lần đăng nhập đầu; mật khẩu không có trong mã, lấy từ biến môi trường hoặc stdin.
/// </summary>
public sealed class AdminCommandTests
{
    private sealed record Result(int ExitCode, string Output, string Error);

    private static async Task<Result> RunAsync(string databasePath, string? passwordVariable, string? stdin, params string[] commandArgs)
    {
        var info = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, WorkingDirectory = Path.GetDirectoryName(databasePath)!
        };
        info.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "MSA.Analyzer.Web.dll"));
        foreach (var arg in commandArgs) info.ArgumentList.Add(arg);
        foreach (var arg in new[] { "--environment", "Production", "--ConnectionStrings:AnalyzerDatabase", $"Data Source={databasePath}" }) info.ArgumentList.Add(arg);
        info.Environment.Remove(AdminCommand.PasswordVariable);
        foreach (var name in new[] { "ASPNETCORE_ENVIRONMENT", "DOTNET_ENVIRONMENT", "ASPNETCORE_URLS" }) info.Environment.Remove(name);
        if (passwordVariable is not null) info.Environment[AdminCommand.PasswordVariable] = passwordVariable;
        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        // DEV-FIX-063 (BUG-063): tiến trình con có thể đã thoát (mã 2) mà không đọc stdin; lỗi ghi pipe không làm đỏ ca.
        await ChildProcessInput.WriteLineAndCloseAsync(process, stdin);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await process.WaitForExitAsync(timeout.Token);
        return new(process.ExitCode, await output, await error);
    }

    [Fact]
    public async Task CreateAdmin_FromEnvironment_ThenFirstLoginMustChangePassword()
    {
        var work = TestTempDirectories.Create("msa-task034-");
        try
        {
            var database = Path.Combine(work, "admin.db");
            var result = await RunAsync(database, "Mat-khau-quan-tri-01", null, "create-admin", "--username", "quantri", "--display-name", "Quản trị nhà máy");
            Assert.True(result.ExitCode == 0, result.Output + result.Error);
            Assert.Contains("Đã tạo tài khoản Quản trị 'quantri'", result.Output);
            Assert.Contains("Khuyến nghị: tạo thêm ít nhất một tài khoản Quản trị", result.Output);
            Assert.DoesNotContain("Mat-khau-quan-tri-01", result.Output + result.Error);

            // Trùng tên: mã 2, không tạo thêm.
            var duplicate = await RunAsync(database, "Mat-khau-quan-tri-02", null, "create-admin", "--username", "QUANTRI");
            Assert.Equal(2, duplicate.ExitCode);
            Assert.Contains("đã tồn tại", duplicate.Error);

            // Mật khẩu qua stdin (chuyển hướng), tên hiển thị mặc định.
            var piped = await RunAsync(database, null, "Mat-khau-quan-tri-03", "create-admin", "--username", "quantri2");
            Assert.True(piped.ExitCode == 0, piped.Output + piped.Error);
            Assert.DoesNotContain("Khuyến nghị", piped.Output);

            await using var app = await WebAppProcess.StartAsync(connectionString: $"Data Source={database}");
            MSA.Analyzer.Infrastructure.Identity.UserAccountSummary account;
            await using (var provider = TestAuth.IdentityServices($"Data Source={database};Pooling=False"))
            await using (var scope = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.CreateAsyncScope(provider))
            {
                var accounts = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions
                    .GetRequiredService<MSA.Analyzer.Infrastructure.Identity.UserAdministrationService>(scope.ServiceProvider);
                account = (await accounts.ListAsync()).Single(x => x.UserName == "quantri2");
            }
            Assert.Equal("Quản trị hệ thống", account.DisplayName);
            Assert.True(account.MustChangePassword);
            Assert.Equal([Roles.Admin], account.Roles);

            using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = true, CookieContainer = new CookieContainer() })
            { BaseAddress = app.BaseAddress };
            using (var login = await TestAuth.PostLoginAsync(client, "quantri", "Mat-khau-quan-tri-01"))
            {
                Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
                Assert.StartsWith("/Account/ChangePassword", login.Headers.Location!.OriginalString);
            }
            using (var users = await client.GetAsync("/Admin/Users"))
            {
                Assert.Equal(HttpStatusCode.Redirect, users.StatusCode);
                Assert.StartsWith("/Account/ChangePassword", users.Headers.Location!.OriginalString);
            }
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            TestTempDirectories.TryDelete(work);
        }
    }

    [Theory]
    // DEV-FIX-057 (QS-10): mật khẩu thiếu hoặc không đạt chính sách bị từ chối trước khi tạo/migrate tệp CSDL (trước đây CSDL mới được tạo rồi mới báo lỗi);
    // dòng "CSDL:" vẫn được in vì host đã dựng.
    [InlineData(null, "", new[] { "create-admin", "--username", "qt" }, "Chưa có mật khẩu", false)]
    [InlineData("ngan", null, new[] { "create-admin", "--username", "qt" }, "Mật khẩu phải có ít nhất 10 ký tự.", false)]
    [InlineData("QT-Ten-Dai-01", null, new[] { "create-admin", "--username", "qt-ten-dai-01" }, "Mật khẩu không được trùng tên đăng nhập.", false)]
    // DEV-FIX-039A: lỗi tham số bị từ chối trước khi dựng host, nên chưa có tệp CSDL nào được tạo/áp migration.
    [InlineData("Mat-khau-du-dai", null, new[] { "create-admin" }, "Thiếu --username", true)]
    [InlineData("Mat-khau-du-dai", null, new[] { "create-admin", "--user", "qt" }, "Tham số không hợp lệ: --user", true)]
    public async Task CreateAdmin_InvalidInput_ExitCode2_NoAccount(string? variable, string? stdin, string[] args, string message, bool rejectedBeforeHost)
    {
        var work = TestTempDirectories.Create("msa-task034-");
        try
        {
            var database = Path.Combine(work, "admin.db");
            var result = await RunAsync(database, variable, stdin, args);
            Assert.True(result.ExitCode == 2, $"{result.ExitCode}: {result.Output}{result.Error}");
            Assert.Contains(message, result.Error);
            Assert.False(File.Exists(database));
            Assert.Empty(Directory.GetFiles(work, "admin.db*"));
            if (rejectedBeforeHost)
            {
                Assert.DoesNotContain("CSDL:", result.Output);
                return;
            }
            Assert.Contains($"CSDL: {database} (theo --ConnectionStrings:AnalyzerDatabase trên dòng lệnh)", result.Output);
            if (variable is not null) Assert.DoesNotContain(variable, result.Output + result.Error);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            TestTempDirectories.TryDelete(work);
        }
    }

    [Theory]
    [InlineData("--ConnectionStrings:AnalyzerDatabase", true)]
    [InlineData("--environment", true)]
    [InlineData("--urls=http://x", true)]
    [InlineData("--username", false)]
    [InlineData("--user", false)]
    [InlineData("quantri", false)]
    public void HostSettings_AreRecognized(string argument, bool host) => Assert.Equal(host, AdminCommand.IsHostSetting(argument));
}
