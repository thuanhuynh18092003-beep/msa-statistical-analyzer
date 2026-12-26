using System.Diagnostics;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Identity;
using MSA.Analyzer.Tests.Hosting;
using MSA.Analyzer.Tests.Task034;
using MSA.Analyzer.Web.Hosting;

namespace MSA.Analyzer.Tests.DevFix055;

/// <summary>
/// DEV-FIX-055. BUG-055: khi chạy lệnh một lần, tham số cấu hình host chỉ nhận khóa trong danh sách trắng; khóa gõ sai/lạ (nhất là gần
/// <c>ConnectionStrings:*</c>) → mã 2, thông điệp nêu khóa sai và khóa đúng. Khởi động web (không lệnh) không bị ảnh hưởng.
/// BUG-056: tham số của <c>create-admin</c> (tên đăng nhập, tên hiển thị) được kiểm trước khi dựng host, không tạo/migrate tệp CSDL.
/// </summary>
public sealed class DevFix055CommandLineTests
{
    private const string Cs = "--ConnectionStrings:AnalyzerDatabase";
    private const string Recompute = RecomputeStatusCommand.Name;
    private const string Admin = AdminCommand.Name;
    private const string X = "Data Source=C:\\du-lieu\\X.db";

    // ---------- BUG-055: danh sách trắng khóa host của lệnh ----------

    /// <summary>Khóa gõ sai/lạ: bị từ chối với cả hai lệnh, thông điệp nêu khóa sai, gợi ý khóa đúng (khi có) và kèm cú pháp.</summary>
    [Theory]
    [InlineData("--ConnectionString:AnalyzerDatabase", "Khóa cấu hình không được chấp nhận cho lệnh {0}: --ConnectionString:AnalyzerDatabase. Khóa chuỗi kết nối đúng: --ConnectionStrings:AnalyzerDatabase")]
    [InlineData("--ConnectionStrings:AnalyzerDB", "Khóa cấu hình không được chấp nhận cho lệnh {0}: --ConnectionStrings:AnalyzerDB. Khóa chuỗi kết nối đúng: --ConnectionStrings:AnalyzerDatabase")]
    [InlineData("--ConnectionStrings:AnalyzerDatabase ", "Khóa cấu hình không được chấp nhận cho lệnh {0}: --ConnectionStrings:AnalyzerDatabase . Tên khóa có khoảng trắng ở đầu hoặc cuối; khóa đúng: --ConnectionStrings:AnalyzerDatabase.")]
    [InlineData("--connectionstrings:analyzerdatabase\t", "Tên khóa có khoảng trắng ở đầu hoặc cuối; khóa đúng: --ConnectionStrings:AnalyzerDatabase.")]
    [InlineData("--ConnectionStrings: AnalyzerDatabase", "Khóa chuỗi kết nối đúng: --ConnectionStrings:AnalyzerDatabase")]
    [InlineData("--ConnectionStrings::AnalyzerDatabase", "Khóa chuỗi kết nối đúng: --ConnectionStrings:AnalyzerDatabase")]
    [InlineData("--ConnectionStrings:AnalyzerDatabase2", "Khóa chuỗi kết nối đúng: --ConnectionStrings:AnalyzerDatabase")]
    [InlineData("--ConnectionStrings:DefaultConnection", "Khóa chuỗi kết nối đúng: --ConnectionStrings:AnalyzerDatabase")]
    [InlineData("--ConnectionStrings:", "Khóa chuỗi kết nối đúng: --ConnectionStrings:AnalyzerDatabase")]
    [InlineData("--Database:WriteGat:Enabled", "Khóa cấu hình không được chấp nhận cho lệnh {0}: --Database:WriteGat:Enabled. Khóa được chấp nhận: --ConnectionStrings:AnalyzerDatabase, --environment")]
    [InlineData("--Database::Enabled", "Tên khóa có đoạn rỗng giữa hai dấu ':'.")]
    [InlineData("--Logging:LogLevel:", "--Logging:LogLevel:. Tên khóa có đoạn rỗng giữa hai dấu ':'.")]
    [InlineData("--Logging:LogLevel: Default", "Khóa cấu hình không được chấp nhận cho lệnh {0}: --Logging:LogLevel: Default.")]
    [InlineData("--Kestrel:Limits:MaxConcurrentConnections", "Khóa cấu hình không được chấp nhận cho lệnh {0}: --Kestrel:Limits:MaxConcurrentConnections.")]
    [InlineData("--RateLimiting:LoginPermitLimit", "Khóa cấu hình không được chấp nhận cho lệnh {0}: --RateLimiting:LoginPermitLimit.")]
    [InlineData("--ConnectionStrings__AnalyzerDatabase", "Khóa chuỗi kết nối đúng: --ConnectionStrings:AnalyzerDatabase")]
    [InlineData("--environment ", "Tên khóa có khoảng trắng ở đầu hoặc cuối; khóa đúng: --environment.")]
    [InlineData("--AllowedHosts", "Tham số không hợp lệ: --AllowedHosts")]
    public void Parse_UnknownOrMistypedHostKey_IsRejected_BothCommands(string key, string message)
    {
        foreach (var (command, rest) in new[] { (Recompute, new[] { "--apply", "--yes" }), (Admin, new[] { "--username", "qc.cmd" }) })
        {
            foreach (var args in new[] { (string[])[command, key, X, .. rest], [command, .. rest, $"{key}={X}"] })
            {
                var parsed = CommandLineArguments.Parse(args);
                Assert.NotNull(parsed.Error);
                Assert.Contains(string.Format(System.Globalization.CultureInfo.InvariantCulture, message, command), parsed.Error);
                Assert.Contains(" Cú pháp: " + command, parsed.Error);
                Assert.Empty(parsed.HostArgs);
                Assert.False(parsed.DatabaseOnCommandLine);
            }
        }
    }

