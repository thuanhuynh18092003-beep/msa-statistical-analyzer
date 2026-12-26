using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MSA.Analyzer.Core.Auditing;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Data.WriteGate;
using MSA.Analyzer.Infrastructure.DependencyInjection;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Tests.Hosting;
using MSA.Analyzer.Tests.Task031;
using MSA.Analyzer.Web.Hosting;

namespace MSA.Analyzer.Tests.Task039;

/// <summary>
/// DEV-FIX-039A (BUG-054, QS-6): cờ của lệnh một lần không lọt vào cấu hình host. Mọi thứ tự tham số V1–V8 của QC ghi đúng CSDL trên dòng lệnh,
/// kể cả khi môi trường có chuỗi kết nối khác; dạng mơ hồ bị từ chối mã 2 trước khi dựng host (không mở/tạo tệp nào). Lệnh in tệp CSDL.
/// </summary>
public sealed class DevFix039aCommandLineTests
{
    private const string Cs = "--ConnectionStrings:AnalyzerDatabase";
    private const string Recompute = RecomputeStatusCommand.Name;
    private const string X = "Data Source=C:\\du-lieu\\X.db";

    /// <summary>Bảng V1–V8 của BUG-054 (X = CSDL trên dòng lệnh).</summary>
    private static readonly (string Name, string[] Args)[] Orders =
    [
        ("V1", [Recompute, "--environment", "Production", Cs, X, "--apply", "--yes"]),
        ("V2", [Recompute, "--environment", "Production", Cs, X, "--apply"]),
        ("V3", [Recompute, "--apply", Cs, X]),
        ("V4", [Recompute, "--apply", "--yes", Cs, X]),
        ("V5", [Recompute, "--apply", "--environment", "Production", Cs, X, "--yes"]),
        ("V6", [Recompute, $"{Cs}={X}", "--apply", "--yes"]),
        ("V7", [Recompute, "--yes", "--apply", Cs, X]),
        ("V8", [Recompute, "--apply", $"{Cs}={X}"]),
    ];

    public static TheoryData<string, string[]> V1ToV8
    {
        get
        {
            var data = new TheoryData<string, string[]>();
            foreach (var (name, args) in Orders) data.Add(name, args);
            return data;
        }
    }

    // ---------- Bộ tách đối số (không tiến trình) ----------

