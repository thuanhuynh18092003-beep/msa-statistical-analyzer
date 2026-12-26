using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MSA.Analyzer.Core.Qr;

namespace MSA.Analyzer.Tests.Task043;

/// <summary>
/// TASK-043 AC-QR-03 (QR-PASS-CRITERIA v1.1 §5.3): dấu vân tay = SHA-256 của JSON chuẩn hóa (khóa sắp xếp, số invariant). Đổi bất kỳ tham số
/// nào thì đổi; cùng cấu hình thì trùng byte giữa các lần chạy và các tiến trình (giá trị vàng viết thẳng, tính độc lập bằng
/// <c>sha256sum</c>/<c>certutil</c> trên chuỗi JSON viết tay; mỗi lượt <c>dotnet test</c> là một tiến trình riêng).
/// </summary>
public sealed class QrCriteriaFingerprintTests
{
    public const string DefaultCanonicalJson =
        "{\"Arr\":{\"AllowConditional\":false,\"AllowedAlgorithmVersions\":[\"attribute-agreement-1.1\"],\"Enabled\":false,\"KappaMin\":0.75," +
        "\"MinAppraisers\":2,\"MinParts\":10,\"MinTrials\":2,\"RequireFleiss\":true,\"UseCiLowerBound\":false}," +
        "\"Grr\":{\"AllowConditional\":false,\"AllowedAlgorithmVersions\":[\"crossed-random-effects-1.1\"],\"MinOperators\":2,\"MinParts\":10," +
        "\"MinTrials\":2,\"RequireTolerance\":false,\"ToleranceGate\":true}}";

    public const string DefaultFingerprint = "00f2e3a2e7c94ca60cbc0ee9553095a5ab8b89c901daa82384085e286632fc65";

