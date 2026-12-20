using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using MSA.Analyzer.Web.Hosting;

namespace MSA.Analyzer.Tests.Task032;

/// <summary>TASK-032: đọc và kiểm cấu hình triển khai (ADR-004 §4.3–4.5), mặc định theo PO-T5 và ADR.</summary>
public sealed class DeploymentSettingsTests
{
    private static DeploymentSettings Read(params (string Key, string? Value)[] values) => DeploymentSettings.Read(
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build(),
        @"C:\app\current");

    [Fact]
    public void Defaults_FollowAdr004()
    {
        var s = Read();
        Assert.Null(s.KeysPath);
        Assert.True(s.ProtectKeysWithDpapi);
        Assert.Equal(TimeSpan.FromDays(1), s.HstsMaxAge);
        Assert.Equal(CookieSecurePolicy.SameAsRequest, s.CookieSecurePolicy);
        Assert.Null(s.LogFilePath);
        Assert.Null(s.LogDirectory);
        Assert.Equal(50L * 1024 * 1024, s.LogFileSizeLimitBytes);
        Assert.Equal(TimeSpan.FromDays(90), s.LogRetention);
        Assert.Equal("MSA.Analyzer", DeploymentSettings.ApplicationName);
    }

    [Fact]
    public void Values_AreParsed_AndRelativePathsResolveAgainstContentRoot()
    {
        var s = Read(("DataProtection:KeysPath", @"D:\MSAData\keys"), ("DataProtection:ProtectKeysWithDpapi", "false"),
            ("Hsts:MaxAgeDays", "365"), ("Cookies:SecurePolicy", "always"), ("Logging:File:Path", @"logs\msa-.log"),
            ("Logging:File:FileSizeLimitBytes", "1048576"), ("Logging:File:RetainedDays", "30"));
        Assert.Equal(@"D:\MSAData\keys", s.KeysPath);
        Assert.False(s.ProtectKeysWithDpapi);
        Assert.Equal(TimeSpan.FromDays(365), s.HstsMaxAge);
        Assert.Equal(CookieSecurePolicy.Always, s.CookieSecurePolicy);
        Assert.Equal(@"C:\app\current\logs\msa-.log", s.LogFilePath);
        Assert.Equal(@"C:\app\current\logs", s.LogDirectory);
        Assert.Equal(1048576, s.LogFileSizeLimitBytes);
        Assert.Equal(TimeSpan.FromDays(30), s.LogRetention);
        Assert.Equal(CookieSecurePolicy.SameAsRequest, Read(("Cookies:SecurePolicy", " SameAsRequest ")).CookieSecurePolicy);
        Assert.Null(Read(("DataProtection:KeysPath", "  ")).KeysPath);
    }

    [Theory]
    [InlineData("Hsts:MaxAgeDays", "0", "phải là số nguyên dương")]
    [InlineData("Hsts:MaxAgeDays", "1.5", "phải là số nguyên dương")]
    [InlineData("Logging:File:FileSizeLimitBytes", "-1", "phải là số nguyên dương")]
    [InlineData("Logging:File:RetainedDays", "abc", "phải là số nguyên dương")]
    [InlineData("Cookies:SecurePolicy", "None", "phải là SameAsRequest hoặc Always")]
    [InlineData("DataProtection:ProtectKeysWithDpapi", "1", "phải là true hoặc false")]
    public void InvalidValues_Throw_NamingTheKey(string key, string value, string rule)
    {
        var error = Assert.Throws<InvalidOperationException>(() => Read((key, value)));
        Assert.Equal($"Cấu hình '{key}' = '{value}' không hợp lệ: {rule}.", error.Message);
    }
}
