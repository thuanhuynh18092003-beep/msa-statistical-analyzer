using Microsoft.Extensions.DependencyInjection;
using MSA.Analyzer.Infrastructure.Identity;
using MSA.Analyzer.Tests.DevFix067;
using MSA.Analyzer.Tests.Task032;
using MSA.Analyzer.Web.Hosting;

namespace MSA.Analyzer.Tests.DevFix073;

/// <summary>
/// DEV-FIX-073 (mở rộng phạm vi, ADR-004 §4.7 mục 7 và 12(b)): lỗi không lường trước (mã 1) của <c>create-admin</c> và <c>recompute-study-status</c>.
/// Trước đây chi tiết là <c>e.Message</c> nguyên văn (<c>"Không tạo được tài khoản Quản trị: " + e.Message</c>,
/// <c>"Không tính lại được trạng thái Study (" + e.Message + ")."</c>). Nay: câu chính tiếng Việt giữ nguyên, mã 1, một dòng,
/// <c>(Chi tiết: &lt;Kiểu&gt;: &lt;e.Message đã che&gt;)</c> qua cùng bộ che với thông điệp cấu hình (BUG-060/QS-14, BUG-074).
/// Theo §4.7 mục 6 và 11: test khẳng định câu chính, mã thoát, một dòng và việc chuỗi thử không xuất hiện; chỉ khẳng định nội dung <c>e.Message</c>
/// khi chính test tạo ra ngoại lệ.
/// </summary>
public sealed class DevFix073UnexpectedErrorTests
{
    private const string Cs = "--ConnectionStrings:AnalyzerDatabase";
    private const string Recompute = RecomputeStatusCommand.Name;
    private const string Admin = AdminCommand.Name;
    private const string CommandLineValue = "Cmd-Val-073-qwe";
    private const string EnvironmentValue = "Env-Val-073-rty";
    private const string ConnectionSecret = "Cs-Pass-073-uio";
    private const string AdminPassword = "Admin-Pass-073-Kiem!";
    private static readonly string[] Probes = [CommandLineValue, EnvironmentValue, ConnectionSecret, AdminPassword, "Lo-Secret-Part"];

