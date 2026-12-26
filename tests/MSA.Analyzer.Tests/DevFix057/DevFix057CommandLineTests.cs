using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Entities;
using MSA.Analyzer.Infrastructure.Identity;
using MSA.Analyzer.Tests.Hosting;
using MSA.Analyzer.Tests.Task034;
using MSA.Analyzer.Web.Hosting;

namespace MSA.Analyzer.Tests.DevFix057;

/// <summary>
/// DEV-FIX-057 cho lệnh một lần (<c>recompute-study-status</c>, <c>create-admin</c>):
/// BUG-057 — <c>--ASPNETCORE_ENVIRONMENT</c>/<c>--DOTNET_ENVIRONMENT</c> không đổi môi trường host nên bị từ chối (mã 2, gợi ý <c>--environment</c>);
/// BUG-058 — thông điệp lỗi dòng lệnh không in giá trị (mật khẩu, chuỗi kết nối);
/// BUG-059 — cấu hình sai khi dựng host → mã 2, một dòng tiếng Việt, không stack trace, không tạo tệp; <c>--applicationName</c> chỉ nhận tên gói;
/// QS-10 — mật khẩu <c>create-admin</c> kiểm theo chính sách Identity trước khi tạo/migrate CSDL; QS-12 — hạng mục LogLevel có ':' hoặc '.'.
/// Khởi động web (không lệnh) không đổi hành vi.
/// </summary>
public sealed class DevFix057CommandLineTests
{
    private const string Cs = "--ConnectionStrings:AnalyzerDatabase";
    private const string Recompute = RecomputeStatusCommand.Name;
    private const string Admin = AdminCommand.Name;
    private const string X = "Data Source=C:\\du-lieu\\X.db";
    private const string Secret = "Secr3t-QC-057-xyz";
    /// <summary>
    /// DEV-FIX-063 r2 (QS-063-2): mật khẩu ngắn mẫu (7 ký tự, &lt; 10 nên bị chính sách từ chối). Có ký tự ngoài hex, chữ hoa, dấu tiếng Việt và "!",
    /// nên không thể là chuỗi con của đường dẫn thư mục tạm (GUID hex chữ thường) mà ca in ra trong dòng "CSDL: …". Trước là "abc" (khớp nhầm khoảng 0,7%).
    /// </summary>
    internal const string ShortPassword = "Mật-ZQ!";

    private static readonly (string Command, string[] Tail)[] BothCommands =
        [(Recompute, ["--apply", "--yes"]), (Admin, ["--username", "qc.cmd"])];

    // ---------- BUG-057 ----------

    [Theory]
    [InlineData("--ASPNETCORE_ENVIRONMENT", "ASPNETCORE_ENVIRONMENT")]
    [InlineData("--DOTNET_ENVIRONMENT", "DOTNET_ENVIRONMENT")]
    [InlineData("--aspnetcore_environment", "ASPNETCORE_ENVIRONMENT")]
    [InlineData("--Dotnet_Environment", "DOTNET_ENVIRONMENT")]
    public void Parse_EnvironmentVariableKeysOnCommandLine_Rejected_SuggestEnvironment(string key, string variable)
    {
        Assert.False(CommandLineArguments.IsAcceptedCommandHostKey(key[2..]));
        Assert.DoesNotContain(key[2..], CommandLineArguments.CommandHostKeys, StringComparer.OrdinalIgnoreCase);
        foreach (var (command, rest) in BothCommands)
            foreach (var args in new[] { (string[])[command, key, "Development", Cs, X, .. rest], [command, .. rest, $"{key}=Development", Cs, X] })
            {
                var parsed = CommandLineArguments.Parse(args);
                Assert.NotNull(parsed.Error);
                Assert.StartsWith($"Khóa cấu hình không được chấp nhận cho lệnh {command}: {key}.", parsed.Error);
                Assert.Contains("dùng --environment <tên>, ví dụ --environment Production, hoặc đặt biến môi trường " + variable + " trước khi chạy.", parsed.Error);
                Assert.DoesNotContain("--ASPNETCORE_ENVIRONMENT,", parsed.Error);
                Assert.Empty(parsed.HostArgs);
            }
    }