    [Fact]
    public void Default_IsGoldenValue()
    {
        Assert.Equal(DefaultCanonicalJson, QrCriteriaFingerprint.CanonicalJson(QrCriteriaOptions.Default));
        Assert.Equal(DefaultFingerprint, QrCriteriaFingerprint.Compute(QrCriteriaOptions.Default));
        Assert.Equal(DefaultFingerprint, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(DefaultCanonicalJson))));
        Assert.Equal(DefaultFingerprint, new QrEligibilityService().ConfigFingerprint);
        Assert.Equal(DefaultFingerprint, new QrEligibilityService(QrCriteriaOptions.FromConfiguration([])).ConfigFingerprint);
    }

    [Fact]
    public void Keys_AreSortedOrdinal_AtEveryLevel_AndCoverEveryCriteriaParameter()
    {
        using var doc = JsonDocument.Parse(QrCriteriaFingerprint.CanonicalJson(QrCriteriaOptions.Default));
        void Check(JsonElement e)
        {
            if (e.ValueKind != JsonValueKind.Object) return;
            var names = e.EnumerateObject().Select(p => p.Name).ToArray();
            Assert.Equal(names.Order(StringComparer.Ordinal), names);
            foreach (var p in e.EnumerateObject()) Check(p.Value);
        }
        Check(doc.RootElement);
        // Đúng bộ tham số [CRIT] §3.3 và §4.4 (tên thuộc tính của hai record tùy chọn).
        Assert.Equal(typeof(QrGrrCriteriaOptions).GetProperties().Select(p => p.Name).Order(StringComparer.Ordinal),
            doc.RootElement.GetProperty("Grr").EnumerateObject().Select(p => p.Name));
        Assert.Equal(typeof(QrArrCriteriaOptions).GetProperties().Select(p => p.Name).Order(StringComparer.Ordinal),
            doc.RootElement.GetProperty("Arr").EnumerateObject().Select(p => p.Name));
        Assert.Equal(["Arr", "Grr"], doc.RootElement.EnumerateObject().Select(p => p.Name));
    }

    public static TheoryData<string> Changes() => new(ChangeSet.Keys);

    private static readonly IReadOnlyDictionary<string, Func<QrCriteriaOptions, QrCriteriaOptions>> ChangeSet =
        new Dictionary<string, Func<QrCriteriaOptions, QrCriteriaOptions>>
        {
            ["Grr.AllowConditional"] = o => o with { Grr = o.Grr with { AllowConditional = true } },
            ["Grr.ToleranceGate"] = o => o with { Grr = o.Grr with { ToleranceGate = false } },
            ["Grr.RequireTolerance"] = o => o with { Grr = o.Grr with { RequireTolerance = true } },
            ["Grr.MinParts"] = o => o with { Grr = o.Grr with { MinParts = 11 } },
            ["Grr.MinOperators"] = o => o with { Grr = o.Grr with { MinOperators = 3 } },
            ["Grr.MinTrials"] = o => o with { Grr = o.Grr with { MinTrials = 3 } },
            ["Grr.AllowedAlgorithmVersions"] = o => o with { Grr = o.Grr with { AllowedAlgorithmVersions = ["crossed-random-effects-1.1", "x"] } },
            ["Arr.Enabled"] = o => o with { Arr = o.Arr with { Enabled = true } },
            ["Arr.AllowConditional"] = o => o with { Arr = o.Arr with { AllowConditional = true } },
            ["Arr.MinParts"] = o => o with { Arr = o.Arr with { MinParts = 50 } },
            ["Arr.MinTrials"] = o => o with { Arr = o.Arr with { MinTrials = 3 } },
            ["Arr.MinAppraisers"] = o => o with { Arr = o.Arr with { MinAppraisers = 3 } },
            ["Arr.KappaMin"] = o => o with { Arr = o.Arr with { KappaMin = 0.7500000000000001 } },
            ["Arr.RequireFleiss"] = o => o with { Arr = o.Arr with { RequireFleiss = false } },
            ["Arr.UseCiLowerBound"] = o => o with { Arr = o.Arr with { UseCiLowerBound = true } },
            ["Arr.AllowedAlgorithmVersions"] = o => o with { Arr = o.Arr with { AllowedAlgorithmVersions = ["attribute-agreement-1.0"] } },
        };

    [Theory]
    [MemberData(nameof(Changes))]
    public void ChangingAnyParameter_ChangesFingerprint(string parameter)
    {
        var changed = ChangeSet[parameter](QrCriteriaOptions.Default);
        Assert.NotEqual(DefaultFingerprint, QrCriteriaFingerprint.Compute(changed));
        Assert.Equal(QrCriteriaFingerprint.Compute(changed), QrCriteriaFingerprint.Compute(ChangeSet[parameter](QrCriteriaOptions.Default)));
    }

    [Fact]
    public void AllSingleChanges_GiveDistinctFingerprints_AndCoverEveryParameter()
    {
        var all = ChangeSet.Values.Select(f => QrCriteriaFingerprint.Compute(f(QrCriteriaOptions.Default))).Append(DefaultFingerprint).ToArray();
        Assert.Equal(all.Length, all.Distinct().Count());
        Assert.Equal(typeof(QrGrrCriteriaOptions).GetProperties().Length + typeof(QrArrCriteriaOptions).GetProperties().Length, ChangeSet.Count);
    }

    [Fact]
    public void ProcessParameter_RequireExecutor_IsNotPartOfFingerprint()
    {
        Assert.Equal(DefaultFingerprint, QrCriteriaFingerprint.Compute(QrCriteriaOptions.Default with { RequireExecutor = false }));
        Assert.DoesNotContain("RequireExecutor", QrCriteriaFingerprint.CanonicalJson(QrCriteriaOptions.Default), StringComparison.Ordinal);
    }

    [Fact]
    public void ListOrder_And_NegativeZero_AreCanonical()
    {
        var ab = QrCriteriaOptions.Default with { Grr = QrCriteriaOptions.Default.Grr with { AllowedAlgorithmVersions = ["a", "b"] } };
        var ba = QrCriteriaOptions.Default with { Grr = QrCriteriaOptions.Default.Grr with { AllowedAlgorithmVersions = ["b", "a"] } };
        Assert.Equal(QrCriteriaFingerprint.Compute(ab), QrCriteriaFingerprint.Compute(ba));
        var zero = QrCriteriaOptions.Default with { Arr = QrCriteriaOptions.Default.Arr with { KappaMin = 0.0 } };
        var negativeZero = QrCriteriaOptions.Default with { Arr = QrCriteriaOptions.Default.Arr with { KappaMin = -0.0 } };
        Assert.Equal(QrCriteriaFingerprint.CanonicalJson(zero), QrCriteriaFingerprint.CanonicalJson(negativeZero));
        Assert.Contains("\"KappaMin\":0,", QrCriteriaFingerprint.CanonicalJson(zero), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("vi-VN")]
    [InlineData("de-DE")]
    [InlineData("fr-FR")]
    [InlineData("ar-SA")]
    [InlineData("tr-TR")]
    [InlineData("")]
    public void Fingerprint_IsCultureInvariant(string culture)
    {
        var saved = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
            Assert.Equal(DefaultFingerprint, QrCriteriaFingerprint.Compute(QrCriteriaOptions.Default));
            var half = QrCriteriaOptions.Default with { Arr = QrCriteriaOptions.Default.Arr with { KappaMin = 0.5 } };
            Assert.Contains("\"KappaMin\":0.5,", QrCriteriaFingerprint.CanonicalJson(half), StringComparison.Ordinal);
            Assert.Equal(0.8, QrCriteriaOptions.FromConfiguration([new("Arr:KappaMin", "0.8")]).Arr.KappaMin);
        }
        finally
        {
            (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = saved;
        }
    }

    [Fact]
    public void EveryResult_CarriesCriteriaVersionAndFingerprintOfItsService()
    {
        var changed = new QrEligibilityService(QrCriteriaOptions.Default with { Grr = QrCriteriaOptions.Default.Grr with { ToleranceGate = false } });
        var (study, run, _) = QrFixtures.BuildGrr(QrFixtures.Grr("G-P1"));
        var r = changed.EvaluateGrr(study, run);
        Assert.Equal("QR-PASS-CRITERIA v1.1", r.CriteriaVersion);
        Assert.Equal(changed.ConfigFingerprint, r.ConfigFingerprint);
        Assert.NotEqual(DefaultFingerprint, r.ConfigFingerprint);
        Assert.Equal(DefaultFingerprint, new QrEligibilityService().EvaluateArr(null, null).ConfigFingerprint);
    }
}
