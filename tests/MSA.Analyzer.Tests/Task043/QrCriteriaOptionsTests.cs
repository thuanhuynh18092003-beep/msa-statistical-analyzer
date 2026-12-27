using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MSA.Analyzer.Core.Qr;
using MSA.Analyzer.Infrastructure.DependencyInjection;
using MSA.Analyzer.Tests.Http;

namespace MSA.Analyzer.Tests.Task043;

/// <summary>
/// TASK-043 AC-QR-05: mặc định <c>Qr:Criteria:*</c> đúng QR-PASS-CRITERIA v1.1 §3.3/§4.4 (PO-QR-01..10); cấu hình sai → lỗi khởi động nêu
/// tên khóa, không in giá trị; khóa lạ bị từ chối; <c>Arr:Enabled=true</c> bị từ chối khi triển khai (PO-QR-04).
/// </summary>
public sealed class QrCriteriaOptionsTests
{
    private static QrCriteriaOptions Parse(params (string Key, string? Value)[] entries) =>
        QrCriteriaOptions.FromConfiguration(entries.Select(e => new KeyValuePair<string, string?>(e.Key, e.Value)));

    private static IConfiguration Config(params (string Key, string? Value)[] entries) => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:AnalyzerDatabase"] = "Data Source=:memory:" }
            .Concat(entries.Select(e => new KeyValuePair<string, string?>(e.Key, e.Value)))).Build();

    [Fact]
    public void Defaults_MatchCriteriaSpecification()
    {
        var o = QrCriteriaOptions.Default;
        Assert.False(o.Grr.AllowConditional);           // PO-QR-01
        Assert.True(o.Grr.ToleranceGate);               // PO-QR-02
        Assert.False(o.Grr.RequireTolerance);           // PO-QR-03
        Assert.Equal((10, 2, 2), (o.Grr.MinParts, o.Grr.MinOperators, o.Grr.MinTrials)); // PO-QR-10
        Assert.Equal(["crossed-random-effects-1.1"], o.Grr.AllowedAlgorithmVersions);
        Assert.False(o.Arr.Enabled);                    // PO-QR-04
        Assert.False(o.Arr.AllowConditional);
        Assert.Equal((10, 2, 2), (o.Arr.MinParts, o.Arr.MinTrials, o.Arr.MinAppraisers)); // PO-QR-05
        Assert.Equal(0.75, o.Arr.KappaMin);             // PO-QR-06
        Assert.True(o.Arr.RequireFleiss);
        Assert.False(o.Arr.UseCiLowerBound);            // PO-QR-07
        Assert.Equal(["attribute-agreement-1.1"], o.Arr.AllowedAlgorithmVersions);
        Assert.True(o.RequireExecutor);                 // [SPEC] §3.8
        Assert.Empty(o.Validate());
        Assert.Empty(o.ValidateDeployment());
        Assert.Equal("Qr:Criteria", QrCriteriaOptions.SectionName);
        Assert.Equal("QR-PASS-CRITERIA v1.1", QrCriteriaFingerprint.CriteriaVersion);
    }

    [Fact]
    public void NoKeys_OrBlankValues_GiveDefaults()
    {
        var fingerprint = QrCriteriaFingerprint.Compute(QrCriteriaOptions.Default);
        Assert.Equal(fingerprint, QrCriteriaFingerprint.Compute(Parse()));
        Assert.Equal(fingerprint, QrCriteriaFingerprint.Compute(Parse(("Grr", null), ("Arr", null), ("Grr:MinParts", ""), ("Arr:KappaMin", "  "),
            ("RequireExecutor", ""))));
        Assert.True(Parse(("RequireExecutor", " ")).RequireExecutor);
    }

    [Fact]
    public void EveryKey_IsRead_CaseInsensitive_Invariant()
    {
        var o = Parse(("grr:allowconditional", "TRUE"), ("Grr:ToleranceGate", "false"), ("GRR:REQUIRETOLERANCE", "True"), ("Grr:MinParts", "12"),
            ("Grr:MinOperators", "3"), ("Grr:MinTrials", "3"), ("Arr:AllowConditional", "true"), ("Arr:MinParts", "50"),
            ("Arr:MinTrials", "3"), ("Arr:MinAppraisers", "3"), ("Arr:KappaMin", "0.8"), ("Arr:RequireFleiss", "false"),
            ("Arr:Enabled", "false"), ("Arr:UseCiLowerBound", "false"), ("RequireExecutor", "false"),
            ("Grr:AllowedAlgorithmVersions:0", "crossed-random-effects-1.1"), ("arr:allowedalgorithmversions:0", "attribute-agreement-1.1"));
        Assert.True(o.Grr.AllowConditional);
        Assert.False(o.Grr.ToleranceGate);
        Assert.True(o.Grr.RequireTolerance);
        Assert.Equal((12, 3, 3), (o.Grr.MinParts, o.Grr.MinOperators, o.Grr.MinTrials));
        Assert.True(o.Arr.AllowConditional);
        Assert.Equal((50, 3, 3), (o.Arr.MinParts, o.Arr.MinTrials, o.Arr.MinAppraisers));
        Assert.Equal(0.8, o.Arr.KappaMin);
        Assert.False(o.Arr.RequireFleiss);
        Assert.False(o.RequireExecutor);
        Assert.Equal(["crossed-random-effects-1.1"], o.Grr.AllowedAlgorithmVersions);
        Assert.Equal(["attribute-agreement-1.1"], o.Arr.AllowedAlgorithmVersions);
    }

    [Theory]
    [InlineData("Grr:AllowConditional", "co")]
    [InlineData("Grr:ToleranceGate", "1")]
    [InlineData("Grr:RequireTolerance", "yes")]
    [InlineData("Grr:MinParts", "7777")]
    [InlineData("Grr:MinParts", "1")]
    [InlineData("Grr:MinParts", "abc")]
    [InlineData("Grr:MinParts", "10.5")]
    [InlineData("Grr:MinOperators", "7777")]
    [InlineData("Grr:MinOperators", "1")]
    [InlineData("Grr:MinTrials", "7777")]
    [InlineData("Grr:MinTrials", "-7777")]
    [InlineData("Arr:Enabled", "true")]
    [InlineData("Arr:Enabled", "bat")]
    [InlineData("Arr:AllowConditional", "x")]
    [InlineData("Arr:MinParts", "1")]
    [InlineData("Arr:MinTrials", "1")]
    [InlineData("Arr:MinAppraisers", "-7777")]
    [InlineData("Arr:KappaMin", "1")]
    [InlineData("Arr:KappaMin", "-0.25")]
    [InlineData("Arr:KappaMin", "0,75")]
    [InlineData("Arr:KappaMin", "NaN")]
    [InlineData("Arr:KappaMin", "Infinity")]
    [InlineData("Arr:KappaMin", "1e400")]
    [InlineData("Arr:RequireFleiss", "khong")]
    [InlineData("Arr:UseCiLowerBound", "true")]
    [InlineData("RequireExecutor", "x")]
    [InlineData("Grr:AllowedAlgorithmVersions", "crossed-random-effects-1.1")]
    [InlineData("Grr:AllowedAlgorithmVersions:0", "crossed-random-effects-1.0")]
    [InlineData("Grr:AllowedAlgorithmVersions:0", "")]
    [InlineData("Grr:AllowedAlgorithmVersions:x", "crossed-random-effects-1.1")]
    [InlineData("Arr:AllowedAlgorithmVersions:0", "attribute-agreement-1.0")]
    [InlineData("Arr:AllowedAlgorithmVersions", "attribute-agreement-1.1")]
    [InlineData("Grr:AllowConditonal", "true")]
    [InlineData("Grr:MinParts:0", "10")]
    [InlineData("Enabled", "true")]
    [InlineData("Grr", "true")]
    public void InvalidValue_Throws_NamingKey_WithoutValue(string key, string value)
    {
        var e = Assert.Throws<QrCriteriaConfigurationException>(() => Parse((key, value)));
        // Phần tử danh sách sai giá trị: lỗi nêu khóa của danh sách (…:AllowedAlgorithmVersions).
        var named = key.EndsWith(":0", StringComparison.Ordinal) && key.Contains("AllowedAlgorithmVersions", StringComparison.Ordinal) ? key[..^2] : key;
        Assert.Contains($"'Qr:Criteria:{named}'", e.Message, StringComparison.OrdinalIgnoreCase);
        if (value.Length > 2 && !key.Contains("AllowedAlgorithmVersions", StringComparison.Ordinal))
            Assert.DoesNotContain(value, e.Message, StringComparison.Ordinal);
        Assert.NotEmpty(e.Errors);
        Assert.IsAssignableFrom<InvalidOperationException>(e);
    }

    [Fact]
    public void Lists_DuplicatesOrBadEntries_Rejected_AndOrderedByIndex()
    {
        Assert.Throws<QrCriteriaConfigurationException>(() => Parse(("Grr:AllowedAlgorithmVersions:0", "crossed-random-effects-1.1"),
            ("Grr:AllowedAlgorithmVersions:1", "crossed-random-effects-1.1")));
        var e = Assert.Throws<QrCriteriaConfigurationException>(() => Parse(("Grr:MinParts", "1"), ("Arr:Enabled", "true")));
        Assert.Equal(2, e.Errors.Count); // gom mọi lỗi
        Assert.Empty(new QrCriteriaOptions { Grr = new() { AllowedAlgorithmVersions = ["crossed-random-effects-1.1"] } }.Validate());
        Assert.Single(new QrCriteriaOptions { Grr = new() { AllowedAlgorithmVersions = [] } }.Validate());
        Assert.Single(new QrCriteriaOptions { Arr = new() { AllowedAlgorithmVersions = null! } }.Validate());
        Assert.Single(new QrCriteriaOptions { Grr = null! }.Validate());
    }

    /// <summary>Bật nhánh AR&amp;R chỉ được trong kiểm thử (dựng trực tiếp); <see cref="QrCriteriaOptions.ValidateDeployment"/> từ chối.</summary>
    [Fact]
    public void ArrEnabled_AllowedForServiceInTests_RejectedForDeployment()
    {
        var enabled = new QrCriteriaOptions { Arr = new() { Enabled = true } };
        Assert.Empty(enabled.Validate());
        Assert.Contains(enabled.ValidateDeployment(), m => m.Contains("'Qr:Criteria:Arr:Enabled'", StringComparison.Ordinal));
        Assert.True(new QrEligibilityService(enabled).Options.Arr.Enabled);
        Assert.Throws<QrCriteriaConfigurationException>(() => new QrEligibilityService(new QrCriteriaOptions { Arr = new() { UseCiLowerBound = true } }));
        Assert.Throws<QrCriteriaConfigurationException>(() => new QrEligibilityService(new QrCriteriaOptions { Grr = new() { MinParts = 0 } }));
        Assert.Throws<ArgumentNullException>(() => new QrEligibilityService(null!));
    }

    /// <summary>Đăng ký DI (Infrastructure): mặc định khi không có khóa; giá trị cấu hình được đọc; cấu hình sai dừng khi dựng dịch vụ.</summary>
    [Fact]
    public void Infrastructure_RegistersOptionsAndService_FromConfiguration()
    {
        using var defaults = new ServiceCollection().AddAnalyzerInfrastructure(Config(), "Testing").BuildServiceProvider();
        var service = defaults.GetRequiredService<QrEligibilityService>();
        Assert.Same(defaults.GetRequiredService<QrCriteriaOptions>(), service.Options);
        Assert.Equal(QrCriteriaFingerprint.Compute(QrCriteriaOptions.Default), service.ConfigFingerprint);
        Assert.Same(service, defaults.GetRequiredService<QrEligibilityService>());

        using var custom = new ServiceCollection().AddAnalyzerInfrastructure(Config(("Qr:Criteria:Grr:ToleranceGate", "false")), "Testing")
            .BuildServiceProvider();
        Assert.False(custom.GetRequiredService<QrEligibilityService>().Options.Grr.ToleranceGate);

        var e = Assert.Throws<QrCriteriaConfigurationException>(() =>
            new ServiceCollection().AddAnalyzerInfrastructure(Config(("Qr:Criteria:Grr:MinParts", "7777")), "Testing"));
        Assert.Contains("'Qr:Criteria:Grr:MinParts'", e.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("7777", e.Message, StringComparison.Ordinal);
        // Khóa Qr:* khác (TASK-044+) không thuộc Qr:Criteria nên không bị đọc ở đây.
        using var other = new ServiceCollection().AddAnalyzerInfrastructure(Config(("Qr:Enabled", "false"), ("Qr:Label:WidthMm", "50")), "Testing")
            .BuildServiceProvider();
        Assert.NotNull(other.GetRequiredService<QrEligibilityService>());
    }

    /// <summary>Ứng dụng thật (Kestrel, Production): cấu hình sai dừng khởi động, thông điệp nêu tên khóa, không in giá trị.</summary>
    [Theory]
    [InlineData("Qr:Criteria:Grr:MinParts", "7777")]
    [InlineData("Qr:Criteria:Arr:Enabled", "true")]
    [InlineData("Qr:Criteria:Grr:AllowConditonal", "true")]
    public async Task InvalidSetting_StopsStartup_NamingKey(string key, string value)
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => WebAppProcess.StartAsync(["--" + key, value]));
        Assert.Contains($"'{key}'", error.Message, StringComparison.Ordinal);
        if (value == "7777") Assert.DoesNotContain("7777", error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// TASK-044 QS-43-1: lỗi phạm vi (<c>Validate</c>), lỗi triển khai và khóa lạ được báo trong cùng một lần: <c>Grr:MinParts=1</c> +
    /// <c>Arr:KappaMin=2</c> + khóa <c>Zzz</c> → đủ 3 lỗi, mỗi lỗi nêu đúng tên khóa, không in giá trị.
    /// </summary>
    [Fact]
    public void QS43_1_RangeErrors_AndUnknownKey_AreReportedTogether()
    {
        var e = Assert.Throws<QrCriteriaConfigurationException>(() => Parse(("Grr:MinParts", "1"), ("Arr:KappaMin", "2"), ("Zzz", "x")));
        Assert.Equal(3, e.Errors.Count);
        Assert.Single(e.Errors, x => x.Contains("'Qr:Criteria:Grr:MinParts'", StringComparison.Ordinal));
        Assert.Single(e.Errors, x => x.Contains("'Qr:Criteria:Arr:KappaMin'", StringComparison.Ordinal));
        Assert.Single(e.Errors, x => x.Contains("'Qr:Criteria:Zzz'", StringComparison.Ordinal));
        // Lỗi cú pháp của một khóa không bị báo lặp thêm lỗi phạm vi của cùng khóa.
        var syntax = Assert.Throws<QrCriteriaConfigurationException>(() => Parse(("Grr:MinParts", "abc"), ("Arr:Enabled", "true")));
        Assert.Equal(2, syntax.Errors.Count);
        Assert.Single(syntax.Errors, x => x.Contains("'Qr:Criteria:Grr:MinParts'", StringComparison.Ordinal));
        Assert.DoesNotContain("abc", syntax.Message, StringComparison.Ordinal);
    }

    /// <summary>TASK-044 QS-43-2: khóa lạ dưới <c>Qr:Criteria:*</c> bị báo kể cả khi giá trị rỗng (<c>Qr__Criteria__Grr__AllowConditonal=</c>).</summary>
    [Theory]
    [InlineData("Grr:AllowConditonal", "")]
    [InlineData("Grr:AllowConditonal", "   ")]
    [InlineData("Arr:KapaMin", "")]
    [InlineData("RequireExecuter", "")]
    public void QS43_2_UnknownKey_WithEmptyValue_IsReported(string key, string value)
    {
        var e = Assert.Throws<QrCriteriaConfigurationException>(() => Parse((key, value)));
        Assert.Contains(e.Errors, x => x.Contains($"'Qr:Criteria:{key}'", StringComparison.Ordinal));
        // Khóa đúng với giá trị rỗng vẫn là mặc định (không đổi hành vi TASK-043).
        Assert.Equal(QrCriteriaFingerprint.Compute(QrCriteriaOptions.Default),
            QrCriteriaFingerprint.Compute(Parse(("Grr:AllowConditional", value))));
    }

    [Fact]
    public void QS43_2_UnknownKey_WithEmptyValue_StopsStartup()
    {
        var error = Assert.Throws<QrCriteriaConfigurationException>(() =>
            new ServiceCollection().AddAnalyzerInfrastructure(Config(("Qr:Criteria:Grr:AllowConditonal", "")), "Testing"));
        Assert.Contains("'Qr:Criteria:Grr:AllowConditonal'", error.Message, StringComparison.Ordinal);
    }
}