    /// <summary>Thông điệp khóa lạ liệt kê toàn bộ danh sách trắng và nói rõ không mở/ghi tệp.</summary>
    [Fact]
    public void Parse_RejectedKey_MessageListsAcceptedKeys()
    {
        var error = CommandLineArguments.Parse([Recompute, "--ConnectionString:AnalyzerDatabase", X, "--apply"]).Error!;
        Assert.Contains("Không mở hay ghi tệp nào.", error);
        foreach (var key in CommandLineArguments.CommandHostKeys) Assert.Contains("--" + key, error);
        Assert.Contains("--Logging:LogLevel:<hạng mục>", error);
    }

    public static TheoryData<string> AcceptedKeys()
    {
        var data = new TheoryData<string>();
        foreach (var key in CommandLineArguments.CommandHostKeys) data.Add(key);
        data.Add(CommandLineArguments.DatabaseKey.ToUpperInvariant());
        data.Add("connectionstrings:analyzerdatabase");
        data.Add("ContentRoot");
        data.Add("Logging:LogLevel:Default");
        data.Add("logging:loglevel:Microsoft.EntityFrameworkCore.Database.Command");
        return data;
    }

    /// <summary>Khóa trong danh sách trắng (không phân biệt hoa thường) vẫn tới host như DEV-FIX-039A, ở cả hai dạng "--k v" và "--k=v".</summary>
    [Theory]
    [MemberData(nameof(AcceptedKeys))]
    public void Parse_AcceptedHostKey_IsPassedToHost_BothCommands(string key)
    {
        Assert.True(CommandLineArguments.IsAcceptedCommandHostKey(key));
        // DEV-FIX-057 (BUG-059): --applicationName chỉ nhận đúng tên gói.
        var value = string.Equals(key, "applicationName", StringComparison.OrdinalIgnoreCase) ? CommandLineArguments.ApplicationName : "gia-tri";
        foreach (var (command, rest) in new[] { (Recompute, new[] { "--apply" }), (Admin, new[] { "--username", "qc.cmd" }) })
        {
            var spaced = CommandLineArguments.Parse([command, $"--{key}", value, .. rest]);
            Assert.True(spaced.Error is null, spaced.Error);
            Assert.Equal([$"--{key}={value}"], spaced.HostArgs);
            var equals = CommandLineArguments.Parse([command, .. rest, $"--{key}={value}"]);
            Assert.True(equals.Error is null, equals.Error);
            Assert.Equal([$"--{key}={value}"], equals.HostArgs);
        }
    }

