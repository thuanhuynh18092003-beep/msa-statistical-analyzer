using MSA.Analyzer.Tests.DevFix067;
using MSA.Analyzer.Tests.Task032;
using MSA.Analyzer.Web.Hosting;

namespace MSA.Analyzer.Tests.DevFix073;

/// <summary>
/// DEV-FIX-073, che giá trị trong thông điệp "Không đọc được cấu hình…" của lệnh một lần:
/// BUG-074 — giá trị có từ hai dấu nháy đơn trở lên không còn lộ đoạn giữa (<c>'…'Lo-Secret-Part'…'</c>), với mọi nguồn (dòng lệnh, biến môi trường,
/// appsettings) và mọi số lượng dấu nháy;
/// QS-067-1 — ca bắt đột biến Q08 (giữ đoạn dạng khóa không đứng sau " at "), Q09 (thay chuỗi con giá trị ngắn), Q10 (bỏ dạng đường dẫn không có
/// <c>\</c> cuối), Q11 (bỏ biến <c>DOTNET_&lt;khóa host&gt;</c>).
/// </summary>
public sealed class DevFix073MaskTests
{
    private const string Cs = "--ConnectionStrings:AnalyzerDatabase";
    private const string Recompute = RecomputeStatusCommand.Name;
    private const string Admin = AdminCommand.Name;
    private const string X = "Data Source=C:\\du-lieu\\X.db";
    private const string Part = "Lo-Secret-Part";
    private const string Secret = "Secr3t-QC-073-xyz";
    private const string Unsupported = "Configuration value '…' is not supported.";
    private const string Convert = "Failed to convert configuration value '…' at 'Database:WriteGate:TimeoutSeconds' to type 'System.Int32'.";

    private static ParsedCommandLine Parse(params string[] args)
    {
        var parsed = CommandLineArguments.Parse(args);
        Assert.Null(parsed.Error);
        return parsed;
    }

    /// <summary>Giá trị thử: 2, 3, nhiều dấu nháy đơn; nháy kép; nháy lồng; nháy ở đầu/cuối; chứa chính đoạn neo của mẫu .NET.</summary>
    public static TheoryData<string> QuotedValues() => new()
    {
        $"ab'{Part}'cd",                       // 2 dấu nháy (ca của BUG-074)
        $"a'b'{Part}'c",                       // 3 dấu nháy (lẻ)
        $"'x'{Part}'y'z''",                    // nhiều dấu nháy, có cặp rỗng
        $"''{Part}''",                         // chỉ nháy quanh đoạn bí mật
        $"'{Part}",                            // nháy ở đầu
        $"{Part}'",                            // nháy ở cuối
        $"a\"{Part}\"b",                       // nháy kép
        $"a\"b'{Part}'c\"d",                   // nháy đơn lồng trong nháy kép
        $"'\"'{Part}'\"'",                     // nháy lồng nhiều lớp
        $"P@ss'{Part}'",                       // như ca create-admin của BUG-074
        $"x' is not supported '{Part}",        // chứa đoạn neo " is not supported"
        $"x' at 'Logging:File:Path' '{Part}",  // chứa đoạn " at '" và tên khóa được chấp nhận
        $"'System.Int32' '{Part}' 'Logging:File:Path'", // chứa tên kiểu và tên khóa trong nháy
    };

    /// <summary>
    /// BUG-074: thông điệp thật của bộ cấu hình log (<c>Configuration value '…' is not supported.</c>) — giá trị trên dòng lệnh, chỉ từ biến môi trường
    /// ngoài danh sách (ca 2 của QC), hay không biết trước (appsettings) → che trọn, không còn đoạn nào của giá trị.
    /// Mã <c>74df710</c>: <c>'…'Lo-Secret-Part'…'</c>.
    /// </summary>
    [Theory]
    [MemberData(nameof(QuotedValues))]
    public void Describe_UnsupportedValueWithQuotes_FullyMasked_AnySource(string value)
    {
        var exception = new InvalidOperationException($"Configuration value '{value}' is not supported.");
        var fromCommandLine = Parse(Recompute, "--Logging:LogLevel:Default", value, Cs, X);
        var fromEnvironment = Parse(Recompute, Cs, X);
        foreach (var (parsed, env) in new (ParsedCommandLine, Func<string, string?>)[]
                 { (fromCommandLine, _ => null), (fromEnvironment, n => n == "Logging__LogLevel__Default" ? value : null), (fromEnvironment, _ => null) })
        {
            var message = CommandHostFailure.Describe(parsed, exception, env);
            Assert.DoesNotContain(Part, message, StringComparison.OrdinalIgnoreCase);
            Assert.EndsWith($"(Chi tiết: InvalidOperationException: {Unsupported})", message);
        }
    }

