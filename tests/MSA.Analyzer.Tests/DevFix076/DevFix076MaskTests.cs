using MSA.Analyzer.Web.Hosting;

namespace MSA.Analyzer.Tests.DevFix076;

/// <summary>
/// DEV-FIX-076, BUG-077 (ADR-004 §4.7 mục 8(a)) và QS-073-1: bộ che của lệnh một lần.
/// <para>BUG-077: đoạn trong nháy "được giữ" (tên kiểu <c>System.*</c>, đường dẫn khóa sau " at ") trước đây chỉ bị che khi <b>trùng hệt</b> giá trị đã biết,
/// nên khi mật khẩu là <b>một phần</b> của đoạn đó (mật khẩu chỉ gồm chữ, số, <c>_</c>, <c>.</c> khớp mẫu khóa/kiểu) thì mật khẩu bị in. Các ca K01…U06
/// lấy từ harness QC (<c>qc-dev-fix-073\harness</c>, BUG-077.md). Bản cũ FAIL mọi ca có chữ "K"/"U" dưới đây.</para>
/// <para>QS-073-1: đoạn dạng khóa/kiểu dính liền phần khác của giá trị (<c>'System.X'&lt;đoạn&gt;'y'</c>) làm lộ <c>&lt;đoạn&gt;</c> (harness R193, R194, R196,
/// B138); nay đoạn khóa/kiểu chỉ được giữ khi đứng riêng.</para>
/// </summary>
public sealed class DevFix076MaskTests
{
    private const string Recompute = RecomputeStatusCommand.Name;
    private const string Cs = "--ConnectionStrings:AnalyzerDatabase";
    private const string Unexpected = "Không tính lại được trạng thái Study";

    private static ParsedCommandLine Parse(params string[] args)
    {
        var parsed = CommandLineArguments.Parse([Recompute, .. args]);
        Assert.Null(parsed.Error);
        return parsed;
    }

    private static Func<string, string?> Env(string name, string value) => n => n == name ? value : null;

    private static string Describe(ParsedCommandLine parsed, string message, Func<string, string?>? environment = null) =>
        CommandHostFailure.Describe(parsed, new InvalidOperationException(message), environment ?? (_ => null));

    private static string DescribeUnexpected(string message, ParsedCommandLine? parsed = null, params string?[] extra) =>
        CommandHostFailure.DescribeUnexpected(Unexpected, new InvalidOperationException(message), parsed ?? Parse(), _ => null, extra);

