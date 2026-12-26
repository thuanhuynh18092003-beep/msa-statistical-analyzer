using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MSA.Analyzer.Infrastructure.Data.WriteGate;
using MSA.Analyzer.Tests.Task032;
using MSA.Analyzer.Web.Hosting;

namespace MSA.Analyzer.Tests.DevFix067;

/// <summary>
/// DEV-FIX-067, phần lệnh một lần:
/// BUG-060 — che giá trị trong thông điệp "Không đọc được cấu hình…" theo vị trí: giá trị từ biến môi trường (S51, S53), đường dẫn viết <c>/</c> (S40)
/// được che; tên khóa không bị che một phần (H13).
/// QS-14 — hai ca bắt đột biến M12 (bỏ che mẫu <c>'khóa' = 'giá trị'</c>) và M20 (giá trị host trên dòng lệnh không vào danh sách che).
/// BUG-066 — kiểm phòng thủ "--username" của <see cref="AdminCommand.PrepareAsync"/> chạy tới được và có thông điệp riêng.
/// </summary>
public sealed class DevFix067CommandLineTests
{
    private const string Cs = "--ConnectionStrings:AnalyzerDatabase";
    private const string Recompute = RecomputeStatusCommand.Name;
    private const string Admin = AdminCommand.Name;
    private const string X = "Data Source=C:\\du-lieu\\X.db";
    private const string Secret = "Secr3t-QC-067-xyz";

    private static ParsedCommandLine Parse(params string[] args)
    {
        var parsed = CommandLineArguments.Parse(args);
        Assert.Null(parsed.Error);
        return parsed;
    }

