using Microsoft.Extensions.Configuration;
using MSA.Analyzer.Infrastructure.Qr;
using MSA.Analyzer.Tests.Http;

namespace MSA.Analyzer.Tests.Task044;

/// <summary>
/// TASK-044 (ADR-007 §19, §25; SPEC-QR-PRINT v1.1 §3.4): khóa <c>Qr:*</c> của phần phê duyệt. <c>Qr:Enabled</c> mặc định false; bật thì
/// <c>Qr:PublicBaseUrl</c> bắt buộc, https, chỉ tên máy chủ, có trong AllowedHosts. Lỗi cấu hình dừng khởi động, nêu tên khóa, không lặp giá trị.
/// </summary>
public sealed class QrOptionsTests
{
    private static IConfiguration Config(params (string Key, string? Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build();

    private const string Hosts = "localhost;127.0.0.1;msa.nhamay.local;*.xuong.local;cong.local;cong.local:8443;chi-cong.local:8443;*.xuong.local:8443;IN2.xuong.local:8443; cach.local";

    [Fact]
    public void Defaults_DisabledWithReasonLengths()
    {
        var options = QrOptions.FromConfiguration(Config());
        Assert.False(options.Enabled);
        Assert.Equal("", options.PublicBaseUrl);
        Assert.Equal((10, 20), (options.ReasonMinLength, options.ConditionalReasonMinLength));
        // Tắt thì không cần (và không kiểm) PublicBaseUrl.
        Assert.False(QrOptions.FromConfiguration(Config(("Qr:Enabled", "false"), ("Qr:PublicBaseUrl", "http://x y"))).Enabled);
    }

    [Theory]
    [InlineData("https://msa.nhamay.local", "https://msa.nhamay.local")]
    [InlineData("https://msa.nhamay.local/", "https://msa.nhamay.local")]
    [InlineData("  https://MSA.nhamay.local  ", "https://MSA.nhamay.local")]
    [InlineData("https://in.xuong.local", "https://in.xuong.local")]
    [InlineData("https://cong.local:8443", "https://cong.local:8443")]
    [InlineData("https://in2.XUONG.local:8443", "https://in2.XUONG.local:8443")] // tên không cổng khớp mẫu *.miền, thêm đúng mục tên:cổng
    [InlineData("https://msa.nhamay.local:443", "https://msa.nhamay.local:443")]
    public void Enabled_ValidBaseUrl_IsAccepted(string configured, string expected)
    {
        var options = QrOptions.FromConfiguration(Config(("Qr:Enabled", "true"), ("Qr:PublicBaseUrl", configured), ("AllowedHosts", Hosts)));
        Assert.True(options.Enabled);
        Assert.Equal(expected, options.PublicBaseUrl);
        Assert.Equal(expected + "/q/ABC", options.LookupUrl("ABC"));
    }

    [Theory]
    [InlineData(null, "bắt buộc")]
    [InlineData("", "bắt buộc")]
    [InlineData("   ", "bắt buộc")]
    [InlineData("http://msa.nhamay.local", "https://")]
    [InlineData("ftp://msa.nhamay.local", "https://")]
    [InlineData("msa.nhamay.local", "https://")]
    [InlineData("https://msa.nhamay.local/msa", "đường dẫn con")]
    [InlineData("https://msa.nhamay.local//", "đường dẫn con")]
    [InlineData("https://msa.nhamay.local/?a=1", "đường dẫn con")]
    [InlineData("https://msa.nhamay.local?a=1", "đường dẫn con")]
    [InlineData("https://msa.nhamay.local#x", "đường dẫn con")]
    [InlineData("https://nguoi:matkhau@msa.nhamay.local", "đường dẫn con")]
    [InlineData("https://msa nhamay.local", "ASCII")]
    [InlineData("https://máy.nhamay.local", "ASCII")]
    [InlineData("https://khac.local", "AllowedHosts")]
    [InlineData("https://xuong.local", "AllowedHosts")]
    [InlineData("https://msa.nhamay.local:8443", "cổng khác 443")]
    [InlineData("https://cong.local:9443", "cổng khác 443")]
    // BUG-081: chỉ có mục tên:cổng (bộ lọc Host sẽ trả 400), hoặc dấu xác nhận chỉ là mẫu *.miền:cổng → dừng khởi động.
    [InlineData("https://chi-cong.local:8443", "đủ hai mục trong AllowedHosts: (1) tên máy chủ không kèm cổng")]
    [InlineData("https://chi-cong.local:8443", "(2) đúng mục tên:cổng")]
    [InlineData("https://chi-cong.local", "viết không kèm cổng")]
    [InlineData("https://in.xuong.local:8443", "(2) đúng mục tên:cổng")]
    [InlineData("https://cach.local", "AllowedHosts")] // " cach.local": bộ lọc Host không cắt khoảng trắng nên không khớp
    public void Enabled_InvalidBaseUrl_StopsStartup_NamingKeyWithoutValue(string? configured, string rule)
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            QrOptions.FromConfiguration(Config(("Qr:Enabled", "true"), ("Qr:PublicBaseUrl", configured), ("AllowedHosts", Hosts))));
        Assert.Contains("Qr:PublicBaseUrl", error.Message, StringComparison.Ordinal);
        Assert.Contains(rule, error.Message, StringComparison.Ordinal);
        if (!string.IsNullOrWhiteSpace(configured)) Assert.DoesNotContain(configured.Trim(), error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Enabled_WildcardAllowedHostsOnly_IsRejected_AndTooLongUrl()
    {
        var star = Assert.Throws<InvalidOperationException>(() =>
            QrOptions.FromConfiguration(Config(("Qr:Enabled", "true"), ("Qr:PublicBaseUrl", "https://msa.nhamay.local"), ("AllowedHosts", "*"))));
        Assert.Contains("'*' không tính", star.Message, StringComparison.Ordinal);
        // URL tra cứu = base + "/q/" + 26 ký tự ≤ 200 (Labels.QrPayload).
        var host = new string('a', 60) + "." + new string('b', 60) + "." + new string('c', 50) + ".local";
        var tooLong = Assert.Throws<InvalidOperationException>(() =>
            QrOptions.FromConfiguration(Config(("Qr:Enabled", "true"), ("Qr:PublicBaseUrl", "https://" + host), ("AllowedHosts", host))));
        Assert.Contains("quá dài", tooLong.Message, StringComparison.Ordinal);
        var fits = "https://" + new string('m', 200 - "https://".Length - 3 - 26 - ".local".Length) + ".local";
        Assert.Equal(200, QrOptions.LookupLengthFor(fits));
        Assert.True(QrOptions.FromConfiguration(Config(("Qr:Enabled", "true"), ("Qr:PublicBaseUrl", fits), ("AllowedHosts", new Uri(fits).Host))).Enabled);
    }

    [Theory]
    [InlineData("Qr:Enabled", "có", "Qr:Enabled")]
    [InlineData("Qr:Enabled", "1", "Qr:Enabled")]
    [InlineData("Qr:Approval:ReasonMinLength", "0", "Qr:Approval:ReasonMinLength")]
    [InlineData("Qr:Approval:ReasonMinLength", "501", "Qr:Approval:ReasonMinLength")]
    [InlineData("Qr:Approval:ReasonMinLength", "-5", "Qr:Approval:ReasonMinLength")]
    [InlineData("Qr:Approval:ConditionalReasonMinLength", "mười", "Qr:Approval:ConditionalReasonMinLength")]
    [InlineData("Qr:Approval:ConditionalReasonMinLenght", "20", "Qr:Approval:ConditionalReasonMinLenght")]
    [InlineData("Qr:PublicBaseUrI", "https://msa.nhamay.local", "Qr:PublicBaseUrI")]
    [InlineData("Qr:Enable", "true", "Qr:Enable")]
    public void InvalidOrUnknownKey_StopsStartup(string key, string value, string named)
    {
        var error = Assert.Throws<InvalidOperationException>(() => QrOptions.FromConfiguration(Config((key, value))));
        Assert.Contains($"'{named}'", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ReasonLengths_AreConfigurable_AndCriteriaSubsectionsAreNotRejectedHere()
    {
        var options = QrOptions.FromConfiguration(Config(("Qr:Approval:ReasonMinLength", "15"), ("Qr:Approval:ConditionalReasonMinLength", "500"),
            ("Qr:Criteria:Grr:AllowConditional", "false")));
        Assert.Equal((15, 500), (options.ReasonMinLength, options.ConditionalReasonMinLength));
    }

    /// <summary>Ứng dụng chạy thật: bật QR mà thiếu hoặc sai <c>Qr:PublicBaseUrl</c> → không khởi động; thông điệp có tên khóa, không có giá trị.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("https://bi-mat-khong-co.example")]
    public async Task WebApp_EnabledWithoutValidBaseUrl_DoesNotStart(string? baseUrl)
    {
        string[] args = baseUrl is null ? ["--Qr:Enabled", "true"] : ["--Qr:Enabled", "true", "--Qr:PublicBaseUrl", baseUrl];
        var error = await Assert.ThrowsAnyAsync<Exception>(async () => { await using var app = await WebAppProcess.StartAsync(args); });
        Assert.Contains("Qr:PublicBaseUrl", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Now listening", error.Message, StringComparison.Ordinal);
        if (baseUrl is not null) Assert.DoesNotContain("bi-mat-khong-co", error.Message, StringComparison.Ordinal);
    }
}