    /// <summary>BUG-074: <c>create-admin</c> (ca 3 của QC) — cùng cách che, mật khẩu trong biến môi trường cũng không lộ.</summary>
    [Theory]
    [MemberData(nameof(QuotedValues))]
    public void Describe_CreateAdmin_ValueWithQuotes_FullyMasked(string value)
    {
        var parsed = Parse(Admin, "--username", "qc.x", "--Logging:LogLevel:Default", value, Cs, X);
        var message = CommandHostFailure.Describe(parsed, new InvalidOperationException($"Configuration value '{value}' is not supported."),
            n => n == AdminCommand.PasswordVariable ? Secret : null);
        Assert.StartsWith("Không đọc được cấu hình cho lệnh create-admin: ", message);
        Assert.DoesNotContain(Part, message, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith($"(Chi tiết: InvalidOperationException: {Unsupported})", message);
    }

    /// <summary>BUG-074: mẫu chuyển kiểu của .NET (<c>value '…' at '&lt;khóa&gt;' to type '…'</c>) — giá trị có nháy che trọn, khóa và kiểu giữ nguyên.</summary>
    [Theory]
    [MemberData(nameof(QuotedValues))]
    public void Mask_ConvertValueWithQuotes_FullyMasked_KeyAndTypeIntact(string value)
    {
        var text = $"Failed to convert configuration value '{value}' at 'Database:WriteGate:TimeoutSeconds' to type 'System.Int32'.";
        Assert.Equal(Convert, CommandHostFailure.Mask(text, []));
        Assert.Equal(Convert, CommandHostFailure.Mask(text, [value]));
    }

    /// <summary>
    /// BUG-074: thông điệp .NET khác hai mẫu trên (không neo được "value '") — đoạn bị che kéo dài tới dấu nháy cuối trước tên khóa được giữ kế tiếp,
    /// nên không đoạn nào của giá trị lộ; tên khóa đứng trước hay sau vẫn giữ nguyên.
    /// </summary>
    [Theory]
    [MemberData(nameof(QuotedValues))]
    public void Mask_OtherDotNetMessage_ValueWithQuotes_NoFragment(string value)
    {
        var after = CommandHostFailure.Mask($"Khóa 'Logging:File:Path' sai: '{value}'", []);
        Assert.DoesNotContain(Part, after, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith("Khóa 'Logging:File:Path' sai: '…", after);
        var unknown = CommandHostFailure.Mask($"Invalid level '{value}' for category 'Default'.", []);
        Assert.DoesNotContain(Part, unknown, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith("Invalid level '…'", unknown);
        // Giá trị đã biết (dòng lệnh/biến môi trường): che trọn kể cả khi tên khóa đứng sau.
        Assert.Equal("Value '…' for 'Logging:File:Path' is bad.",
            CommandHostFailure.Mask($"Value '{value}' for 'Logging:File:Path' is bad.", [value]));
    }

    /// <summary>BUG-074: ca đúng hai dấu nháy, giá trị không biết trước, tên khóa đứng sau → che đúng một đoạn, tên khóa giữ nguyên.</summary>
    [Fact]
    public void Mask_TwoQuotes_UnknownValue_KeyAfterIntact()
    {
        Assert.Equal("Value '…' for 'Logging:File:Path' is bad.",
            CommandHostFailure.Mask($"Value 'ab'{Part}'cd' for 'Logging:File:Path' is bad.", []));
    }

    /// <summary>
    /// BUG-074: giá trị đã biết ngắn (&lt; 4 ký tự) có dấu nháy, thông điệp không theo mẫu .NET → nhờ thay nguyên <c>'&lt;giá trị&gt;'</c> trước khi tách nháy,
    /// giá trị che trọn mà tên khóa đứng sau vẫn giữ (không che lan tới cuối câu).
    /// </summary>
    [Theory]
    [InlineData("a'b")]
    [InlineData("'")]
    [InlineData("''")]
    public void Mask_ShortKnownValueWithQuote_KeyAfterIntact(string value)
    {
        Assert.Equal("Bad '…' for 'Logging:File:Path' x.", CommandHostFailure.Mask($"Bad '{value}' for 'Logging:File:Path' x.", [value]));
    }

    /// <summary>BUG-074 (ca biên): giá trị rỗng, chỉ có nháy, chỉ khoảng trắng → <c>'…'</c>; câu không có nháy giữ nguyên.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("'")]
    [InlineData("''")]
    [InlineData("'''")]
    [InlineData("   ")]
    public void Mask_EmptyOrQuoteOnlyValue_Masked(string value)
    {
        Assert.Equal(Unsupported, CommandHostFailure.Mask($"Configuration value '{value}' is not supported.", []));
        Assert.Equal(Convert, CommandHostFailure.Mask($"Failed to convert configuration value '{value}' at 'Database:WriteGate:TimeoutSeconds' to type 'System.Int32'.", []));
        Assert.Equal("Không có nháy nào.", CommandHostFailure.Mask("Không có nháy nào.", [value]));
    }

    // ---------- QS-067-1 ----------

    /// <summary>QS-067-1 (đột biến Q08): đoạn trong nháy có dạng đường dẫn khóa nhưng không đứng sau " at " và không phải khóa được chấp nhận → che.</summary>
    [Fact]
    public void Mask_KeyShapedValue_NotAfterAt_Masked()
    {
        Assert.Equal("Invalid '…' here.", CommandHostFailure.Mask("Invalid 'Abc:Def' here.", []));
        Assert.Equal("Khóa 'Logging:File:Path' sai: '…'", CommandHostFailure.Mask("Khóa 'Logging:File:Path' sai: 'Ten:Khoa:La'", []));
        // Đứng sau " at " thì giữ (đường dẫn khóa của bộ chuyển kiểu).
        Assert.Equal("Bad at 'Abc:Def'.", CommandHostFailure.Mask("Bad at 'Abc:Def'.", []));
    }

    /// <summary>
    /// QS-067-1 (đột biến Q09): giá trị đã biết ngắn hơn 4 ký tự (ví dụ "is", "10") được che khi đứng trọn trong nháy, nhưng KHÔNG thay chuỗi con ở phần
    /// ngoài nháy (câu .NET và số trong câu giữ nguyên).
    /// </summary>
    [Theory]
    [InlineData("is")]
    [InlineData("10")]
    [InlineData("a")]
    public void Describe_ShortKnownValue_QuotedMasked_SentenceIntact(string value)
    {
        var parsed = Parse(Recompute, "--Logging:LogLevel:Default", value, Cs, X);
        var message = CommandHostFailure.Describe(parsed, new InvalidOperationException($"Configuration value '{value}' is not supported (10 a is)."), _ => null);
        Assert.EndsWith("(Chi tiết: InvalidOperationException: Configuration value '…' is not supported (10 a is).)", message);
    }

    /// <summary>
    /// QS-067-1 (đột biến Q10): đường dẫn trên dòng lệnh có dấu <c>/</c> cuối mà .NET in ở dạng đã chuẩn hóa KHÔNG có <c>\</c> cuối, ngoài nháy → che
    /// (chỉ khớp được dạng <see cref="Path.TrimEndingDirectorySeparator(string)"/>).
    /// </summary>
    [Fact]
    public void Describe_NormalizedPathWithoutTrailingSeparator_Masked()
    {
        var parsed = Parse(Recompute, "--contentRoot", $"C:/khong-ton-tai-073/{Secret}/", Cs, X);
        var message = CommandHostFailure.Describe(parsed, new InvalidOperationException($"Root C:\\khong-ton-tai-073\\{Secret} is invalid."), _ => null);
        Assert.DoesNotContain(Secret, message, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith("(Chi tiết: InvalidOperationException: Root … is invalid.)", message);
    }

    /// <summary>QS-067-1 (đột biến Q11): giá trị khóa host từ biến môi trường <c>DOTNET_&lt;KHÓA&gt;</c> (không có trên dòng lệnh), ngoài nháy → che.</summary>
    [Theory]
    [InlineData("DOTNET_APPLICATIONNAME")]
    [InlineData("DOTNET_CONTENTROOT")]
    [InlineData("DOTNET_URLS")]
    public void Describe_HostKeyValueFromDotnetVariable_Masked(string variable)
    {
        var parsed = Parse(Recompute, Cs, X);
        var message = CommandHostFailure.Describe(parsed, new InvalidOperationException($"Host setting {Secret} failed."),
            n => string.Equals(n, variable, StringComparison.OrdinalIgnoreCase) ? Secret : null);
        Assert.DoesNotContain(Secret, message, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith("(Chi tiết: InvalidOperationException: Host setting … failed.)", message);
    }

    // ---------- BUG-074 trên bản build thật ----------

    /// <summary>
    /// BUG-074, ba ca của QC trên tiến trình thật (Production): dòng lệnh, biến môi trường, <c>create-admin</c> → mã 2, một dòng, chi tiết đúng
    /// <c>Configuration value '…' is not supported.</c>, chuỗi <c>Lo-Secret-Part</c> không xuất hiện ở stdout/stderr, không tạo tệp.
    /// </summary>
    [Fact]
    public async Task Process_ValueWithQuotes_ThreeSources_NotPrinted()
    {
        using var temp = new Task032Support.TempDir();
        var cases = new (string Name, Dictionary<string, string> Env, Func<string, string[]> Args, string Command)[]
        {
            ("1 dòng lệnh", new(), x => [Recompute, "--Logging:LogLevel:Default", $"ab'{Part}'cd", Cs, $"Data Source={x}"], Recompute),
            ("2 biến môi trường", new() { ["Logging__LogLevel__Default"] = $"ab'{Part}'cd" }, x => [Recompute, Cs, $"Data Source={x}"], Recompute),
            ("3 create-admin", new() { [AdminCommand.PasswordVariable] = "Mat-Khau-Kiem-Thu-073!" },
                x => [Admin, "--username", "qc.x", "--Logging:LogLevel:Default", $"P@ss'{Part}'", Cs, $"Data Source={x}"], Admin),
            ("S57 nháy giữa câu", new(), x => [Recompute, "--Logging:LogLevel:Default", $"{Part} co 'nhay'", Cs, $"Data Source={x}"], Recompute),
        };
        for (var i = 0; i < cases.Length; i++)
        {
            var (name, env, build, command) = cases[i];
            var directory = Directory.CreateDirectory(temp.Combine("C" + i)).FullName;
            env["ASPNETCORE_ENVIRONMENT"] = "Production";
            var result = await DevFix067Support.RunAsync(directory, env, build(Path.Combine(directory, "X.db")));
            var detail = $"{name}: exit={result.Exit}\n{result.Output}\n{result.Error}";
            Assert.True(result.Exit == 2, detail);
            var line = Assert.Single(result.Error.TrimEnd().Split('\n')).TrimEnd();
            Assert.True(line.StartsWith($"Không đọc được cấu hình cho lệnh {command}: ", StringComparison.Ordinal), detail);
            Assert.True(line.EndsWith($"(Chi tiết: InvalidOperationException: {Unsupported})", StringComparison.Ordinal), detail);
            Assert.DoesNotContain(Part, result.Output + result.Error, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Mat-Khau-Kiem-Thu-073!", result.Output + result.Error, StringComparison.Ordinal);
            Assert.DoesNotContain("   at ", result.Error);
            Assert.Empty(Directory.GetFileSystemEntries(directory));
        }
    }
}