    private static Func<string, string?> Env(params (string Name, string Value)[] values) =>
        name => values.FirstOrDefault(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase)).Value;

    // ---------- QS-14 ----------

    /// <summary>
    /// QS-14 (đột biến M12): thông điệp của bộ đọc ứng dụng mà giá trị KHÔNG có trên dòng lệnh (lấy từ biến môi trường hoặc appsettings) → vẫn <c>'…'</c>.
    /// Ca cũ chỉ thử giá trị trên dòng lệnh, nên bỏ cơ chế che theo mẫu vẫn đạt nhờ cơ chế thay chuỗi.
    /// </summary>
    [Fact]
    public void Describe_AppReaderMessage_ValueNotOnCommandLine_StillMasked()
    {
        var parsed = Parse(Recompute, Cs, X);
        var exception = Assert.Throws<InvalidOperationException>(() => SqliteWriteGateOptions.FromConfiguration(
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [SqliteWriteGateOptions.EnabledKey] = Secret }).Build(), "Production"));
        var message = CommandHostFailure.Describe(parsed, exception, Env(("Database__WriteGate__Enabled", Secret)));
        Assert.Equal("Không đọc được cấu hình cho lệnh recompute-study-status: Cấu hình 'Database:WriteGate:Enabled' = '…' không hợp lệ: " +
            "phải là true hoặc false. Sửa khóa hoặc giá trị (trên dòng lệnh hoặc biến môi trường) rồi chạy lại. Chưa mở hay tạo tệp CSDL.", message);
        // Không có biến môi trường nào chứa giá trị (appsettings): vẫn che.
        Assert.DoesNotContain(Secret, CommandHostFailure.Describe(parsed, exception, _ => null), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// QS-14 (đột biến M20): chi tiết .NET chứa giá trị host trên dòng lệnh ở chỗ KHÔNG có nháy → chỉ che được nhờ danh sách giá trị dòng lệnh.
    /// </summary>
    [Fact]
    public void Describe_DotNetDetail_UnquotedCommandLineValue_Masked()
    {
        var parsed = Parse(Recompute, "--Logging:LogLevel:Default", Secret, Cs, X);
        var message = CommandHostFailure.Describe(parsed, new InvalidOperationException($"Level {Secret} is not a valid LogLevel."), _ => null);
        Assert.DoesNotContain(Secret, message, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith("(Chi tiết: InvalidOperationException: Level … is not a valid LogLevel.)", message);
    }

    // ---------- BUG-060 ----------

    /// <summary>BUG-060 S51: chi tiết .NET (thông điệp thật của bộ cấu hình log) với giá trị từ biến môi trường, không có trên dòng lệnh → che theo vị trí.</summary>
    [Fact]
    public void Describe_DotNetDetail_QuotedValueFromEnvironment_Masked()
    {
        var parsed = Parse(Recompute, Cs, X);
        var message = CommandHostFailure.Describe(parsed, new InvalidOperationException($"Configuration value '{Secret}' is not supported."), _ => null);
        Assert.DoesNotContain(Secret, message, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith("(Chi tiết: InvalidOperationException: Configuration value '…' is not supported.)", message);
    }

    /// <summary>BUG-060: tên khóa và tên kiểu trong chi tiết .NET giữ nguyên; giá trị che (kể cả khi trùng tên khóa chỉ một phần).</summary>
    [Fact]
    public void Mask_DotNetDetail_KeepsKeysAndTypes_MasksValues()
    {
        Assert.Equal("Failed to convert configuration value '…' at 'Database:WriteGate:TimeoutSeconds' to type 'System.Int32'.",
            CommandHostFailure.Mask($"Failed to convert configuration value '{Secret}' at 'Database:WriteGate:TimeoutSeconds' to type 'System.Int32'.", []));
        Assert.Equal("Khóa 'Logging:File:Path' sai: '…'", CommandHostFailure.Mask($"Khóa 'Logging:File:Path' sai: '{Secret}'", []));
        // Giá trị trùng hệt tên khóa được chấp nhận vẫn bị che (giá trị đã biết).
        Assert.Equal("value '…'", CommandHostFailure.Mask("value 'Logging:File:Path'", ["Logging:File:Path"]));
    }

    /// <summary>
    /// BUG-060 S40/S53: đường dẫn (dạng '/' trên dòng lệnh, hay từ biến môi trường ASPNETCORE_CONTENTROOT) mà .NET chuẩn hóa → chi tiết
    /// <see cref="DirectoryNotFoundException"/> không in đường dẫn; chuỗi đã chuẩn hóa ở loại ngoại lệ khác cũng được che.
    /// </summary>
    [Fact]
    public void Describe_NormalizedPaths_FromCommandLineOrEnvironment_Masked()
    {
        var slash = $"C:/khong-ton-tai-067/{Secret}";
        var normalized = $"C:\\khong-ton-tai-067\\{Secret}\\";
        var fromCommandLine = Parse(Recompute, "--contentRoot", slash, Cs, X);
        var fromEnvironment = Parse(Recompute, Cs, X);
        foreach (var (parsed, env) in new[] { (fromCommandLine, Env()), (fromEnvironment, Env(("ASPNETCORE_CONTENTROOT", slash))) })
        {
            var notFound = CommandHostFailure.Describe(parsed, new DirectoryNotFoundException(normalized), env);
            Assert.DoesNotContain(Secret, notFound, StringComparison.OrdinalIgnoreCase);
            Assert.StartsWith("Không đọc được cấu hình cho lệnh recompute-study-status: thư mục không tồn tại", notFound);
            Assert.EndsWith("(Chi tiết: DirectoryNotFoundException: không in đường dẫn)", notFound);
            var other = CommandHostFailure.Describe(parsed, new InvalidOperationException($"Root {normalized} is invalid."), env);
            Assert.DoesNotContain(Secret, other, StringComparison.OrdinalIgnoreCase);
        }
        var load = CommandHostFailure.Describe(fromEnvironment, new FileNotFoundException($"Could not load file or assembly '{Secret}'."), _ => null);
        Assert.DoesNotContain(Secret, load, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith("(Chi tiết: FileNotFoundException: không in tên tệp)", load);
    }

    /// <summary>
    /// BUG-060 H13: giá trị trùng một phần tên khóa hoặc câu quy tắc (≥ 4 ký tự) → tên khóa và câu quy tắc giữ nguyên, chỉ giá trị bị che.
    /// Mã cũ: <c>'Database:Write…:Guard'</c>, <c>phải là Throw … Log</c>.
    /// </summary>
    [Theory]
    [InlineData("Gate")]
    [InlineData("Database")]
    [InlineData("hoặc")]
    [InlineData("WriteGate:Guard")]
    public void Describe_ValueOverlapsKeyOrRule_KeyAndRuleIntact(string value)
    {
        var parsed = Parse(Recompute, "--Database:WriteGate:Guard", value, Cs, X);
        var exception = Assert.Throws<InvalidOperationException>(() => SqliteWriteGateOptions.FromConfiguration(
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [SqliteWriteGateOptions.GuardKey] = value }).Build(), "Production"));
        Assert.StartsWith("Không đọc được cấu hình cho lệnh recompute-study-status: Cấu hình 'Database:WriteGate:Guard' = '…' không hợp lệ: " +
            "phải là Throw hoặc Log. Sửa khóa", CommandHostFailure.Describe(parsed, exception, _ => null));
    }

    /// <summary>BUG-060: giá trị có dấu nháy, giá trị trong ngoặc sau tên khóa (AuthenticationSetup) cũng được che theo vị trí.</summary>
    [Fact]
    public void Mask_AppReader_ValueWithQuote_AndParenthesizedValues()
    {
        Assert.Equal("Cấu hình 'Hsts:MaxAgeDays' = '…' không hợp lệ: phải là số nguyên dương.",
            CommandHostFailure.Mask("Cấu hình 'Hsts:MaxAgeDays' = 'a'b c' không hợp lệ: phải là số nguyên dương.", []));
        Assert.Equal("Cấu hình 'Authentication:IdleTimeoutMinutes' (…) không được lớn hơn 'Authentication:AbsoluteTimeoutHours' (…).",
            CommandHostFailure.Mask("Cấu hình 'Authentication:IdleTimeoutMinutes' (600) không được lớn hơn 'Authentication:AbsoluteTimeoutHours' (8 giờ).", []));
    }

    /// <summary>
    /// BUG-060 trên bản build thật (S51, S53, S40, H13 của QC): mã 2, một dòng, chuỗi thử không xuất hiện ở stdout/stderr, tên khóa giữ nguyên;
    /// không tạo tệp nào.
    /// </summary>
    [Fact]
    public async Task Process_ValuesFromEnvironmentAndNormalizedPaths_NotPrinted()
    {
        using var temp = new Task032Support.TempDir();
        var cases = new (string Name, Dictionary<string, string> Env, Func<string, string[]> Args, string? Expected)[]
        {
            ("S51 LogLevel từ biến môi trường", new() { ["Logging__LogLevel__Default"] = Secret },
                x => [Recompute, Cs, $"Data Source={x}"], null),
            ("S53 ASPNETCORE_CONTENTROOT không tồn tại", new() { ["ASPNETCORE_CONTENTROOT"] = Path.Combine(temp.Path, "khong-ton-tai-067", Secret) },
                x => [Recompute, Cs, $"Data Source={x}"], "Không đọc được cấu hình cho lệnh recompute-study-status: thư mục không tồn tại"),
            ("S40 --contentRoot dạng /", new(),
                x => [Recompute, "--contentRoot", Path.Combine(temp.Path, "khong-ton-tai-067", Secret).Replace('\\', '/'), Cs, $"Data Source={x}"],
                "Không đọc được cấu hình cho lệnh recompute-study-status: thư mục không tồn tại"),
            ("H13 giá trị trùng một phần tên khóa", new(),
                x => [Recompute, "--Database:WriteGate:Guard", "Gate", Cs, $"Data Source={x}"],
                "Không đọc được cấu hình cho lệnh recompute-study-status: Cấu hình 'Database:WriteGate:Guard' = '…' không hợp lệ: phải là Throw hoặc Log."),
        };
        for (var i = 0; i < cases.Length; i++)
        {
            var (name, env, build, expected) = cases[i];
            var directory = Directory.CreateDirectory(temp.Combine("C" + i)).FullName;
            env["ASPNETCORE_ENVIRONMENT"] = "Production";
            var result = await DevFix067Support.RunAsync(directory, env, build(Path.Combine(directory, "X.db")));
            var detail = $"{name}: exit={result.Exit}\n{result.Output}\n{result.Error}";
            Assert.True(result.Exit == 2, detail);
            if (expected is not null) Assert.True(result.Error.StartsWith(expected, StringComparison.Ordinal), detail);
            else Assert.True(result.Error.StartsWith("Không đọc được cấu hình cho lệnh recompute-study-status: ", StringComparison.Ordinal), detail);
            Assert.Single(result.Error.TrimEnd().Split('\n'));
            Assert.DoesNotContain(Secret, result.Output + result.Error, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("   at ", result.Error);
            Assert.Empty(Directory.GetFileSystemEntries(directory));
        }
    }

    // ---------- BUG-066 ----------

    /// <summary>
    /// BUG-066 (QS-063-1): kiểm phòng thủ trong <see cref="AdminCommand.PrepareAsync"/> chạy tới được (dòng lệnh không phải của create-admin) và có
    /// thông điệp riêng; còn thiếu/rỗng --username qua create-admin vẫn do bộ tách đối số từ chối (thông điệp khác). Mọi ca: mã 2, chưa đọc mật khẩu.
    /// </summary>
    [Theory]
    [InlineData(new string[0], true)]
    [InlineData(new[] { "--urls", "http://127.0.0.1:0" }, true)]
    [InlineData(new[] { Recompute, "--apply", "--yes" }, true)]
    [InlineData(new[] { Admin }, false)]
    [InlineData(new[] { Admin, "--username", "  " }, false)]
    public async Task PrepareAsync_UsernameGuard_ReachableAndDistinct(string[] args, bool guard)
    {
        await using var services = new ServiceCollection().BuildServiceProvider();
        using var output = new StringWriter();
        using var error = new StringWriter();
        var input = new StringReader("Mat-khau-kiem-thu-067");
        var (request, code) = await AdminCommand.PrepareAsync(services, args, _ => null, input, inputRedirected: true, output, error);
        Assert.Null(request);
        Assert.Equal(2, code);
        Assert.Equal("Mat-khau-kiem-thu-067", input.ReadLine()); // chưa đọc mật khẩu
        var text = error.ToString();
        if (guard)
        {
            Assert.StartsWith($"{AdminCommand.InternalGuardCode}: PrepareAsync chỉ dùng cho dòng lệnh create-admin", text);
            Assert.DoesNotContain("Thiếu --username.", text);
        }
        else
        {
            Assert.DoesNotContain(AdminCommand.InternalGuardCode, text);
            Assert.True(text.StartsWith("Thiếu --username.", StringComparison.Ordinal) || text.StartsWith("Giá trị của --username trống.", StringComparison.Ordinal), text);
        }
    }
}
