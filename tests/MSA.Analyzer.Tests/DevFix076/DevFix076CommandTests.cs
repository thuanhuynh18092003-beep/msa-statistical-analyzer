using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using MSA.Analyzer.Infrastructure.Identity;
using MSA.Analyzer.Tests.DevFix067;
using MSA.Analyzer.Tests.Task032;
using MSA.Analyzer.Tests.Task034;
using MSA.Analyzer.Web.Hosting;
using MSA.Backup;

namespace MSA.Analyzer.Tests.DevFix076;

/// <summary>
/// DEV-FIX-076: lệnh một lần.
/// <list type="bullet">
/// <item>BUG-076: <c>create-admin</c> lỗi ở <c>MigrateAsync</c>/<c>EnsureWal</c> (tệp không phải CSDL, <c>Password=</c> trong chuỗi kết nối) trước đây là ngoại lệ chưa bắt,
/// stack trace, mã <c>0xE0434352</c>. Nay: mã 1, một dòng "Không tạo được tài khoản Quản trị (Chi tiết: …)", tệp CSDL không đổi.</item>
/// <item>QS-073-4: log EF Core mức Error (stack trace, văn bản lỗi SQLite — ở đây thông điệp RAISE của trigger chứa mật khẩu) không ra console khi lệnh một lần lỗi.</item>
/// <item>QS-073-3: test bắt các mutant còn sống của QC-DEV-FIX-073 — N03 (<c>OneLine</c>), N06 (chuỗi kết nối thật ở <c>create-admin</c>), N07/N08 (nối dây
/// Program.cs: nay dòng lệnh/chuỗi kết nối nằm trong <see cref="AdminCommand.Request"/> do <see cref="AdminCommand.PrepareAsync"/> ghi), N09
/// (<c>LogText.Escape</c>), N10 (chuỗi kết nối thật ở recompute), N11 (giá trị dòng lệnh ở recompute).</item>
/// <item>QS-073-5: <c>MSA.Backup</c> — thông điệp lỗi một dòng (ADR-004 §4.7 mục 5, 12(c)).</item>
/// </list>
/// </summary>
public sealed class DevFix076CommandTests
{
    private const string Cs = "--ConnectionStrings:AnalyzerDatabase";
    private const string Admin = AdminCommand.Name;
    private const string Recompute = RecomputeStatusCommand.Name;
    private const string AdminSentence = "Không tạo được tài khoản Quản trị (Chi tiết: ";
    private const string ValidPassword = "Mat-khau-kiem-thu-076";

    /// <summary>TextWriter ném ngoại lệ do test tạo ở lần ghi đầu tiên (đường lỗi mã 1 mà không cần CSDL).</summary>
    private sealed class ThrowingWriter(string message) : StringWriter
    {
        public override void WriteLine(string? value) => throw new InvalidOperationException(message);
        public override void Write(string? value) => throw new InvalidOperationException(message);
    }

    private static string Single(StringWriter error) => Assert.Single(error.ToString().TrimEnd('\r', '\n').Split('\n')).TrimEnd('\r');

    // ---------- QS-073-3: N03, N06, N07/N08 (create-admin) ----------

    /// <summary>N03: <c>e.Message</c> có xuống dòng ở phần ngoài nháy → vẫn một dòng (mã cũ chỉ đạt vì đoạn che nuốt mất xuống dòng).</summary>
    [Fact]
    public async Task CreateAdmin_Exit1_MessageWithLineBreaks_IsOneLine()
    {
        Assert.DoesNotContain('\n', CommandHostFailure.DescribeUnexpected("Câu", new InvalidOperationException("dòng 1\r\ndòng 2\ndòng 3\rhết"),
            CommandLineArguments.Parse([Recompute]), _ => null));
        await using var services = new ServiceCollection()
            .AddScoped<UserAdministrationService>(_ => throw new InvalidOperationException("dòng 1\r\ndòng 2\ndòng 3\rhết")).BuildServiceProvider();
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(1, await AdminCommand.ExecuteAsync(services, new AdminCommand.Request("qc.x", null, ValidPassword, null), output, error));
        var line = Single(error);
        Assert.StartsWith(AdminSentence, line);
        Assert.DoesNotContain('\r', line);
        Assert.Contains("dòng 1 dòng 2", line);
    }