    /// <summary>K01/K02 (đường <c>Describe</c>, mã 2): mật khẩu trong chuỗi kết nối trên dòng lệnh là một phần của đoạn <c>System.*</c> / khóa sau " at ".</summary>
    [Theory]
    [InlineData("type 'System.QcPw2026abc' failed")]                 // K01
    [InlineData("failed at 'QcPw2026abc:Sub' end")]                  // K02
    [InlineData("type 'System.qcpw2026ABC' failed")]                 // khác hoa thường
    [InlineData("failed at 'Logging:QcPw2026abc' end")]              // mật khẩu ở giữa đường dẫn khóa
    public void Describe_ConnectionPasswordInsideKeptSpan_IsMasked(string message)
    {
        var text = Describe(Parse(Cs, "Data Source=x.db;Password=QcPw2026abc"), message);
        Assert.DoesNotContain("QcPw2026abc", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("'…'", text);
        Assert.StartsWith("Không đọc được cấu hình cho lệnh recompute-study-status: ", text);
    }

    /// <summary>K01a/K02a: <c>MSA_ADMIN_PASSWORD</c> (biến môi trường) là một phần của đoạn được giữ.</summary>
    [Theory]
    [InlineData("type 'System.QcAdm2026xyz' failed")]                // K01a
    [InlineData("failed at 'QcAdm2026xyz:Sub' end")]                 // K02a
    public void Describe_AdminPasswordVariableInsideKeptSpan_IsMasked(string message)
    {
        var text = Describe(Parse(), message, Env(AdminCommand.PasswordVariable, "QcAdm2026xyz"));
        Assert.DoesNotContain("QcAdm2026xyz", text, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Mật khẩu chuỗi kết nối chỉ ở biến môi trường <c>ConnectionStrings__AnalyzerDatabase</c>.</summary>
    [Fact]
    public void Describe_ConnectionPasswordFromEnvironmentInsideKeptSpan_IsMasked()
    {
        var text = Describe(Parse(), "type 'System.EnvPw2026q' failed", Env("ConnectionStrings__AnalyzerDatabase", "Data Source=x.db;Password=EnvPw2026q"));
        Assert.DoesNotContain("EnvPw2026q", text, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Mục 8(a): giá trị của tham số có tên chứa <c>key</c> (ở đây <c>DataProtection:KeysPath</c>) là bí mật — không giữ đoạn chứa nó.
    /// Giá trị dòng lệnh không bí mật (mức log) trùng một phần đoạn kiểu thì đoạn kiểu vẫn được giữ (mục 8(b) không bắt buộc che).
    /// </summary>
    [Fact]
    public void Describe_SecretNamedKeyValue_IsMasked_NonSecretValueKeepsTypeName()
    {
        var secret = Describe(Parse("--DataProtection:KeysPath", "KeyVal2026z"), "type 'System.KeyVal2026z' failed");
        Assert.DoesNotContain("KeyVal2026z", secret, StringComparison.OrdinalIgnoreCase);
        var plain = Describe(Parse("--Logging:LogLevel:Default", "Int32"), "Failed to convert to type 'System.Int32'.");
        Assert.Contains("type 'System.Int32'.", plain);
    }

    /// <summary>U05b/U06/U05d (đường <c>DescribeUnexpected</c>, mã 1): mật khẩu Quản trị đã đọc và chuỗi kết nối thật (extraSecrets).</summary>
    [Theory]
    [InlineData("failed at 'QcAdminPass2026:Sub' end", "QcAdminPass2026")]           // U05b
    [InlineData("type 'System.QcAdminPass2026' failed", "QcAdminPass2026")]          // U06
    [InlineData("type 'System.qcadminpass2026x' failed", "QcAdminPass2026")]         // khác hoa thường, dính thêm ký tự
    [InlineData("type 'System.CsPwSecr3t073x' failed", "Data Source=x.db;Password=CsPwSecr3t073")] // U05d
    public void DescribeUnexpected_ExtraSecretInsideKeptSpan_IsMasked(string message, string extra)
    {
        var text = DescribeUnexpected(message, null, extra);
        foreach (var probe in new[] { "QcAdminPass2026", "CsPwSecr3t073" }) Assert.DoesNotContain(probe, text, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith($"{Unexpected} (Chi tiết: InvalidOperationException: ", text);
    }

    /// <summary>Đối chứng (DEV-FIX-067/073): đoạn khóa/kiểu không chứa bí mật vẫn giữ nguyên; trùng hệt bí mật vẫn che (K03, U05c).</summary>
    [Fact]
    public void KeptSpans_WithoutSecret_AreUnchanged_ExactSecretStillMasked()
    {
        const string convert = "Failed to convert configuration value at 'Database:WriteGate:TimeoutSeconds' to type 'System.Int32'.";
        Assert.Contains(convert, DescribeUnexpected(convert, null, "QcAdminPass2026", "Data Source=x.db;Password=CsPwSecr3t073"));
        Assert.Contains(convert, Describe(Parse(Cs, "Data Source=x.db;Password=QcPw2026abc"), convert, Env(AdminCommand.PasswordVariable, "QcAdm2026xyz")));
        Assert.Equal(convert, CommandHostFailure.Mask(convert, ["QcAdminPass2026"], ["QcAdminPass2026"]));
        var exact = DescribeUnexpected("failed at 'QcAdminPass2026' end", null, "QcAdminPass2026");
        Assert.DoesNotContain("QcAdminPass2026", exact);
        Assert.Contains("at '…' end", exact);
        // Danh sách 'strict' rỗng (API cũ): hành vi không đổi với ca đã có (DevFix067CommandLineTests).
        Assert.Equal("Khóa 'Logging:File:Path' sai: '…'", CommandHostFailure.Mask("Khóa 'Logging:File:Path' sai: 'abc'", []));
    }

    /// <summary>
    /// QS-073-1 (R193, R194, R196, B138): đoạn dạng khóa/kiểu dính liền phần còn lại của một giá trị không biết trước (appsettings) không được giữ,
    /// nên phần giữa không lộ; đoạn khóa đứng riêng sau đó vẫn giữ.
    /// </summary>
    [Theory]
    [InlineData("Invalid value 'Logging:File:Path'Lo-Secret-Part'y' for 'Logging:File:Path'.", true)]   // R193
    [InlineData("Invalid value 'System.X'Lo-Secret-Part'y' for 'Logging:File:Path'.", true)]            // R194, B138
    [InlineData("Invalid value 'Database:WriteGate:Enabled'Lo-Secret-Part' for 'Logging:File:Path'.", false)] // R196 (khóa được chấp nhận)
    [InlineData("Invalid value 'xLo-Secret-Part'System.X' for 'Logging:File:Path'.", false)]             // đoạn kiểu dính liền phía trước
    [InlineData("Invalid value 'System.X'.Lo-Secret-Part' for 'Logging:File:Path'.", false)]             // dấu chấm rồi tới chữ
    public void KeyLikeSpanGluedToValue_IsMasked(string message, bool evenQuotes)
    {
        foreach (var text in new[] { Describe(Parse(), message), DescribeUnexpected(message) })
        {
            Assert.DoesNotContain("Lo-Secret-Part", text);
            // Số nháy lẻ: đoạn che kéo tới cuối (che chặt hơn, mục 8(b)/11 cho phép); số nháy chẵn: đoạn khóa đứng riêng phía sau vẫn giữ.
            if (evenQuotes) Assert.Contains("for 'Logging:File:Path'.", text);
            else Assert.Contains("'…'", text);
        }
    }

    /// <summary>QS-073-1 đối chứng: đoạn khóa/kiểu đứng riêng ở các vị trí .NET hay dùng vẫn giữ nguyên.</summary>
    [Theory]
    [InlineData("to type 'System.Int32'.")]
    [InlineData("to type 'System.Int32', at 'Logging:File:Path'")]
    [InlineData("('System.Boolean') at 'Database:WriteGate:Enabled';")]
    [InlineData("type \"'System.Int32'\" bad: 'System.Int32'! next")]
    public void StandaloneKeyLikeSpans_AreKept(string message) =>
        Assert.Equal(message, CommandHostFailure.Mask(message, []));
}