    /// <summary>Danh sách trắng gồm các khóa mà đường chạy của lệnh thật sự đọc (hằng trong mã), không có khóa thừa của web.</summary>
    [Fact]
    public void CommandHostKeys_ContainKeysReadByCommandPath()
    {
        foreach (var key in new[] { CommandLineArguments.DatabaseKey, DeploymentSettings.KeysPathKey, DeploymentSettings.LogFilePathKey })
            Assert.True(CommandLineArguments.IsAcceptedCommandHostKey(key), key);
        foreach (var key in new[] { "Kestrel:Limits:MaxConcurrentConnections", "Reports:FontPath", "Authentication:IdleTimeoutMinutes", "AllowedHosts", "Hsts:MaxAgeDays" })
            Assert.False(CommandLineArguments.IsAcceptedCommandHostKey(key), key);
        Assert.False(CommandLineArguments.IsAcceptedCommandHostKey(CommandLineArguments.DatabaseKey + " "));
        Assert.False(CommandLineArguments.IsAcceptedCommandHostKey(" " + CommandLineArguments.DatabaseKey));
    }

    /// <summary>Ranh giới: khởi động web (không lệnh) không áp danh sách trắng — đối số giữ nguyên, kể cả khóa gõ sai hay khóa của web.</summary>
    [Fact]
    public void Parse_NoCommand_WebKeepsEveryKey_Unchanged()
    {
        string[] args =
        [
            "--ConnectionString:AnalyzerDatabase", X, "--Kestrel:Limits:MaxConcurrentConnections", "100", "--AllowedHosts", "127.0.0.1",
            "--RateLimiting:LoginPermitLimit", "5", "--urls", "http://127.0.0.1:5000", "/Reports:FontPath=C:\\f.ttf", "--ConnectionStrings:AnalyzerDatabase ", X
        ];
        var parsed = CommandLineArguments.Parse(args);
        Assert.Null(parsed.Error);
        Assert.Null(parsed.Command);
        Assert.Same(args, parsed.HostArgs);
    }

    // ---------- BUG-056: tham số create-admin kiểm trước khi dựng host ----------

    [Theory]
    [InlineData(new[] { Admin, "--username", "" }, "Giá trị của --username trống.")]
    [InlineData(new[] { Admin, "--username", "   " }, "Giá trị của --username trống.")]
    [InlineData(new[] { Admin, "--username=" }, "Giá trị của --username trống.")]
    [InlineData(new[] { Admin, "--username=\t" }, "Giá trị của --username trống.")]
    [InlineData(new[] { Admin, "--username", "quản.trị" }, "Tên đăng nhập 'quản.trị' không hợp lệ: chỉ dùng chữ cái không dấu, chữ số và các ký tự - . _ @.")]
    [InlineData(new[] { Admin, "--username", "qc cmd" }, "Tên đăng nhập 'qc cmd' không hợp lệ")]
    [InlineData(new[] { Admin, "--username", "qc/cmd" }, "Tên đăng nhập 'qc/cmd' không hợp lệ")]
    [InlineData(new[] { Admin, "--username", "qc.cmd", "--display-name", "   ", "--username", "x" }, "Tham số --username lặp lại.")]
    public void Parse_CreateAdmin_InvalidNames_Rejected(string[] args, string message)
    {
        var parsed = CommandLineArguments.Parse([.. args, Cs, X]);
        Assert.NotNull(parsed.Error);
        Assert.StartsWith(message, parsed.Error);
        Assert.Contains(" Cú pháp: create-admin", parsed.Error);
        Assert.Empty(parsed.HostArgs);
    }

    [Fact]
    public void Parse_CreateAdmin_LengthLimits()
    {
        Assert.Null(CommandLineArguments.Parse([Admin, "--username", new string('a', 50), "--display-name", new string('b', 100)]).Error);
        Assert.StartsWith("Tên đăng nhập tối đa 50 ký tự.", CommandLineArguments.Parse([Admin, "--username", new string('a', 51)]).Error);
        Assert.StartsWith("Tên hiển thị tối đa 100 ký tự.", CommandLineArguments.Parse([Admin, "--username", "qt", "--display-name", new string('b', 101)]).Error);
        // Khoảng trắng đầu/cuối bị cắt như CreateAsync: 50 ký tự + khoảng trắng vẫn hợp lệ.
        Assert.Null(CommandLineArguments.Parse([Admin, "--username", $"  {new string('a', 50)}  "]).Error);
        // --display-name trống: dùng tên mặc định như trước (không phải lỗi).
        Assert.Null(CommandLineArguments.Parse([Admin, "--username", "qt", "--display-name", ""]).Error);
        Assert.Null(CommandLineArguments.Parse([Admin, "--username", "qt", "--display-name=   "]).Error);
        // recompute-study-status không có tham số giá trị: không bị ảnh hưởng.
        Assert.Null(CommandLineArguments.Parse([Recompute, "--apply", Cs, X]).Error);
    }