    private static void AssertNoProbe(string text)
    {
        foreach (var probe in Probes) Assert.DoesNotContain(probe, text, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Ngoại lệ do test tạo: <c>e.Message</c> chứa chuỗi kết nối có <c>Password=</c>, giá trị dòng lệnh (ngoài nháy và trong nháy có dấu nháy),
    /// giá trị biến môi trường của khóa được chấp nhận, mật khẩu Quản trị, đường dẫn, và xuống dòng.
    /// </summary>
    private static string CraftedMessage(string directory) =>
        $"Open failed for 'Data Source={directory}\\X.db;Password={ConnectionSecret}' (level {CommandLineValue}),\r\nvalue 'ab'Lo-Secret-Part'cd' at " +
        $"'Logging:File:Path', root {EnvironmentValue}; pwd={ConnectionSecret}; user secret {AdminPassword}.";

    private static Func<string, string?> Env(string? connectionString = null) => name => name switch
    {
        "DataProtection__KeysPath" => EnvironmentValue,
        "ConnectionStrings__AnalyzerDatabase" => connectionString,
        _ => null
    };

    /// <summary>Hàm dùng chung: câu chính giữ nguyên, kiểu ngoại lệ, một dòng, mọi chuỗi thử bị che; tên khóa trong chi tiết giữ nguyên.</summary>
    [Fact]
    public void DescribeUnexpected_MasksKnownValuesAndPasswords_OneLine()
    {
        var parsed = CommandLineArguments.Parse([Recompute, "--Logging:LogLevel:Default", CommandLineValue, Cs, $"Data Source=C:\\d\\X.db;Password={ConnectionSecret}"]);
        Assert.Null(parsed.Error);
        var text = CommandHostFailure.DescribeUnexpected("Không tính lại được trạng thái Study", new InvalidOperationException(CraftedMessage("C:\\d")),
            parsed, Env(), AdminPassword);
        Assert.StartsWith("Không tính lại được trạng thái Study (Chi tiết: InvalidOperationException: ", text);
        Assert.EndsWith(").", text);
        Assert.DoesNotContain('\n', text);
        Assert.DoesNotContain('\r', text);
        AssertNoProbe(text);
        Assert.Contains("at 'Logging:File:Path'", text);
    }

    /// <summary>
    /// Mật khẩu trong chuỗi kết nối chỉ có ở appsettings (không trên dòng lệnh, không ở biến môi trường) → vẫn che nhờ chuỗi kết nối thật của lệnh;
    /// <c>Password=</c>/<c>Pwd=</c> luôn bị che kể cả không biết trước giá trị.
    /// </summary>
    [Fact]
    public void DescribeUnexpected_ConnectionPasswordFromAppSettings_Masked()
    {
        var parsed = CommandLineArguments.Parse([Recompute]);
        Assert.Null(parsed.Error);
        var connection = $"Data Source=C:\\d\\X.db;Password='{ConnectionSecret}'";
        var known = CommandHostFailure.DescribeUnexpected("Không tính lại được trạng thái Study",
            new InvalidOperationException($"Bad password {ConnectionSecret} for file."), parsed, _ => null, connection);
        AssertNoProbe(known);
        var unknown = CommandHostFailure.DescribeUnexpected("Không tính lại được trạng thái Study",
            new InvalidOperationException("Open failed: Password=Unknown-Pass-073;Pwd = Other-073 end"), parsed, _ => null);
        Assert.DoesNotContain("Unknown-Pass-073", unknown);
        Assert.DoesNotContain("Other-073", unknown);
    }

    /// <summary>
    /// <see cref="AdminCommand.ExecuteAsync"/>: ngoại lệ chưa phân loại (dịch vụ tài khoản ném <see cref="InvalidOperationException"/> với thông điệp
    /// chứa mật khẩu và giá trị cấu hình) → mã 1, một dòng "Không tạo được tài khoản Quản trị (Chi tiết: …)", không lộ chuỗi thử nào.
    /// Mã cũ: "Không tạo được tài khoản Quản trị: " + e.Message (lộ toàn bộ).
    /// </summary>
    [Fact]
    public async Task CreateAdmin_Exit1_DetailMasked()
    {
        var connection = $"Data Source=C:\\d\\X.db;Password={ConnectionSecret}";
        await using var services = new ServiceCollection()
            .AddScoped<UserAdministrationService>(_ => throw new InvalidOperationException(CraftedMessage("C:\\d")))
            .BuildServiceProvider();
        using var output = new StringWriter();
        using var error = new StringWriter();
        string[] args = [Admin, "--username", "qc.x", "--Logging:LogLevel:Default", CommandLineValue, Cs, connection];
        var code = await AdminCommand.ExecuteAsync(services, new AdminCommand.Request("qc.x", null, AdminPassword, "C:\\d\\X.db"), output, error,
            args, Env(), connection);
        Assert.Equal(1, code);
        var line = Assert.Single(error.ToString().TrimEnd().Split('\n'));
        Assert.StartsWith("Không tạo được tài khoản Quản trị (Chi tiết: InvalidOperationException: ", line);
        AssertNoProbe(output + error.ToString());
    }

    /// <summary>
    /// <see cref="RecomputeStatusCommand.RunAsync"/>: chuỗi kết nối sai giá trị <c>Mode</c> (ngoại lệ thật của Microsoft.Data.Sqlite, không thuộc nhóm
    /// đã phân loại) có <c>Password=</c> → mã 1, một dòng "Không tính lại được trạng thái Study (Chi tiết: …)", giá trị Mode và mật khẩu không xuất hiện.
    /// </summary>
    [Fact]
    public async Task Recompute_Exit1_DetailMasked()
    {
        var connection = $"Data Source=C:\\d\\X.db;Password={ConnectionSecret};Mode={CommandLineValue}";
        await using var services = new ServiceCollection().BuildServiceProvider();
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await RecomputeStatusCommand.RunAsync(services, connection, [Recompute, Cs, connection], new StringReader(""), output, error,
            _ => null, _ => null);
        Assert.Equal(1, code);
        var line = Assert.Single(error.ToString().TrimEnd().Split('\n'));
        Assert.StartsWith("Không tính lại được trạng thái Study (Chi tiết: ", line);
        AssertNoProbe(output + error.ToString());
    }

    /// <summary>
    /// Trên bản build thật: <c>recompute-study-status</c> với tệp CSDL có sẵn và <c>Password=</c> trong chuỗi kết nối (dòng lệnh, rồi biến môi trường)
    /// → mở CSDL lỗi thật (SQLite đi kèm không hỗ trợ mã hóa; ngoại lệ không thuộc nhóm đã phân loại) → mã 1, một dòng tiếng Việt, chi tiết đã che,
    /// mật khẩu không xuất hiện, không tạo tệp mới, tệp CSDL không đổi.
    /// </summary>
    [Fact]
    public async Task Process_Recompute_Exit1_DetailMasked()
    {
        using var temp = new Task032Support.TempDir();
        for (var i = 0; i < 2; i++)
        {
            var directory = Directory.CreateDirectory(temp.Combine("C" + i)).FullName;
            var database = Path.Combine(directory, "X.db");
            File.WriteAllBytes(database, []);
            var connection = $"Data Source={database};Password={ConnectionSecret}";
            var env = new Dictionary<string, string> { ["ASPNETCORE_ENVIRONMENT"] = "Production" };
            string[] args = i == 0 ? [Recompute, Cs, connection] : [Recompute];
            if (i == 1) env["ConnectionStrings__AnalyzerDatabase"] = connection;
            var result = await DevFix067Support.RunAsync(directory, env, args);
            var detail = $"C{i}: exit={result.Exit}\n{result.Output}\n{result.Error}";
            Assert.True(result.Exit == 1, detail);
            var line = Assert.Single(result.Error.TrimEnd().Split('\n'));
            Assert.True(line.StartsWith("Không tính lại được trạng thái Study (Chi tiết: ", StringComparison.Ordinal), detail);
            AssertNoProbe(result.Output + result.Error);
            Assert.DoesNotContain("   at ", result.Error);
            Assert.Equal([database], Directory.GetFileSystemEntries(directory));
            Assert.Equal(0, new FileInfo(database).Length);
        }
    }
}