    /// <summary>
    /// N06/N08: mật khẩu chuỗi kết nối chỉ có ở chuỗi kết nối thật (appsettings — không trên dòng lệnh, không ở biến môi trường) → không xuất hiện,
    /// cả khi truyền thẳng cho <see cref="AdminCommand.ExecuteAsync"/> lẫn khi chỉ nằm trong <see cref="AdminCommand.Request"/>.
    /// </summary>
    [Fact]
    public async Task CreateAdmin_Exit1_ConnectionPasswordFromAppSettingsOnly_IsMasked()
    {
        const string secret = "AppSet-Pw-076-k";
        var connection = $"Data Source=C:\\d\\X.db;Password={secret}";
        await using var services = new ServiceCollection()
            .AddScoped<UserAdministrationService>(_ => throw new InvalidOperationException($"open failed (pw {secret}) for 'System.{secret}'"))
            .BuildServiceProvider();
        string[] args = [Admin, "--username", "qc.x"];
        foreach (var viaRequest in new[] { false, true })
        {
            using var output = new StringWriter();
            using var error = new StringWriter();
            var request = new AdminCommand.Request("qc.x", null, ValidPassword, null, viaRequest ? args : null, viaRequest ? connection : null, _ => null);
            var code = viaRequest
                ? await AdminCommand.ExecuteAsync(services, request, output, error)
                : await AdminCommand.ExecuteAsync(services, request, output, error, args, _ => null, connection);
            Assert.Equal(1, code);
            Assert.StartsWith(AdminSentence, Single(error));
            Assert.DoesNotContain(secret, output + error.ToString(), StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>N07: giá trị dòng lệnh nằm trong <see cref="AdminCommand.Request"/> (không truyền riêng) vẫn được che.</summary>
    [Fact]
    public async Task CreateAdmin_Exit1_CommandLineValueCarriedByRequest_IsMasked()
    {
        const string value = "Cmd-Val-076-zxc";
        await using var services = new ServiceCollection()
            .AddScoped<UserAdministrationService>(_ => throw new InvalidOperationException($"bad level {value} here")).BuildServiceProvider();
        using var output = new StringWriter();
        using var error = new StringWriter();
        var request = new AdminCommand.Request("qc.x", null, ValidPassword, null, [Admin, "--username", "qc.x", "--Logging:LogLevel:Default", value], null, _ => null);
        Assert.Equal(1, await AdminCommand.ExecuteAsync(services, request, output, error));
        Assert.DoesNotContain(value, error.ToString());
    }

    /// <summary>
    /// N07/N08 (nối dây): <see cref="AdminCommand.PrepareAsync"/> ghi dòng lệnh, chuỗi kết nối thật và bộ đọc biến môi trường vào yêu cầu — Program.cs
    /// chỉ chuyển yêu cầu sang <see cref="AdminCommand.CompleteAsync"/>, không còn tham số riêng để quên. Lỗi khi chuẩn bị CSDL thì che bằng chính các giá trị đó.
    /// </summary>
    [Fact]
    public async Task PrepareAsync_CarriesArgumentsAndConnection_CompleteAsyncMasksPrepareFailure()
    {
        using var temp = new Task032Support.TempDir();
        var connection = $"Data Source={temp.Combine("khong-co.db")};Password=Prep-Pw-076-m";
        string[] args = [Admin, "--username", "qc.prep", "--Logging:LogLevel:Default", "Prep-Val-076-n"];
        Func<string, string?> environment = name => name == AdminCommand.PasswordVariable ? ValidPassword : null;
        await using var identity = TestAuth.IdentityServices($"Data Source={temp.Combine("khong-co.db")};Pooling=False");
        using var output = new StringWriter();
        using var error = new StringWriter();
        var (request, code) = await AdminCommand.PrepareAsync(identity, args, environment, new StringReader(""), true, output, error, connection);
        if (request is null) { Assert.Fail($"{code}: {error}"); return; }
        Assert.Equal(args, request.Arguments);
        Assert.Equal(connection, request.ConnectionString);
        Assert.Same(environment, request.Environment);

        using var failure = new StringWriter();
        var exit = await AdminCommand.CompleteAsync(identity, request, () => throw new InvalidOperationException(
            $"migrate failed: {connection} level Prep-Val-076-n pw {ValidPassword} at 'Prep-Pw-076-m:Sub'"), output, failure);
        Assert.Equal(1, exit);
        var line = Single(failure);
        Assert.StartsWith(AdminSentence + "InvalidOperationException: migrate failed: ", line);
        foreach (var probe in new[] { "Prep-Pw-076-m", "Prep-Val-076-n", ValidPassword }) Assert.DoesNotContain(probe, line, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(temp.Combine("khong-co.db")));
    }

    /// <summary>Chuẩn bị CSDL thành công → <see cref="AdminCommand.CompleteAsync"/> tiếp tục tạo tài khoản (đường cũ của ExecuteAsync).</summary>
    [Fact]
    public async Task CompleteAsync_AfterSuccessfulPreparation_RunsExecute()
    {
        var prepared = false;
        await using var services = new ServiceCollection()
            .AddScoped<UserAdministrationService>(_ => throw new InvalidOperationException("tới bước tạo tài khoản")).BuildServiceProvider();
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = await AdminCommand.CompleteAsync(services, new AdminCommand.Request("qc.x", null, ValidPassword, null),
            () => { prepared = true; return Task.CompletedTask; }, output, error);
        Assert.True(prepared);
        Assert.Equal(1, exit);
        Assert.Contains("tới bước tạo tài khoản", Single(error));
    }

    // ---------- QS-073-3: N09, N10, N11 (recompute-study-status) ----------

    /// <summary>
    /// N09/N10/N11: ngoại lệ do test tạo trong khối <c>try</c> của <see cref="RecomputeStatusCommand.RunAsync"/> (ghi dòng "CSDL:") chứa ký tự điều khiển,
    /// mật khẩu của chuỗi kết nối thật (không trên dòng lệnh) và giá trị dòng lệnh → mã 1, một dòng, ký tự điều khiển đã thoát, không lộ gì.
    /// </summary>
    [Fact]
    public async Task Recompute_Exit1_EscapesControlCharacters_MasksRealConnectionAndCommandLine()
    {
        const string password = "Rc-Pw-076-qwe";
        const string value = "Rc-Val-076-asd";
        var connection = $"Data Source=C:\\d\\X.db;Password={password}";
        await using var services = new ServiceCollection().BuildServiceProvider();
        using var output = new ThrowingWriter($"write failed\u001b[2J\u0007 pw={password}x {password} level {value} at 'System.{password}'");
        using var error = new StringWriter();
        var code = await RecomputeStatusCommand.RunAsync(services, connection, [Recompute, "--Logging:LogLevel:Default", value], new StringReader(""),
            output, error, _ => null, _ => null);
        Assert.Equal(1, code);
        var line = Single(error);
        Assert.StartsWith("Không tính lại được trạng thái Study (Chi tiết: InvalidOperationException: write failed", line);
        Assert.DoesNotContain('\u001b', line);
        Assert.DoesNotContain('\u0007', line);
        Assert.Contains(@"\u001B[2J\u0007", line);
        Assert.DoesNotContain(password, line, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(value, line);
    }

    // ---------- BUG-076 và QS-073-4: tiến trình thật ----------

    private static Dictionary<string, string> AdminEnvironment(string password = ValidPassword) => new()
    {
        ["ASPNETCORE_ENVIRONMENT"] = "Production", [AdminCommand.PasswordVariable] = password
    };

    private static Dictionary<string, string> Hashes(string directory) =>
        Directory.GetFileSystemEntries(directory).Order(StringComparer.Ordinal)
            .ToDictionary(p => Path.GetFileName(p), p => Directory.Exists(p) ? "<thư mục>" : Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))));

    private static void AssertExit1OneLine(DevFix067Support.ProcessResult result, string name, params string[] probes)
    {
        var detail = $"{name}: exit={result.Exit}\n--- stdout\n{result.Output}\n--- stderr\n{result.Error}";
        Assert.True(result.Exit == 1, detail);
        var line = Assert.Single(result.Error.TrimEnd().Split('\n'));
        Assert.True(line.StartsWith(AdminSentence, StringComparison.Ordinal), detail);
        Assert.DoesNotContain("Unhandled exception", result.Output + result.Error);
        Assert.DoesNotContain("   at ", result.Output + result.Error);
        Assert.DoesNotContain("fail: Microsoft.EntityFrameworkCore", result.Output + result.Error);
        foreach (var probe in probes) Assert.DoesNotContain(probe, result.Output + result.Error, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// BUG-076 ca 1: tệp X.db không phải CSDL (nội dung văn bản) → mã 1, một dòng câu chính, không stack trace; tệp giữ nguyên byte, không tạo tệp mới.
    /// Mã cũ: "Unhandled exception. Microsoft.Data.Sqlite.SqliteException … 'file is not a database'" + 18 dòng "at", mã 0xE0434352.
    /// </summary>
    [Fact]
    public async Task Process_CreateAdmin_FileIsNotADatabase_Exit1OneLine_FileUnchanged()
    {
        using var temp = new Task032Support.TempDir();
        var directory = Directory.CreateDirectory(temp.Combine("G")).FullName;
        var x = Path.Combine(directory, "X.db");
        await File.WriteAllTextAsync(x, "Đây không phải CSDL SQLite — tệp văn bản thử của DEV-FIX-076.\n" + new string('x', 4096));
        var before = Hashes(directory);
        var result = await DevFix067Support.RunAsync(directory, AdminEnvironment(), Admin, "--username", "qc.g", Cs, $"Data Source={x}");
        AssertExit1OneLine(result, "tệp không phải CSDL", ValidPassword);
        Assert.Contains($"CSDL: {x} (theo --ConnectionStrings:AnalyzerDatabase trên dòng lệnh)", result.Output);
        Assert.Equal(before, Hashes(directory));
    }

    /// <summary>
    /// BUG-076 ca 2: X.db hợp lệ đã migrate (do chính create-admin tạo), chuỗi kết nối có <c>Password=</c> (dòng lệnh; rồi biến môi trường) → mã 1, một dòng,
    /// mật khẩu không xuất hiện, các tệp trong thư mục không đổi byte. Mã cũ: "Unhandled exception. System.InvalidOperationException: You specified a password…".
    /// </summary>
    [Fact]
    public async Task Process_CreateAdmin_PasswordInConnectionString_Exit1OneLine_DatabaseUnchanged()
    {
        const string secret = "Pw-Thu-076-Khong-Ho-Tro";
        using var temp = new Task032Support.TempDir();
        var directory = Directory.CreateDirectory(temp.Combine("P")).FullName;
        var x = Path.Combine(directory, "X.db");
        var first = await DevFix067Support.RunAsync(directory, AdminEnvironment(), Admin, "--username", "qc.dau", Cs, $"Data Source={x}");
        Assert.True(first.Exit == 0, first.Output + first.Error);
        SqliteConnection.ClearAllPools();
        var before = Hashes(directory);
        var onCommandLine = await DevFix067Support.RunAsync(directory, AdminEnvironment(), Admin, "--username", "qc.hai", Cs, $"Data Source={x};Password={secret}");
        AssertExit1OneLine(onCommandLine, "Password= trên dòng lệnh", secret, ValidPassword);
        Assert.Equal(before, Hashes(directory));
        var environment = AdminEnvironment();
        environment["ConnectionStrings__AnalyzerDatabase"] = $"Data Source={x};Password={secret}";
        var fromEnvironment = await DevFix067Support.RunAsync(directory, environment, Admin, "--username", "qc.ba");
        AssertExit1OneLine(fromEnvironment, "Password= ở biến môi trường", secret, ValidPassword);
        Assert.Equal(before, Hashes(directory));
    }

    /// <summary>
    /// QS-073-4 (ca M06 của QC): trigger chặn INSERT vào AspNetUsers với thông điệp chứa mật khẩu Quản trị. stderr là một dòng đã che; stdout không còn log
    /// EF Core (mã cũ in "fail: Microsoft.EntityFrameworkCore.Update[10000]" kèm stack trace và "SQLite Error 19: '… &lt;mật khẩu&gt;'" ra stdout).
    /// Đối chứng: không có tài khoản nào được tạo; lần chạy thành công vẫn in đủ dòng "CSDL:" và "Đã tạo tài khoản".
    /// </summary>
    [Fact]
    public async Task Process_CreateAdmin_SaveFails_NoEfLogOnConsole_SecretNotPrinted()
    {
        const string password = "Mk-Trigger-076-Bi-Mat";
        using var temp = new Task032Support.TempDir();
        var directory = Directory.CreateDirectory(temp.Combine("T")).FullName;
        var x = Path.Combine(directory, "X.db");
        var first = await DevFix067Support.RunAsync(directory, AdminEnvironment(), Admin, "--username", "qc.dau", Cs, $"Data Source={x}");
        Assert.True(first.Exit == 0, first.Output + first.Error);
        Assert.Contains("Đã tạo tài khoản Quản trị 'qc.dau'", first.Output);
        await using (var connection = new SqliteConnection($"Data Source={x};Pooling=False"))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = $"CREATE TRIGGER df076_chan BEFORE INSERT ON AspNetUsers BEGIN SELECT RAISE(ABORT, 'qc chan: {password}'); END;";
            await command.ExecuteNonQueryAsync();
        }
        SqliteConnection.ClearAllPools();
        var result = await DevFix067Support.RunAsync(directory, AdminEnvironment(password), Admin, "--username", "qc.hai", Cs, $"Data Source={x}");
        AssertExit1OneLine(result, "trigger chặn INSERT", password);
        Assert.Contains($"CSDL: {x} (theo --ConnectionStrings:AnalyzerDatabase trên dòng lệnh)", result.Output);
        await using (var connection = new SqliteConnection($"Data Source={x};Mode=ReadOnly;Pooling=False"))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM AspNetUsers";
            Assert.Equal(1L, (long)(await command.ExecuteScalarAsync())!);
        }
    }

    // ---------- QS-073-5: MSA.Backup một dòng ----------

    /// <summary>
    /// ADR-004 §4.7 mục 5, 12(c): đường dẫn có xuống dòng đi vào thông điệp lỗi (không thấy tệp; lỗi đọc/ghi khi tạo thư mục đích) → mỗi thông điệp một dòng.
    /// Mã cũ in đường dẫn nguyên văn, thông điệp vỡ thành nhiều dòng.
    /// </summary>
    [Fact]
    public void Backup_ErrorMessages_AreOneLine()
    {
        using var temp = new Task032Support.TempDir();
        var missing = temp.Combine("khong\r\nco.db");
        using (var error = new StringWriter())
        {
            Assert.Equal(BackupCli.Failed, BackupCli.Run(["verify", "--file", missing], new StringWriter(), error));
            Assert.StartsWith("LỖI: Không thấy tệp: ", Assert.Single(error.ToString().TrimEnd().Split('\n')));
        }
        var database = temp.Combine("data", "X.db");
        Directory.CreateDirectory(Path.GetDirectoryName(database)!);
        using (var connection = new SqliteConnection($"Data Source={database};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE t (x); INSERT INTO t VALUES (1);";
            command.ExecuteNonQuery();
        }
        SqliteConnection.ClearAllPools();
        using (var error = new StringWriter())
        {
            var code = BackupCli.Run(["backup", "--database", database, "--target", temp.Combine("dich\nden")], new StringWriter(), error);
            Assert.NotEqual(BackupCli.Ok, code);
            var lines = error.ToString().TrimEnd().Split('\n');
            Assert.True(lines.Length == 1 || (lines.Length == 2 && lines[1].StartsWith("Chạy 'MSA.Backup --help'", StringComparison.Ordinal)), error.ToString());
            Assert.StartsWith("LỖI: ", lines[0]);
        }
    }
}