    /// <summary>Kiểm trước (không CSDL) và CreateAsync (CSDL thật) cho cùng kết luận với từng tên.</summary>
    [Fact]
    public async Task ValidateNewAccountNames_AgreesWithCreateAsync()
    {
        var work = TestTempDirectories.Create("msa-task034-");
        try
        {
            var path = Path.Combine(work, "names.db");
            var connection = $"Data Source={path};Pooling=False";
            await using (var db = new AnalyzerDbContext(new DbContextOptionsBuilder<AnalyzerDbContext>()
                             .UseSqlite(connection).Options))
                await db.Database.MigrateAsync();
            var cases = new (string User, string Display)[]
            {
                ("quantri", "Quản trị"), ("  qt.a-b_c@x  ", "Tên"), ("", "Tên"), ("   ", "Tên"), (new string('a', 50), "Tên"), (new string('a', 51), "Tên"),
                ("quản", "Tên"), ("qt cmd", "Tên"), ("qt+1", "Tên"), ("qt2", new string('b', 100)), ("qt3", new string('b', 101)), ("qt4", "  ")
            };
            await using var provider = TestAuth.IdentityServices(connection);
            foreach (var (user, display) in cases)
            {
                var pre = UserAdministrationService.ValidateNewAccountNames(user, display);
                await using var scope = provider.CreateAsyncScope();
                var service = scope.ServiceProvider.GetRequiredService<UserAdministrationService>();
                string? created = null;
                try { created = await service.CreateAsync(user, display, [Roles.Admin], "Mat-khau-kiem-thu-01"); }
                catch (UserAdministrationException e) { Assert.Contains(pre.FirstOrDefault() ?? "(không có lỗi kiểm trước)", e.Errors); }
                Assert.True((pre.Count == 0) == (created is not null), $"'{user}'/'{display}': kiểm trước {string.Join(" | ", pre)}; tạo {(created is null ? "lỗi" : "được")}");
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TestTempDirectories.TryDelete(work);
        }
    }

    // ---------- Tiến trình thật: CSDL chưa tồn tại không bị tạo ----------

    private static async Task<(int Exit, string Output, string Error)> RunProcessAsync(string workDirectory, string environmentDatabase, params string[] args)
    {
        var info = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, WorkingDirectory = workDirectory
        };
        info.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "MSA.Analyzer.Web.dll"));
        foreach (var arg in args) info.ArgumentList.Add(arg);
        foreach (var name in new[] { "ASPNETCORE_ENVIRONMENT", "DOTNET_ENVIRONMENT", "ASPNETCORE_URLS" }) info.Environment.Remove(name);
        info.Environment["ConnectionStrings__AnalyzerDatabase"] = $"Data Source={environmentDatabase}";
        info.Environment["ASPNETCORE_URLS"] = "http://127.0.0.1:0";
        info.Environment[AdminCommand.PasswordVariable] = "Mat-khau-kiem-thu-01";
        using var job = ChildProcessJob.Create();
        using var process = Process.Start(info)!;
        job.Assign(process);
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        // DEV-FIX-063 (BUG-063): tiến trình con có thể đã thoát (mã 2) trước khi stdin được đóng.
        await ChildProcessInput.WriteLineAndCloseAsync(process, null);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await process.WaitForExitAsync(timeout.Token);
        return (process.ExitCode, await output, await error);
    }

    /// <summary>
    /// BUG-056 bước 1–3 (X chưa tồn tại) và BUG-055 A21 trên bản build thật: mã 2, không có tệp nào được tạo (X, Y, -wal, -shm, .instance),
    /// không in dòng "CSDL:". Đối chứng: tham số đúng thì tạo X và tài khoản (mã 0).
    /// </summary>
    [Fact]
    public async Task Process_CreateAdmin_InvalidArguments_DatabaseNotCreated()
    {
        var work = TestTempDirectories.Create("msa-task034-");
        try
        {
            var cases = new (string Name, Func<string, string[]> Args, string Message)[]
            {
                ("A12 --username \"\"", x => [Admin, "--username", "", Cs, $"Data Source={x}"], "Giá trị của --username trống."),
                ("A13 --username khoảng trắng", x => [Admin, "--username", "   ", Cs, $"Data Source={x}"], "Giá trị của --username trống."),
                ("--username= trống", x => [Admin, "--username=", Cs, $"Data Source={x}"], "Giá trị của --username trống."),
                ("--username quá dài", x => [Admin, "--username", new string('a', 51), Cs, $"Data Source={x}"], "Tên đăng nhập tối đa 50 ký tự."),
                ("--username ký tự cấm", x => [Admin, "--username", "quản.trị", Cs, $"Data Source={x}"], "Tên đăng nhập 'quản.trị' không hợp lệ"),
                ("--display-name quá dài", x => [Admin, "--username", "qt", "--display-name", new string('b', 101), Cs, $"Data Source={x}"], "Tên hiển thị tối đa 100 ký tự."),
                ("A21 khóa gõ sai", x => [Admin, "--username", "qc.cmd", "--ConnectionString:AnalyzerDatabase", $"Data Source={x}"], "--ConnectionString:AnalyzerDatabase"),
                ("khóa có khoảng trắng cuối", x => [Admin, "--username", "qc.cmd", Cs + " ", $"Data Source={x}"], "Tên khóa có khoảng trắng ở đầu hoặc cuối"),
            };
            for (var i = 0; i < cases.Length; i++)
            {
                var (name, build, message) = cases[i];
                var directory = Directory.CreateDirectory(Path.Combine(work, "C" + i)).FullName;
                var x = Path.Combine(directory, "X.db");
                var y = Path.Combine(directory, "Y.db");
                var result = await RunProcessAsync(directory, y, build(x));
                var detail = $"{name}: exit={result.Exit}\n{result.Output}\n{result.Error}";
                Assert.True(result.Exit == 2, detail);
                Assert.Contains(message, result.Error);
                Assert.Empty(Directory.GetFiles(directory));
                Assert.DoesNotContain("CSDL:", result.Output);
            }

            var okDirectory = Directory.CreateDirectory(Path.Combine(work, "OK")).FullName;
            var okX = Path.Combine(okDirectory, "X.db");
            var ok = await RunProcessAsync(okDirectory, Path.Combine(okDirectory, "Y.db"), Admin, "--username", "qc.cmd", Cs, $"Data Source={okX}");
            SqliteConnection.ClearAllPools();
            Assert.True(ok.Exit == 0, ok.Output + ok.Error);
            Assert.True(File.Exists(okX));
            Assert.False(File.Exists(Path.Combine(okDirectory, "Y.db")));
            Assert.Contains($"CSDL: {okX} (theo --ConnectionStrings:AnalyzerDatabase trên dòng lệnh)", ok.Output);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TestTempDirectories.TryDelete(work);
        }
    }

    /// <summary>Đối chứng cấu hình: khóa đúng được host đọc thành chuỗi kết nối (đường đi như Program.cs).</summary>
    [Fact]
    public void AcceptedKey_IsReadAsConnectionString_MistypedKeyWouldNotBe()
    {
        var parsed = CommandLineArguments.Parse([Recompute, "--connectionstrings:ANALYZERDATABASE", X]);
        Assert.Null(parsed.Error);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [CommandLineArguments.DatabaseKey] = "Data Source=C:\\du-lieu\\Y.db" })
            .AddCommandLine(parsed.HostArgs).Build();
        Assert.Equal(X, configuration.GetConnectionString("AnalyzerDatabase"));
        // Nguyên nhân BUG-055: khóa gõ sai đi thẳng vào bộ đọc của .NET thì chuỗi kết nối vẫn là Y (cấu hình môi trường).
        var raw = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [CommandLineArguments.DatabaseKey] = "Data Source=C:\\du-lieu\\Y.db" })
            .AddCommandLine(["--ConnectionString:AnalyzerDatabase=" + X]).Build();
        Assert.Equal("Data Source=C:\\du-lieu\\Y.db", raw.GetConnectionString("AnalyzerDatabase"));
    }
}