    /// <summary>Đối số host sau khi tách, đọc bằng chính bộ đọc dòng lệnh của .NET: chuỗi kết nối là X, không có khóa "apply"/"yes".</summary>
    [Theory]
    [MemberData(nameof(V1ToV8))]
    public void Parse_V1ToV8_HostGetsOnlyNormalizedSettings_ConnectionStringIsCommandLineValue(string name, string[] args)
    {
        var parsed = CommandLineArguments.Parse(args);
        Assert.True(parsed.Error is null, $"{name}: {parsed.Error}");
        Assert.True(parsed.HasFlag("apply"), name);
        Assert.Equal(args.Contains("--yes"), parsed.HasFlag("yes"));
        Assert.True(parsed.DatabaseOnCommandLine);
        Assert.All(parsed.HostArgs, a => Assert.StartsWith("--", a));
        Assert.All(parsed.HostArgs, a => Assert.Contains('=', a));
        Assert.DoesNotContain(parsed.HostArgs, a => a.StartsWith("--apply", StringComparison.OrdinalIgnoreCase) || a.StartsWith("--yes", StringComparison.OrdinalIgnoreCase));

        // Môi trường có chuỗi kết nối khác (Y): dòng lệnh thắng, như WebApplication.CreateBuilder (biến môi trường rồi tới dòng lệnh).
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [CommandLineArguments.DatabaseKey] = "Data Source=C:\\du-lieu\\Y.db" })
            .AddCommandLine(parsed.HostArgs).Build();
        Assert.Equal(X, configuration.GetConnectionString("AnalyzerDatabase"));
        Assert.Null(configuration["apply"]);
        Assert.Null(configuration["yes"]);
        if (args.Contains("--environment")) Assert.Equal("Production", configuration["environment"]);
        else Assert.Null(configuration["environment"]);
    }

    /// <summary>Đối chứng: đưa thẳng đối số V3/V8 cho bộ đọc dòng lệnh (như bản 8d035de) thì mất chuỗi kết nối X — đúng nguyên nhân BUG-054.</summary>
    [Theory]
    [InlineData("V3")]
    [InlineData("V8")]
    public void RawArguments_V3V8_LoseConnectionString_InDotNetCommandLineProvider(string name)
    {
        var args = Orders.Single(row => row.Name == name).Args;
        var raw = new ConfigurationBuilder().AddCommandLine(args).Build();
        Assert.Null(raw.GetConnectionString("AnalyzerDatabase"));
        Assert.StartsWith(Cs, raw["apply"]);
    }

    [Theory]
    [InlineData(new[] { Recompute, Cs, "--apply" }, "Thiếu giá trị cho --ConnectionStrings:AnalyzerDatabase (đối số kế tiếp là '--apply').")]
    [InlineData(new[] { Recompute, "--apply", Cs }, "Thiếu giá trị cho --ConnectionStrings:AnalyzerDatabase (không có đối số kế tiếp).")]
    [InlineData(new[] { Recompute, "--apply", Cs, "" }, "Giá trị của --ConnectionStrings:AnalyzerDatabase trống.")]
    [InlineData(new[] { Recompute, "--apply", Cs + "= " }, "Giá trị của --ConnectionStrings:AnalyzerDatabase trống.")]
    [InlineData(new[] { Recompute, "--apply=true", Cs, X }, "--apply không nhận giá trị.")]
    [InlineData(new[] { Recompute, "--yes=", Cs, X }, "--yes không nhận giá trị.")]
    [InlineData(new[] { Recompute, "--apply", "--APPLY", Cs, X }, "Tham số --APPLY lặp lại.")]
    [InlineData(new[] { Recompute, Cs, X, "--connectionstrings:analyzerdatabase=Data Source=Y.db" }, "Tham số --connectionstrings:analyzerdatabase lặp lại.")]
    // DEV-FIX-057 (BUG-058): đối số vị trí không in nội dung, chỉ vị trí và độ dài (hoặc tên khóa trước '=').
    [InlineData(new[] { Recompute, "--apply", "thua", Cs, X }, "Tham số không hợp lệ: đối số thứ 3 không có tiền tố -- (4 ký tự, không in nội dung vì có thể là mật khẩu).")]
    [InlineData(new[] { Recompute, "--force" }, "Tham số không hợp lệ: --force.")]
    [InlineData(new[] { Recompute, "-apply", Cs, X }, "Tham số không hợp lệ: -apply.")]
    [InlineData(new[] { Recompute, "/apply", Cs, X }, "Tham số không hợp lệ: /apply.")]
    [InlineData(new[] { Recompute, "--", Cs, X }, "Tham số không hợp lệ: --.")]
    [InlineData(new[] { Recompute, "ConnectionStrings:AnalyzerDatabase=" + X }, "Tham số không hợp lệ: đối số thứ 2 'ConnectionStrings:AnalyzerDatabase=…' không có tiền tố -- (không in giá trị).")]
    [InlineData(new[] { Recompute, "--username", "x" }, "Tham số không hợp lệ: --username.")]
    [InlineData(new[] { "create-admin", "--username", Cs, X }, "Thiếu giá trị cho --username (đối số kế tiếp là '--ConnectionStrings:AnalyzerDatabase').")]
    [InlineData(new[] { "create-admin", "--username", "qt", "--display-name", Cs, X }, "Thiếu giá trị cho --display-name (đối số kế tiếp là '--ConnectionStrings:AnalyzerDatabase').")]
    [InlineData(new[] { "create-admin", "--username", "qt", "--username", "qt2" }, "Tham số --username lặp lại.")]
    [InlineData(new[] { "create-admin", "--username", "qt", "--apply" }, "Tham số không hợp lệ: --apply.")]
    [InlineData(new[] { "create-admin", Cs, X }, "Thiếu --username.")]
    [InlineData(new[] { "create-admin", "--environment", "--username", "qt" }, "Thiếu giá trị cho --environment (đối số kế tiếp là '--username').")]
    public void Parse_AmbiguousOrInvalid_IsRejected_WithSyntax(string[] args, string message)
    {
        var parsed = CommandLineArguments.Parse(args);
        Assert.NotNull(parsed.Error);
        Assert.StartsWith(message + " Cú pháp: " + args[0], parsed.Error);
        Assert.Empty(parsed.HostArgs);
    }

    [Theory]
    [InlineData(new[] { "--apply", Recompute, Cs, X }, Recompute)]
    [InlineData(new[] { "--environment", "Production", "create-admin", "--username", "qt" }, "create-admin")]
    [InlineData(new[] { "--environment", "Production", "CREATE-ADMIN" }, "CREATE-ADMIN")]
    public void Parse_CommandNameNotFirst_IsRejected(string[] args, string command)
    {
        var parsed = CommandLineArguments.Parse(args);
        Assert.Null(parsed.Command);
        Assert.Equal($"Tên lệnh '{command}' phải là đối số đầu tiên, ví dụ: dotnet MSA.Analyzer.Web.dll {command.ToLowerInvariant()} … Không chạy gì.", parsed.Error);
    }

    /// <summary>Không có lệnh (chạy ứng dụng web): đối số giữ nguyên, kể cả dạng "--khóa giá trị".</summary>
    [Fact]
    public void Parse_NoCommand_KeepsArgumentsUnchanged()
    {
        string[] args = ["--Database:WriteGate:Enabled", "true", "--urls", "http://127.0.0.1:5000", "--apply"];
        var parsed = CommandLineArguments.Parse(args);
        Assert.Null(parsed.Error);
        Assert.Null(parsed.Command);
        Assert.Same(args, parsed.HostArgs);
        Assert.Empty(CommandLineArguments.Parse([]).HostArgs);
    }

    [Fact]
    public void Parse_CreateAdmin_AnyOrder_ValuesAndHostSettingsSeparated()
    {
        var parsed = CommandLineArguments.Parse(["CREATE-ADMIN", Cs, X, "--Environment=Production", "--display-name", "Quản trị nhà máy", "--username", "quantri",
            "--contentRoot", "D:\\Apps\\MSA"]);
        Assert.Null(parsed.Error);
        Assert.Equal("quantri", parsed.Option("username"));
        Assert.Equal("Quản trị nhà máy", parsed.Option("display-name"));
        Assert.Equal([$"{Cs}={X}", "--Environment=Production", "--contentRoot=D:\\Apps\\MSA"], parsed.HostArgs);
        // Giá trị bắt đầu bằng một dấu '-' vẫn là giá trị (chỉ "--" mới bị coi là tham số kế tiếp).
        Assert.Equal("-qt-", CommandLineArguments.Parse(["create-admin", "--username", "-qt-"]).Option("username"));
        Assert.Equal("--qt", CommandLineArguments.Parse(["create-admin", "--username=--qt"]).Option("username"));
    }

    // ---------- QS-6 trong tiến trình test ----------

    [Fact]
    public async Task Command_PrintsDatabasePath_InFirstLine_Confirmation_AndResult()
    {
        await using var database = await Task031Db.CreateAsync();
        var (id, _, _) = await database.SeedGrrAsync("DFX-QS6");
        await using (var db = database.Context())
            await db.InWriteTransactionAsync(() => db.Database.ExecuteSqlAsync($"UPDATE AnalysisStudies SET AnalysisOutdated = 1 WHERE Id = {id.ToString().ToUpperInvariant()}"));
        var path = Path.GetFullPath(new SqliteConnectionStringBuilder(database.ConnectionString).DataSource);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { [CommandLineArguments.DatabaseKey] = database.ConnectionString }).Build();
        await using var services = new ServiceCollection().AddLogging().AddAnalyzerInfrastructure(configuration, "Production").BuildServiceProvider();

        async Task<(int Exit, string Output, string Error)> Run(string stdin, params string[] args)
        {
            var output = new StringWriter();
            var error = new StringWriter();
            var exit = await RecomputeStatusCommand.RunAsync(services, database.ConnectionString, [Recompute, .. args], new StringReader(stdin), output, error,
                _ => null);
            return (exit, output.ToString(), error.ToString());
        }

        var preview = await Run("");
        Assert.Equal(0, preview.Exit);
        Assert.Equal($"CSDL: {path} (theo cấu hình: biến môi trường ConnectionStrings__AnalyzerDatabase hoặc appsettings*.json; dòng lệnh không chỉ định)",
            preview.Output.Split(Environment.NewLine)[0]);

        var refused = await Run("khong", "--apply", Cs, database.ConnectionString);
        Assert.Equal(2, refused.Exit);
        Assert.Equal($"CSDL: {path} (theo --ConnectionStrings:AnalyzerDatabase trên dòng lệnh)", refused.Output.Split(Environment.NewLine)[0]);
        Assert.Contains($"Sẽ tính lại trạng thái 1 Study trong CSDL {path}. Gõ CO để tiếp tục: ", refused.Output);

        var applied = await Run("CO", "--apply");
        Assert.Equal(0, applied.Exit);
        Assert.Contains($"Đã ghi vào CSDL {path} (một giao dịch,", applied.Output);

        var missing = Path.Combine(Path.GetDirectoryName(path)!, "khong-co.db");
        var output2 = new StringWriter();
        var error2 = new StringWriter();
        Assert.Equal(2, await RecomputeStatusCommand.RunAsync(services, $"Data Source={missing}", [Recompute], new StringReader(""), output2, error2, _ => null));
        Assert.StartsWith($"CSDL: {missing} (", output2.ToString());
        Assert.Contains($"Không tìm thấy tệp CSDL '{missing}'", error2.ToString());
        SqliteConnection.ClearAllPools();
    }

    // ---------- Tiến trình thật (bản build), môi trường có chuỗi kết nối khác ----------

    private sealed record ProcessResult(int Exit, string Output, string Error);

    /// <summary>Chạy bản build thật với đúng đối số cho trước; môi trường đặt <c>ConnectionStrings__AnalyzerDatabase</c> = <paramref name="environmentDatabase"/>.</summary>
    private static async Task<ProcessResult> RunProcessAsync(string workDirectory, string environmentDatabase, string? stdin, string? password, params string[] args)
    {
        var info = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, WorkingDirectory = workDirectory
        };
        info.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "MSA.Analyzer.Web.dll"));
        foreach (var arg in args) info.ArgumentList.Add(arg);
        foreach (var name in new[] { "ASPNETCORE_ENVIRONMENT", "DOTNET_ENVIRONMENT", "ASPNETCORE_URLS", AdminCommand.PasswordVariable }) info.Environment.Remove(name);
        info.Environment["ConnectionStrings__AnalyzerDatabase"] = $"Data Source={environmentDatabase}";
        // Phòng hờ: nếu bản lỗi khởi động ứng dụng web thì chỉ nghe trên cổng ngẫu nhiên của loopback.
        info.Environment["ASPNETCORE_URLS"] = "http://127.0.0.1:0";
        if (password is not null) info.Environment[AdminCommand.PasswordVariable] = password;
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

    /// <summary>Dòng thông điệp của lệnh (bỏ dòng log "warn:/info:" của host và dòng thụt lề đi kèm).</summary>
    private static string[] MessageLines(string output) => output.Split('\n')
        .Where(l => l.Length > 0 && !char.IsWhiteSpace(l[0]) && !l.StartsWith("warn:", StringComparison.Ordinal) && !l.StartsWith("info:", StringComparison.Ordinal))
        .Select(l => l.TrimEnd('\r')).ToArray();

    private static string Sha(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static async Task<(int Events, int Outdated, int Users)> StateAsync(string path)
    {
        await using var connection = new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False");
        await connection.OpenAsync();
        async Task<int> Count(string sql)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            return Convert.ToInt32(await command.ExecuteScalarAsync());
        }
        return (await Count($"SELECT COUNT(*) FROM AuditEvents WHERE Action = '{AuditActions.StudyStatusRecompute}'"),
            await Count("SELECT COUNT(*) FROM AnalysisStudies WHERE AnalysisOutdated = 1"), await Count("SELECT COUNT(*) FROM AspNetUsers"));
    }

    /// <summary>CSDL mẫu ở migration cuối, 2 Study GR&amp;R có cờ lỗi thời mà chưa có run (dữ liệu trước BUG-011).</summary>
    private static async Task<string> CreateSeedAsync(string work)
    {
        var seed = Path.Combine(work, "seed.db");
        var options = new DbContextOptionsBuilder<AnalyzerDbContext>().UseSqlite($"Data Source={seed};Pooling=False").Options;
        await using (var db = new AnalyzerDbContext(options))
        {
            await db.Database.MigrateAsync();
            foreach (var code in new[] { "DFX-V-A", "DFX-V-B" })
            {
                var id = await new StudyService(db).CreateAsync(Task031Db.GrrRequest(code));
                await db.InWriteTransactionAsync(() => db.Database.ExecuteSqlAsync($"UPDATE AnalysisStudies SET AnalysisOutdated = 1 WHERE Id = {id.ToString().ToUpperInvariant()}"));
            }
            await db.Database.ExecuteSqlRawAsync("PRAGMA wal_checkpoint(TRUNCATE)");
        }
        SqliteConnection.ClearAllPools();
        return seed;
    }

    private static (string X, string Y) FreshPair(string work, string seed, string name)
    {
        var directory = Directory.CreateDirectory(Path.Combine(work, name)).FullName;
        var x = Path.Combine(directory, "X.db");
        var y = Path.Combine(directory, "Y.db");
        File.Copy(seed, x);
        File.Copy(seed, y);
        return (x, y);
    }

    /// <summary>
    /// BUG-054 bước 3 (QC): V1–V8 trên bản build thật, môi trường trỏ tới Y. Mọi dạng ghi X (2 Study, 2 sự kiện), Y giữ nguyên byte;
    /// dòng đầu nêu X và nguồn "dòng lệnh"; câu hỏi xác nhận (khi không có --yes) nêu X.
    /// </summary>
    [Fact]
    public async Task Process_V1ToV8_EnvironmentPointsElsewhere_OnlyCommandLineDatabaseIsWritten()
    {
        var work = TestTempDirectories.Create("msa-task039-");
        try
        {
            var seed = await CreateSeedAsync(work);
            Assert.Equal((0, 2, 0), await StateAsync(seed));
            foreach (var (name, template) in Orders)
            {
                var (x, y) = FreshPair(work, seed, name);
                var args = template.Select(a => a.Replace(X, $"Data Source={x}", StringComparison.Ordinal)).ToArray();
                var ySha = Sha(y);
                var result = await RunProcessAsync(work, y, "CO", null, args);
                SqliteConnection.ClearAllPools();
                var detail = $"{name}: exit={result.Exit}\n{result.Output}\n{result.Error}";
                Assert.True(result.Exit == 0, detail);
                Assert.Equal((2, 0, 0), await StateAsync(x));
                Assert.Equal(ySha, Sha(y));
                Assert.False(File.Exists(y + "-wal"), detail);
                Assert.False(File.Exists(Path.ChangeExtension(y, ".instance")), detail);
                var lines = MessageLines(result.Output);
                Assert.Equal($"CSDL: {x} (theo --ConnectionStrings:AnalyzerDatabase trên dòng lệnh)", lines[0]);
                Assert.Contains($"Đã ghi vào CSDL {x} (", result.Output);
                Assert.DoesNotContain(y, result.Output + result.Error);
                if (!args.Contains("--yes")) Assert.Contains($"Sẽ tính lại trạng thái 2 Study trong CSDL {x}. Gõ CO để tiếp tục: ", result.Output);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TestTempDirectories.TryDelete(work);
        }
    }

    /// <summary>Dạng mơ hồ trên bản build thật: mã 2, cả X và Y giữ nguyên byte, không có tệp mới nào (-wal, -shm, .instance) trong thư mục.</summary>
    [Fact]
    public async Task Process_AmbiguousForms_Exit2_NothingWritten_NoFileCreated()
    {
        var work = TestTempDirectories.Create("msa-task039-");
        try
        {
            var seed = await CreateSeedAsync(work);
            var cases = new (string Name, Func<string, string, string[]> Args, string Message)[]
            {
                ("thiếu giá trị", (x, _) => [Recompute, Cs, "--apply", "--yes"], "Thiếu giá trị cho --ConnectionStrings:AnalyzerDatabase"),
                ("giá trị trống", (x, _) => [Recompute, "--apply", "--yes", Cs, ""], "Giá trị của --ConnectionStrings:AnalyzerDatabase trống."),
                ("cờ có giá trị", (x, _) => [Recompute, "--apply=true", "--yes", Cs, $"Data Source={x}"], "--apply không nhận giá trị."),
                ("lặp chuỗi kết nối", (x, y) => [Recompute, "--apply", "--yes", Cs, $"Data Source={x}", Cs, $"Data Source={y}"], "lặp lại"),
                ("đối số thừa", (x, _) => [Recompute, "--apply", "thua", "--yes", Cs, $"Data Source={x}"], "Tham số không hợp lệ: đối số thứ 3 không có tiền tố --"),
                ("tên lệnh không đứng đầu", (x, _) => ["--apply", Recompute, "--yes", Cs, $"Data Source={x}"], "phải là đối số đầu tiên"),
                ("create-admin --username thiếu giá trị", (x, _) => ["create-admin", "--username", Cs, $"Data Source={x}"], "Thiếu giá trị cho --username"),
                ("create-admin --display-name thiếu giá trị", (x, _) => ["create-admin", "--username", "qt", "--display-name", Cs, $"Data Source={x}"],
                    "Thiếu giá trị cho --display-name"),
                ("create-admin tên lệnh không đứng đầu", (x, _) => ["--environment", "Production", "create-admin", "--username", "qt", Cs, $"Data Source={x}"],
                    "phải là đối số đầu tiên"),
                ("create-admin thiếu --username", (x, _) => ["create-admin", Cs, $"Data Source={x}"], "Thiếu --username."),
                // DEV-FIX-055 (BUG-055, ca X24, X25, X55, A21 của QC-RETEST-039A): khóa chuỗi kết nối gõ sai/có khoảng trắng → mã 2, không ghi Y.
                ("X24 khóa gõ sai ConnectionString:…", (x, _) => [Recompute, "--ConnectionString:AnalyzerDatabase", $"Data Source={x}", "--apply", "--yes"],
                    "Khóa cấu hình không được chấp nhận cho lệnh recompute-study-status: --ConnectionString:AnalyzerDatabase. Khóa chuỗi kết nối đúng: --ConnectionStrings:AnalyzerDatabase"),
                ("X25 khóa gõ sai …:AnalyzerDB", (x, _) => [Recompute, "--ConnectionStrings:AnalyzerDB", $"Data Source={x}", "--apply", "--yes"],
                    "--ConnectionStrings:AnalyzerDB. Khóa chuỗi kết nối đúng: --ConnectionStrings:AnalyzerDatabase"),
                ("X55 khóa có khoảng trắng cuối", (x, _) => [Recompute, Cs + " ", $"Data Source={x}", "--apply", "--yes"],
                    "Tên khóa có khoảng trắng ở đầu hoặc cuối; khóa đúng: --ConnectionStrings:AnalyzerDatabase."),
                ("A21 create-admin khóa gõ sai", (x, _) => ["create-admin", "--username", "qc.cmd", "--ConnectionString:AnalyzerDatabase", $"Data Source={x}"],
                    "Khóa cấu hình không được chấp nhận cho lệnh create-admin: --ConnectionString:AnalyzerDatabase."),
                // DEV-FIX-055 (BUG-056, ca A12, A13): --username trống/khoảng trắng bị từ chối trước khi dựng host (không migrate X).
                ("A12 create-admin --username \"\"", (x, _) => ["create-admin", "--username", "", Cs, $"Data Source={x}"], "Giá trị của --username trống."),
                ("A13 create-admin --username khoảng trắng", (x, _) => ["create-admin", "--username", "   ", Cs, $"Data Source={x}"], "Giá trị của --username trống."),
                ("create-admin --username ký tự cấm", (x, _) => ["create-admin", "--username", "quản trị", Cs, $"Data Source={x}"],
                    "Tên đăng nhập 'quản trị' không hợp lệ"),
                ("create-admin --display-name quá dài", (x, _) => ["create-admin", "--username", "qt", "--display-name", new string('a', 101), Cs, $"Data Source={x}"],
                    "Tên hiển thị tối đa 100 ký tự."),
            };
            for (var i = 0; i < cases.Length; i++)
            {
                var (name, build, message) = cases[i];
                var (x, y) = FreshPair(work, seed, "B" + i);
                var directory = Path.GetDirectoryName(x)!;
                var shas = (Sha(x), Sha(y));
                var result = await RunProcessAsync(work, y, "CO", "Mat-khau-kiem-thu-01", build(x, y));
                var detail = $"{name}: exit={result.Exit}\n{result.Output}\n{result.Error}";
                Assert.True(result.Exit == 2, detail);
                Assert.Contains(message, result.Error);
                Assert.Equal(shas, (Sha(x), Sha(y)));
                Assert.Equal(new[] { "X.db", "Y.db" }, Directory.GetFiles(directory).Select(f => Path.GetFileName(f)).Order().ToArray());
                Assert.DoesNotContain("CSDL:", result.Output);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TestTempDirectories.TryDelete(work);
        }
    }

    /// <summary>
    /// create-admin cùng lớp lỗi: môi trường trỏ tới Y, tham số host đặt trước hoặc sau --username → tài khoản tạo trong X, Y giữ nguyên byte;
    /// dòng đầu và câu kết quả nêu X. Tham số sai (trước đây bị phát hiện sau khi đã áp migration) nay bị từ chối khi chưa tạo tệp CSDL.
    /// Không có chuỗi kết nối trên dòng lệnh: dòng đầu nêu tệp theo cấu hình và nguồn "cấu hình".
    /// </summary>
    [Fact]
    public async Task Process_CreateAdmin_EnvironmentPointsElsewhere_AccountCreatedInCommandLineDatabase_PathPrinted()
    {
        var work = TestTempDirectories.Create("msa-task039-");
        try
        {
            var seed = await CreateSeedAsync(work);
            foreach (var (name, build) in new (string, Func<string, string[]>)[]
                     {
                         ("host sau", x => ["create-admin", "--username", "quantri", "--display-name", "Quản trị", Cs, $"Data Source={x}"]),
                         ("host trước", x => ["create-admin", Cs, $"Data Source={x}", "--environment", "Production", "--username", "quantri"]),
                         ("dạng =", x => ["create-admin", $"{Cs}=Data Source={x}", "--username=quantri"]),
                     })
            {
                var (x, y) = FreshPair(work, seed, "A-" + name.Replace(' ', '-').Replace('=', 'b'));
                var ySha = Sha(y);
                var result = await RunProcessAsync(work, y, null, "Mat-khau-kiem-thu-01", build(x));
                SqliteConnection.ClearAllPools();
                var detail = $"{name}: exit={result.Exit}\n{result.Output}\n{result.Error}";
                Assert.True(result.Exit == 0, detail);
                Assert.Equal(1, (await StateAsync(x)).Users);
                Assert.Equal(ySha, Sha(y));
                var lines = MessageLines(result.Output)
                    .Where(l => l.StartsWith("CSDL:", StringComparison.Ordinal) || l.StartsWith("Đã tạo", StringComparison.Ordinal)).ToArray();
                Assert.Equal($"CSDL: {x} (theo --ConnectionStrings:AnalyzerDatabase trên dòng lệnh)", lines[0]);
                Assert.StartsWith($"Đã tạo tài khoản Quản trị 'quantri' trong CSDL {x} (", lines[1]);
            }

            // Không có chuỗi kết nối trên dòng lệnh: dùng cấu hình môi trường (Y), và nói rõ điều đó.
            var (_, envOnly) = FreshPair(work, seed, "A-env");
            var configured = await RunProcessAsync(work, envOnly, null, "Mat-khau-kiem-thu-01", "create-admin", "--username", "quantri");
            SqliteConnection.ClearAllPools();
            Assert.True(configured.Exit == 0, configured.Output + configured.Error);
            Assert.Contains($"CSDL: {envOnly} (theo cấu hình: biến môi trường ConnectionStrings__AnalyzerDatabase hoặc appsettings*.json; dòng lệnh không chỉ định)",
                configured.Output);
            Assert.Equal(1, (await StateAsync(envOnly)).Users);

            // recompute-study-status xem trước chỉ với cấu hình môi trường: dòng đầu nêu tệp và nguồn.
            var preview = await RunProcessAsync(work, envOnly, null, null, Recompute);
            Assert.True(preview.Exit == 0, preview.Output + preview.Error);
            Assert.StartsWith($"CSDL: {envOnly} (theo cấu hình:", preview.Output);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TestTempDirectories.TryDelete(work);
        }
    }
}