    /// <summary>
    /// Căn cứ BUG-057 trên host thật: với cùng biến môi trường, đối số <c>--environment</c> (khóa còn trong danh sách) đổi <c>EnvironmentName</c>,
    /// còn <c>--ASPNETCORE_ENVIRONMENT</c>/<c>--DOTNET_ENVIRONMENT</c> trên dòng lệnh thì không — nên chỉ có hai khả năng: có hiệu lực hoặc bị từ chối.
    /// </summary>
    [Fact]
    public void Host_EnvironmentKey_ChangesEnvironment_PrefixedKeysOnCommandLineDoNot()
    {
        var work = TestTempDirectories.Create("msa-task039-");
        try
        {
            string Name(params string[] args) =>
                WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ContentRootPath = work }).Environment.EnvironmentName;
            var baseline = Name();
            const string target = "KiemThuMoiTruong057";
            Assert.Equal(target, Name(CommandLineArguments.Parse([Recompute, "--environment", target]).HostArgs));
            Assert.Equal(target, Name(CommandLineArguments.Parse([Admin, "--username", "qt", "--ENVIRONMENT=" + target]).HostArgs));
            Assert.Equal(baseline, Name("--ASPNETCORE_ENVIRONMENT=" + target));
            Assert.Equal(baseline, Name("--DOTNET_ENVIRONMENT=" + target));
        }
        finally
        {
            TestTempDirectories.TryDelete(work);
        }
    }

    // ---------- BUG-058: không in giá trị ----------

    public static TheoryData<string, string[], string> SecretForms() => new()
    {
        { "S01 --password=", [Admin, "--username", "qc.cmd", "--password=" + Secret, Cs, X], "Tham số không hợp lệ: --password." },
        { "S02 --password cách", [Admin, "--username", "qc.cmd", "--password", Secret, Cs, X], "Tham số không hợp lệ: --password." },
        { "S03 --MSA_ADMIN_PASSWORD=", [Admin, "--username", "qc.cmd", "--MSA_ADMIN_PASSWORD=" + Secret], "Tham số không hợp lệ: --MSA_ADMIN_PASSWORD." },
        { "S04 dạng biến môi trường có Password=", [Recompute, $"--ConnectionStrings__AnalyzerDatabase=Data Source=C:\\x.db;Password={Secret}", "--apply", "--yes"],
            "Tham số không hợp lệ: --ConnectionStrings__AnalyzerDatabase. Khóa chuỗi kết nối đúng: --ConnectionStrings:AnalyzerDatabase" },
        { "S05 khóa gõ sai có Password=", [Recompute, $"--ConnectionString:AnalyzerDatabase=Data Source=C:\\x.db;Password={Secret}"],
            "Khóa cấu hình không được chấp nhận cho lệnh recompute-study-status: --ConnectionString:AnalyzerDatabase." },
        { "S06 đối số vị trí", [Admin, "--username", "qc.cmd", Cs, X, Secret], "Tham số không hợp lệ: đối số thứ 6 không có tiền tố -- (17 ký tự, không in nội dung vì có thể là mật khẩu)." },
        { "S07 thiếu giá trị, kế tiếp có Password=", [Admin, "--username", "qc.cmd", "--display-name", $"{Cs}=Data Source=C:\\x.db;Password={Secret}"],
            "Thiếu giá trị cho --display-name (đối số kế tiếp là '--ConnectionStrings:AnalyzerDatabase=…')." },
        { "vị trí có '='", [Recompute, "Password=" + Secret], "Tham số không hợp lệ: đối số thứ 2 'Password=…' không có tiền tố -- (không in giá trị)." },
        { "gạch dài có '='", [Recompute, "—password=" + Secret], "Tham số không hợp lệ: —password=…." },
        { "cờ có giá trị", [Recompute, "--apply=" + Secret], "--apply không nhận giá trị." },
        { "--=giá trị", [Recompute, "--=" + Secret], "Tham số không hợp lệ: --." },
        { "applicationName lạ", [Recompute, "--applicationName", Secret], "Giá trị của --applicationName không hợp lệ: chỉ nhận đúng tên gói MSA.Analyzer.Web" },
        { "khóa ngoài danh sách", [Admin, "--username", "qc.cmd", "--Authentication:Secret", Secret], "Khóa cấu hình không được chấp nhận cho lệnh create-admin: --Authentication:Secret." },
    };

    [Theory]
    [MemberData(nameof(SecretForms))]
    public void Parse_ErrorMessage_DoesNotContainValue(string name, string[] args, string message)
    {
        var parsed = CommandLineArguments.Parse(args);
        Assert.True(parsed.Error is not null, name);
        Assert.StartsWith(message, parsed.Error);
        Assert.DoesNotContain(Secret, parsed.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(" Cú pháp: " + args[0], parsed.Error);
    }

    [Theory]
    [InlineData("—apply", 1, "—apply")]
    [InlineData("–apply=1", 1, "–apply=…")]
    [InlineData("−apply", 1, "−apply")]
    [InlineData("-apply", 1, "-apply")]
    [InlineData("/apply", 1, "/apply")]
    [InlineData("--", 1, "--")]
    [InlineData("thua", 2, "đối số thứ 3 không có tiền tố -- (4 ký tự, không in nội dung vì có thể là mật khẩu)")]
    [InlineData("", 1, "đối số thứ 2 không có tiền tố -- (0 ký tự, không in nội dung vì có thể là mật khẩu)")]
    [InlineData("=abc", 1, "đối số thứ 2 không có tiền tố -- (4 ký tự, không in nội dung vì có thể là mật khẩu)")]
    [InlineData("Data Source=C:\\x.db", 4, "đối số thứ 5 'Data Source=…' không có tiền tố -- (không in giá trị)")]
    [InlineData("-P@ss!word", 3, "đối số thứ 4 không có tiền tố -- (10 ký tự, không in nội dung vì có thể là mật khẩu)")]
    [InlineData("/Secr3t?=x", 1, "đối số thứ 2 không có tiền tố -- (10 ký tự, không in nội dung vì có thể là mật khẩu)")]
    [InlineData("-- ConnectionStrings:AnalyzerDatabase", 1, "đối số thứ 2 không có tiền tố -- (37 ký tự, không in nội dung vì có thể là mật khẩu)")]
    [InlineData("P@ss=word!", 1, "đối số thứ 2 không có tiền tố -- (10 ký tự, không in nội dung vì có thể là mật khẩu)")]
    public void DescribeArgument_PrintsNameOrPosition_NeverValue(string argument, int index, string expected) =>
        Assert.Equal(expected, CommandLineArguments.DescribeArgument(argument, index));

    // ---------- BUG-059: dựng host thất bại ----------

    [Fact]
    public void Describe_ConfigurationValidatorMessage_OneLineVietnamese_ValueMasked()
    {
        var parsed = CommandLineArguments.Parse([Recompute, "--Database:WriteGate:Enabled", "abc", Cs, X]);
        Assert.Null(parsed.Error);
        var exception = Assert.Throws<InvalidOperationException>(() => DeploymentSettings.Read(
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["DataProtection:ProtectKeysWithDpapi"] = "abc" }).Build(), "C:\\app"));
        var message = CommandHostFailure.Describe(parsed, exception, _ => null);
        Assert.Equal("Không đọc được cấu hình cho lệnh recompute-study-status: Cấu hình 'DataProtection:ProtectKeysWithDpapi' = '…' không hợp lệ: " +
            "phải là true hoặc false. Sửa khóa hoặc giá trị (trên dòng lệnh hoặc biến môi trường) rồi chạy lại. Chưa mở hay tạo tệp CSDL.", message);
    }

    [Fact]
    public void Describe_OtherException_HasVietnameseMainSentence_DetailMasked_OneLine()
    {
        var parsed = CommandLineArguments.Parse([Admin, "--username", "qt", Cs, $"Data Source=C:\\x.db;Password={Secret}", "--contentRoot", "D:\\khong-co"]);
        Assert.Null(parsed.Error);
        var detail = $"Lỗi giả\r\nchuỗi Data Source=C:\\x.db;Password={Secret} pwd = {Secret}x mật khẩu môi trường Mat-khau-moi-truong-1 '{Secret}'";
        foreach (var (exception, cause) in new (Exception, string)[]
                 {
                     (new DirectoryNotFoundException(detail), "thư mục không tồn tại"),
                     (new FileNotFoundException(detail), "không nạp được tệp cần cho host"),
                     (new FormatException(detail), "tệp appsettings*.json hoặc giá trị cấu hình sai định dạng"),
                     (new ArgumentException(detail), "giá trị cấu hình không hợp lệ"),
                     (new InvalidOperationException(detail), "lỗi khi đọc cấu hình hoặc dựng host"),
                     (new NullReferenceException(detail), "lỗi khi đọc cấu hình hoặc dựng host"),
                 })
        {
            var message = CommandHostFailure.Describe(parsed, exception,
                name => name == AdminCommand.PasswordVariable ? "Mat-khau-moi-truong-1" : null);
            Assert.StartsWith($"Không đọc được cấu hình cho lệnh create-admin: {cause}", message);
            Assert.Contains(". Sửa khóa hoặc giá trị (trên dòng lệnh hoặc biến môi trường) rồi chạy lại. Chưa mở hay tạo tệp CSDL. (Chi tiết: " + exception.GetType().Name + ": ", message);
            Assert.DoesNotContain(Secret, message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Mat-khau-moi-truong-1", message);
            Assert.DoesNotContain('\n', message);
            Assert.DoesNotContain('\r', message);
        }
    }

    [Fact]
    public void Mask_ShortValues_OnlyInsideQuotes()
    {
        Assert.Equal("Cấu hình 'k' = '…' không hợp lệ: tối đa 1000.", CommandHostFailure.Mask("Cấu hình 'k' = '0' không hợp lệ: tối đa 1000.", ["0"]));
        Assert.Equal("giá trị '…' sai; Password=…; PWD=…", CommandHostFailure.Mask("giá trị 'ab' sai; Password=bi-mat; PWD=x", ["ab"]));
    }

    [Theory]
    [InlineData("MSA.Analyzer.Web", true)]
    [InlineData("msa.analyzer.web", false)]
    [InlineData("QcApp", false)]
    [InlineData(" MSA.Analyzer.Web", false)]
    public void Parse_ApplicationName_OnlyPackageName(string value, bool accepted)
    {
        foreach (var (command, rest) in BothCommands)
        {
            var parsed = CommandLineArguments.Parse([command, "--applicationName", value, .. rest]);
            Assert.Equal(accepted, parsed.Error is null);
            if (!accepted)
            {
                Assert.StartsWith("Giá trị của --applicationName không hợp lệ: chỉ nhận đúng tên gói MSA.Analyzer.Web", parsed.Error);
                Assert.Empty(parsed.HostArgs);
            }
        }
    }

    // ---------- QS-12: hạng mục LogLevel ----------

    [Theory]
    [InlineData("Logging:LogLevel:Default", true)]
    [InlineData("Logging:LogLevel:Microsoft.EntityFrameworkCore.Database.Command", true)]
    [InlineData("logging:loglevel:Microsoft.AspNetCore", true)]
    [InlineData("Logging:LogLevel:Default:Sub", false)]
    [InlineData("Logging:LogLevel:Microsoft:AspNetCore", false)]
    [InlineData("Logging:LogLevel:Microsoft.AspNetCore:", false)]
    [InlineData("Logging:LogLevel::Default", false)]
    [InlineData("Logging:LogLevel:Micro soft", false)]
    [InlineData("Logging:LogLevel:", false)]
    public void LogLevelCategory_DotsAccepted_ColonOrWhitespaceRejected_BothCommands(string key, bool accepted)
    {
        Assert.Equal(accepted, CommandLineArguments.IsAcceptedCommandHostKey(key));
        foreach (var (command, rest) in BothCommands)
            foreach (var args in new[] { (string[])[command, "--" + key, "Information", .. rest], [command, .. rest, $"--{key}=Information"] })
            {
                var parsed = CommandLineArguments.Parse(args);
                Assert.Equal(accepted, parsed.Error is null);
                if (accepted) Assert.Equal([$"--{key}=Information"], parsed.HostArgs);
                else Assert.StartsWith($"Khóa cấu hình không được chấp nhận cho lệnh {command}: --{key}.", parsed.Error);
            }
    }

    // ---------- QS-10: mật khẩu kiểm không cần CSDL ----------

    /// <summary>Kiểm trước (không truy vấn CSDL) và <c>CreateAsync</c> (CSDL thật) cho cùng kết luận và cùng thông điệp.</summary>
    [Fact]
    public async Task ValidateNewAccountPassword_AgreesWithCreateAsync_WithoutDatabase()
    {
        var work = TestTempDirectories.Create("msa-task034-");
        try
        {
            var missing = Path.Combine(work, "khong-tao.db");
            await using (var offline = TestAuth.IdentityServices($"Data Source={missing};Mode=ReadOnly;Pooling=False"))
            await using (var scope = offline.CreateAsyncScope())
            {
                var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                Assert.Equal(["Mật khẩu phải có ít nhất 10 ký tự."], await UserAdministrationService.ValidateNewAccountPasswordAsync(users, "qt", "ngan"));
            }
            Assert.False(File.Exists(missing));

            var path = Path.Combine(work, "pw.db");
            var connection = $"Data Source={path};Pooling=False";
            await using (var db = new AnalyzerDbContext(new DbContextOptionsBuilder<AnalyzerDbContext>().UseSqlite(connection).Options))
                await db.Database.MigrateAsync();
            await using var provider = TestAuth.IdentityServices(connection);
            var cases = new (string User, string Password)[]
            {
                ("qt1", ""), ("qt2", "ngan"), ("qt3", "123456789"), ("qt4", "1234567890"), ("qt-ten-dai-05", "QT-TEN-DAI-05"), ("qt-ten-dai-06", "  qt-ten-dai-06  "),
                ("qt7", "          "), ("qt8", "Mat-khau-kiem-thu-08"), ("  qt-ten-dai-09 ", "qt-ten-dai-09")
            };
            foreach (var (user, password) in cases)
            {
                await using var scope = provider.CreateAsyncScope();
                var pre = await UserAdministrationService.ValidateNewAccountPasswordAsync(
                    scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>(), user, password);
                string? created = null;
                IReadOnlyList<string> createErrors = [];
                try { created = await scope.ServiceProvider.GetRequiredService<UserAdministrationService>().CreateAsync(user, "Tên", [Roles.Admin], password); }
                catch (UserAdministrationException e) { createErrors = e.Errors; }
                Assert.True((pre.Count == 0) == (created is not null), $"'{user}'/'{password}': kiểm trước {string.Join(" | ", pre)}; tạo {string.Join(" | ", createErrors)}");
                Assert.Equal(pre, createErrors);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TestTempDirectories.TryDelete(work);
        }
    }

    // ---------- Tiến trình thật ----------

    private sealed record Result(int Exit, string Output, string Error);

    private static async Task<Result> RunProcessAsync(string workDirectory, string environmentDatabase, string? environmentName, string? password,
        string? stdin, params string[] args)
    {
        var info = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, WorkingDirectory = workDirectory
        };
        info.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "MSA.Analyzer.Web.dll"));
        foreach (var arg in args) info.ArgumentList.Add(arg);
        foreach (var name in new[] { "ASPNETCORE_ENVIRONMENT", "DOTNET_ENVIRONMENT", "ASPNETCORE_URLS", "DataProtection__KeysPath", "Logging__File__Path", AdminCommand.PasswordVariable })
            info.Environment.Remove(name);
        if (environmentName is not null) info.Environment["ASPNETCORE_ENVIRONMENT"] = environmentName;
        if (password is not null) info.Environment[AdminCommand.PasswordVariable] = password;
        info.Environment["ConnectionStrings__AnalyzerDatabase"] = $"Data Source={environmentDatabase}";
        info.Environment["ASPNETCORE_URLS"] = "http://127.0.0.1:0";
        using var job = ChildProcessJob.Create();
        using var process = Process.Start(info)!;
        job.Assign(process);
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        // DEV-FIX-063 (BUG-063): tiến trình con có thể đã thoát (mã 2) mà không đọc stdin; lỗi ghi pipe không làm đỏ ca.
        await ChildProcessInput.WriteLineAndCloseAsync(process, stdin);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await process.WaitForExitAsync(timeout.Token);
        return new(process.ExitCode, await output, await error);
    }

    private static string[] Files(string directory) => Directory.GetFileSystemEntries(directory, "*", SearchOption.AllDirectories);

    /// <summary>
    /// BUG-059 (V01–V06, W03 của QC) và BUG-057 (E02, E05, X56) trên bản build thật: mã 2, stderr một dòng tiếng Việt, không "Unhandled exception",
    /// không stack trace, không có tệp nào được tạo (X, Y, -wal, -shm, .instance, thư mục khóa/log).
    /// </summary>
    [Fact]
    public async Task Process_InvalidHostConfiguration_Exit2_OneLineVietnamese_NoFile()
    {
        var work = TestTempDirectories.Create("msa-task039-");
        try
        {
            var cases = new (string Name, Func<string, string[]> Args, string Message)[]
            {
                ("V01", x => [Recompute, "--Database:WriteGate:Enabled", "abc", Cs, $"Data Source={x}", "--apply", "--yes"],
                    "Không đọc được cấu hình cho lệnh recompute-study-status: Cấu hình 'Database:WriteGate:Enabled' = '…' không hợp lệ: phải là true hoặc false."),
                ("V02", x => [Recompute, "--Database:WriteGate:TimeoutSeconds", "abc", Cs, $"Data Source={x}", "--apply", "--yes"],
                    "Không đọc được cấu hình cho lệnh recompute-study-status: Cấu hình 'Database:WriteGate:TimeoutSeconds' = '…' không hợp lệ: phải là số nguyên dương."),
                ("V03", x => [Recompute, "--Database:WriteGate:Guard", "Lạ", Cs, $"Data Source={x}"],
                    "Không đọc được cấu hình cho lệnh recompute-study-status: Cấu hình 'Database:WriteGate:Guard' = '…' không hợp lệ: phải là Throw hoặc Log."),
                ("V04", x => [Admin, "--username", "qc.cmd", "--DataProtection:ProtectKeysWithDpapi", "abc", Cs, $"Data Source={x}"],
                    "Không đọc được cấu hình cho lệnh create-admin: Cấu hình 'DataProtection:ProtectKeysWithDpapi' = '…' không hợp lệ"),
                ("V05", x => [Admin, "--username", "qc.cmd", "--Logging:File:FileSizeLimitBytes", "-1", Cs, $"Data Source={x}"],
                    "Không đọc được cấu hình cho lệnh create-admin: Cấu hình 'Logging:File:FileSizeLimitBytes' = '…' không hợp lệ"),
                ("V06", x => [Admin, "--username", "qc.cmd", "--Database:WriteGate:TimeoutSeconds", "0", Cs, $"Data Source={x}"],
                    "Không đọc được cấu hình cho lệnh create-admin: Cấu hình 'Database:WriteGate:TimeoutSeconds' = '…' không hợp lệ"),
                ("W03", x => [Recompute, "--applicationName", "QcApp", Cs, $"Data Source={x}", "--apply", "--yes"],
                    "Giá trị của --applicationName không hợp lệ: chỉ nhận đúng tên gói MSA.Analyzer.Web"),
                ("contentRoot không tồn tại", x => [Recompute, "--contentRoot", Path.Combine(Path.GetDirectoryName(x)!, "khong-co"), Cs, $"Data Source={x}"],
                    "Không đọc được cấu hình cho lệnh recompute-study-status: thư mục không tồn tại"),
                ("X56 --ASPNETCORE_ENVIRONMENT", x => [Recompute, "--ASPNETCORE_ENVIRONMENT", "Production", Cs, $"Data Source={x}", "--apply", "--yes"],
                    "Khóa cấu hình không được chấp nhận cho lệnh recompute-study-status: --ASPNETCORE_ENVIRONMENT. Trên dòng lệnh"),
                ("E05 create-admin --DOTNET_ENVIRONMENT", x => [Admin, "--username", "qc.cmd", "--DOTNET_ENVIRONMENT", "Development", Cs, $"Data Source={x}"],
                    "Khóa cấu hình không được chấp nhận cho lệnh create-admin: --DOTNET_ENVIRONMENT."),
            };
            for (var i = 0; i < cases.Length; i++)
            {
                var (name, build, message) = cases[i];
                var directory = Directory.CreateDirectory(Path.Combine(work, "C" + i)).FullName;
                var x = Path.Combine(directory, "X.db");
                var result = await RunProcessAsync(directory, Path.Combine(directory, "Y.db"), "Production", "Mat-khau-kiem-thu-01", null, build(x));
                var detail = $"{name}: exit={result.Exit}\n{result.Output}\n{result.Error}";
                Assert.True(result.Exit == 2, detail);
                Assert.StartsWith(message, result.Error);
                Assert.Single(result.Error.TrimEnd().Split('\n'));
                Assert.DoesNotContain("Unhandled exception", result.Error);
                Assert.DoesNotContain("   at ", result.Error);
                Assert.Equal("", result.Output);
                Assert.Empty(Files(directory));
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TestTempDirectories.TryDelete(work);
        }
    }

    /// <summary>BUG-058 (S01, S03, S04, S06, S07 của QC) trên bản build thật: mã 2, bí mật không có trên stdout/stderr, không tạo tệp.</summary>
    [Fact]
    public async Task Process_SecretsInArguments_NotPrinted()
    {
        var work = TestTempDirectories.Create("msa-task039-");
        try
        {
            var cases = new (string Name, Func<string, string[]> Args, string Message)[]
            {
                ("S01", x => [Admin, "--username", "qc.cmd", "--password=" + Secret, Cs, $"Data Source={x}"], "Tham số không hợp lệ: --password."),
                ("S03", x => [Admin, "--username", "qc.cmd", "--MSA_ADMIN_PASSWORD=" + Secret, Cs, $"Data Source={x}"], "Tham số không hợp lệ: --MSA_ADMIN_PASSWORD."),
                ("S04", x => [Recompute, $"--ConnectionStrings__AnalyzerDatabase=Data Source={x};Password={Secret}", "--apply", "--yes"],
                    "Tham số không hợp lệ: --ConnectionStrings__AnalyzerDatabase."),
                ("S06", x => [Admin, "--username", "qc.cmd", Cs, $"Data Source={x}", Secret], "Tham số không hợp lệ: đối số thứ 6 không có tiền tố --"),
                ("S07", x => [Admin, "--username", "qc.cmd", "--display-name", $"{Cs}=Data Source={x};Password={Secret}"],
                    "Thiếu giá trị cho --display-name (đối số kế tiếp là '--ConnectionStrings:AnalyzerDatabase=…')."),
                ("BUG-059 + Password=", x => [Recompute, "--Database:WriteGate:Enabled", Secret, Cs, $"Data Source={x};Password={Secret}"],
                    "Không đọc được cấu hình cho lệnh recompute-study-status: Cấu hình 'Database:WriteGate:Enabled' = '…'"),
            };
            for (var i = 0; i < cases.Length; i++)
            {
                var (name, build, message) = cases[i];
                var directory = Directory.CreateDirectory(Path.Combine(work, "S" + i)).FullName;
                var result = await RunProcessAsync(directory, Path.Combine(directory, "Y.db"), "Production", null, null, build(Path.Combine(directory, "X.db")));
                var detail = $"{name}: exit={result.Exit}\n{result.Output}\n{result.Error}";
                Assert.True(result.Exit == 2, detail);
                Assert.StartsWith(message, result.Error);
                Assert.DoesNotContain(Secret, result.Output + result.Error, StringComparison.OrdinalIgnoreCase);
                Assert.Empty(Files(directory));
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TestTempDirectories.TryDelete(work);
        }
    }

    /// <summary>
    /// DEV-FIX-063 r2 (QS-063-2): khẳng định "đầu ra không chứa mật khẩu" của ca P01/E04 không thể khớp nhầm đường dẫn CSDL mà lệnh in ra
    /// (<c>&lt;Temp&gt;\msa-task034-&lt;GUID:N&gt;\P&lt;i&gt;\X.db</c>). Mật khẩu mẫu có ký tự không thuộc tập ký tự của mọi đường dẫn dạng đó
    /// (hex chữ thường, tiền tố, thư mục tạm của máy), nên không thể là chuỗi con. Đối chứng: mật khẩu cũ "abc" chỉ gồm hex nên có đường dẫn khớp nhầm.
    /// </summary>
    [Fact]
    public void ShortPassword_CannotOccurInPrintedDatabasePath()
    {
        static string PathFor(Guid g, int i) => Path.Combine(Path.GetTempPath(), "msa-task034-" + g.ToString("N"), "P" + i, "X.db");
        var alphabet = new HashSet<char>(Path.GetTempPath() + "msa-task034-0123456789abcdef" + Path.DirectorySeparatorChar + "P0123456789X.db");
        Assert.Contains(ShortPassword, c => !alphabet.Contains(c));
        Assert.Equal(7, ShortPassword.Length);
        for (var n = 0; n < 20_000; n++)
            Assert.DoesNotContain(ShortPassword, PathFor(Guid.NewGuid(), n % 5));
        // Đối chứng: "abc" khớp nhầm được (GUID có "abc" ở giữa), nên khẳng định cũ có thể đỏ dù sản phẩm không in mật khẩu.
        Assert.Contains("abc", PathFor(Guid.Parse("211459abc00048439f1172ca861e4270"), 0));
    }

    /// <summary>
    /// QS-10 (P01, P02, P04 của QC): mật khẩu không đạt chính sách hoặc trống → mã 2 trước khi tạo/migrate CSDL: X mới không được tạo; X có sẵn giữ nguyên byte.
    /// BUG-057 đối chứng: <c>--environment Development</c> vẫn đổi môi trường (không còn cảnh báo Production), Production thì có cảnh báo.
    /// Đối chứng thành công: mật khẩu đạt → tạo X, mã 0.
    /// </summary>
    [Fact]
    public async Task Process_CreateAdmin_PasswordRejectedBeforeDatabase_EnvironmentFlagStillWorks()
    {
        var work = TestTempDirectories.Create("msa-task034-");
        try
        {
            const string productionWarning = "Chưa cấu hình DataProtection:KeysPath";
            var cases = new (string Name, string? Password, string? Stdin, string[] Extra, string Message, bool Production)[]
            {
                ("P01 MSA_ADMIN_PASSWORD ngắn", ShortPassword, null, [], "Mật khẩu phải có ít nhất 10 ký tự.", true),
                ("P02 stdin rỗng", null, "", [], "Chưa có mật khẩu", true),
                ("stdin ngắn", null, "ngan", [], "Mật khẩu phải có ít nhất 10 ký tự.", true),
                ("trùng tên đăng nhập", "QC.CMD.TEN-01", null, ["--username", "qc.cmd.ten-01"], "Mật khẩu không được trùng tên đăng nhập.", true),
                ("E04 --environment Development", ShortPassword, null, ["--environment", "Development"], "Mật khẩu phải có ít nhất 10 ký tự.", false),
            };
            for (var i = 0; i < cases.Length; i++)
            {
                var (name, password, stdin, extra, message, production) = cases[i];
                var directory = Directory.CreateDirectory(Path.Combine(work, "P" + i)).FullName;
                var x = Path.Combine(directory, "X.db");
                string[] args = extra.Contains("--username") ? [Admin, .. extra, Cs, $"Data Source={x}"] : [Admin, "--username", "qc.cmd", .. extra, Cs, $"Data Source={x}"];
                var result = await RunProcessAsync(directory, Path.Combine(directory, "Y.db"), "Production", password, stdin, args);
                var detail = $"{name}: exit={result.Exit}\n{result.Output}\n{result.Error}";
                Assert.True(result.Exit == 2, detail);
                Assert.Contains(message, result.Error);
                Assert.Equal(production, (result.Output + result.Error).Contains(productionWarning, StringComparison.Ordinal));
                Assert.Contains($"CSDL: {x} (theo --ConnectionStrings:AnalyzerDatabase trên dòng lệnh)", result.Output);
                if (password is not null) Assert.DoesNotContain(password, result.Output + result.Error);
                Assert.Empty(Files(directory));
            }

            // P04: X có sẵn (đã có một Quản trị) — mật khẩu sai không mở X, byte giữ nguyên.
            var existing = Directory.CreateDirectory(Path.Combine(work, "P04")).FullName;
            var existingX = Path.Combine(existing, "X.db");
            var first = await RunProcessAsync(existing, Path.Combine(existing, "Y.db"), "Production", "Mat-khau-kiem-thu-01", null,
                Admin, "--username", "qc.dau", Cs, $"Data Source={existingX}");
            SqliteConnection.ClearAllPools();
            Assert.True(first.Exit == 0, first.Output + first.Error);
            var before = Directory.GetFiles(existing).ToDictionary(f => f, f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))));
            var rejected = await RunProcessAsync(existing, Path.Combine(existing, "Y.db"), "Production", "abc", null,
                Admin, "--username", "qc.hai", Cs, $"Data Source={existingX}");
            Assert.True(rejected.Exit == 2, rejected.Output + rejected.Error);
            var after = Directory.GetFiles(existing).ToDictionary(f => f, f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))));
            Assert.Equal(before, after);
            Assert.False(File.Exists(Path.Combine(existing, "Y.db")));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TestTempDirectories.TryDelete(work);
        }
    }

    /// <summary>Ranh giới: khởi động web (không lệnh) với giá trị cấu hình sai vẫn dừng như TASK-032 (ngoại lệ, không mã 2), thông điệp giữ nguyên.</summary>
    [Fact]
    public async Task Process_WebStart_InvalidConfiguration_BehaviourUnchanged()
    {
        var work = TestTempDirectories.Create("msa-task039-");
        try
        {
            var directory = Directory.CreateDirectory(Path.Combine(work, "web")).FullName;
            var result = await RunProcessAsync(directory, Path.Combine(directory, "Y.db"), "Production", null, null,
                "--Database:WriteGate:Enabled", "abc", Cs, $"Data Source={Path.Combine(directory, "X.db")}");
            Assert.True(result.Exit != 0 && result.Exit != 2, $"exit={result.Exit}\n{result.Error}");
            Assert.Contains("Unhandled exception. System.InvalidOperationException: Cấu hình 'Database:WriteGate:Enabled' = 'abc' không hợp lệ: phải là true hoặc false.", result.Error);
            Assert.DoesNotContain("Không đọc được cấu hình cho lệnh", result.Error);
            Assert.Empty(Files(directory));
        }
        finally
        {
            TestTempDirectories.TryDelete(work);
        }
    }
}
