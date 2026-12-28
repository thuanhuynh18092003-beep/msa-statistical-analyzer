using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using MSA.Analyzer.Core.ARR;
using MSA.Analyzer.Core.GRR;
using MSA.Analyzer.Core.Qr;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Qr;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Tests.Task043;

namespace MSA.Analyzer.Tests.DevFix086;

/// <summary>
/// BUG-085, QR-PASS-CRITERIA v1.3 §5.1.1 và §9.4 S-8..S-12: thứ tự QR-C-04/QR-C-05 khi payload hỏng, qua đúng đường đọc payload của khối "Tem QR"
/// (<see cref="QrRunEvaluator"/>), và ở mức hàm quyết định.
/// </summary>
public sealed class DevFix086QrTests
{
    private const string OldGrr = "crossed-random-effects-1.0", OldArr = "attribute-agreement-1.0";

    internal static string GrrPayload(string name = "G-P1")
    {
        var (_, run, statistics) = QrFixtures.BuildGrr(QrFixtures.Grr(name));
        return JsonSerializer.Serialize(new GrrAnalysisSnapshot("ANOVA", run.Parts, run.Operators, run.Trials, run.Parts * run.Operators * run.Trials,
            run.Lsl, run.Usl, "mm", GrrResult.SpecificationVersion, statistics, run.Classification!));
    }

    internal static string ArrPayload(string file = "A-P1_all_correct") => JsonSerializer.Serialize(QrFixtures.BuildArr(file).Statistics);

    internal static string Edit(string payload, Action<JsonObject> edit)
    {
        var root = JsonNode.Parse(payload)!.AsObject();
        edit(root);
        return root.ToJsonString();
    }

    internal static (QrEligibilityOutcome Outcome, string Codes) Evaluate(StudyType type, string payload, string algorithm, bool archived = false,
        bool historical = false, bool arrEnabled = true, string? executor = "u-nguoi-chay")
    {
        var token = Guid.NewGuid();
        var context = new QrRunContext(Guid.NewGuid(), "ST-086", type, archived, historical ? Guid.NewGuid() : token, Guid.NewGuid(), token, algorithm,
            DateTime.UtcNow, executor, payload, 0, null);
        // Evaluate không đọc CSDL.
        var evaluation = new QrRunEvaluator(null!, QrFixtures.Service(arrEnabled: arrEnabled), NullLogger.Instance).Evaluate(context);
        Assert.Equal(evaluation.Codes.Select(QrRuleCodes.Describe), evaluation.Reasons);
        return (evaluation.Result.Outcome, string.Join(",", evaluation.Codes));
    }

    public static TheoryData<string> Broken => ["{}", "không phải JSON", "thiếu StudyVariationRatio", "thiếu SpecificationVersion", "Statistics null"];

    private static string Break(string kind) => kind switch
    {
        "thiếu StudyVariationRatio" => Edit(GrrPayload(), r => r["Statistics"]!["Components"]![0]!.AsObject().Remove("StudyVariationRatio")),
        "thiếu SpecificationVersion" => Edit(GrrPayload(), r => r.Remove("SpecificationVersion")),
        "Statistics null" => Edit(GrrPayload(), r => r["Statistics"] = null),
        "không phải JSON" => "x",
        _ => kind
    };

    /// <summary>S-8, S-9, S-11: đúng một mã; thuật toán không được phép, Study lưu trữ và run lịch sử vẫn xét trước payload.</summary>
    [Theory]
    [MemberData(nameof(Broken))]
    public void Grr_UnreadablePayload_IsIntegrity_UnlessEarlierRuleDecides(string kind)
    {
        var payload = Break(kind);
        Assert.Equal((QrEligibilityOutcome.NotEvaluated, QrRuleCodes.Integrity), Evaluate(StudyType.Grr, payload, GrrResult.AlgorithmVersion));
        Assert.Equal((QrEligibilityOutcome.NotEligible, QrRuleCodes.Algorithm), Evaluate(StudyType.Grr, payload, OldGrr));
        foreach (var algorithm in new[] { GrrResult.AlgorithmVersion, OldGrr })
        {
            Assert.Equal((QrEligibilityOutcome.NotEligible, QrRuleCodes.Archived), Evaluate(StudyType.Grr, payload, algorithm, archived: true));
            Assert.Equal((QrEligibilityOutcome.NotEligible, QrRuleCodes.Historical), Evaluate(StudyType.Grr, payload, algorithm, historical: true));
        }
        // Mã quy trình vẫn nối thêm sau mã của hàm quyết định.
        Assert.Equal((QrEligibilityOutcome.NotEvaluated, QrRuleCodes.Integrity + "," + QrRuleCodes.ProcessNoExecutor),
            Evaluate(StudyType.Grr, payload, GrrResult.AlgorithmVersion, executor: null));
    }

    /// <summary>S-10 và đối chứng: payload đọc được thì phiên bản đặc tả khác vẫn là QR-C-ALGO; run lành giữ kết quả, kể cả khi thuật toán cũ.</summary>
    [Fact]
    public void Grr_ReadablePayload_KeepsAlgorithmRule()
    {
        Assert.Equal((QrEligibilityOutcome.Eligible, QrRuleCodes.GrrPass), Evaluate(StudyType.Grr, GrrPayload(), GrrResult.AlgorithmVersion));
        Assert.Equal((QrEligibilityOutcome.NotEligible, QrRuleCodes.Algorithm), Evaluate(StudyType.Grr, GrrPayload(), OldGrr));
        var otherSpecification = Edit(GrrPayload(), r => r["SpecificationVersion"] = "SPEC-GRR-ANOVA v1.1");
        Assert.Equal((QrEligibilityOutcome.NotEligible, QrRuleCodes.Algorithm), Evaluate(StudyType.Grr, otherSpecification, GrrResult.AlgorithmVersion));
    }

    /// <summary>S-12.</summary>
    [Theory]
    [InlineData("{}")]
    [InlineData("x")]
    public void Arr_UnreadablePayload_FollowsTheSameOrder(string payload)
    {
        Assert.Equal((QrEligibilityOutcome.NotEvaluated, QrRuleCodes.Integrity), Evaluate(StudyType.Arr, payload, AttributeResult.AlgorithmVersion));
        Assert.Equal((QrEligibilityOutcome.NotEligible, QrRuleCodes.Algorithm), Evaluate(StudyType.Arr, payload, OldArr));
        foreach (var algorithm in new[] { AttributeResult.AlgorithmVersion, OldArr })
            Assert.Equal((QrEligibilityOutcome.NotEvaluated, QrRuleCodes.ArrSpecMissing), Evaluate(StudyType.Arr, payload, algorithm, arrEnabled: false));
        Assert.Equal((QrEligibilityOutcome.Eligible, QrRuleCodes.ArrPass), Evaluate(StudyType.Arr, ArrPayload(), AttributeResult.AlgorithmVersion));
    }

    /// <summary>Hàm Core: "không đọc được" là Statistics hoặc Classification null; đủ cả hai mà phiên bản đặc tả null hoặc khác thì là QR-C-ALGO, xét trước giá trị.</summary>
    [Fact]
    public void Core_StepsOneToFour_InOrder()
    {
        var (study, run, statistics) = QrFixtures.BuildGrr(QrFixtures.Grr("G-P1"));
        string Rule(QrGrrRunInput input) => Assert.Single(QrFixtures.Service().EvaluateGrr(study, input).RuleCodes);
        var infinite = run with { Statistics = statistics with { GrrRatio = double.NaN } };
        foreach (var unreadable in new[] { run with { Statistics = null }, run with { Classification = null } })
        foreach (var specification in new[] { null, "SPEC-GRR-ANOVA v1.1", GrrResult.SpecificationVersion })
        {
            Assert.Equal(QrRuleCodes.Integrity, Rule(unreadable with { SpecificationVersion = specification }));
            Assert.Equal(QrRuleCodes.Algorithm, Rule(unreadable with { SpecificationVersion = specification, AlgorithmVersion = OldGrr }));
        }
        foreach (var specification in new[] { null, "SPEC-GRR-ANOVA v1.1" })
        {
            Assert.Equal(QrRuleCodes.Algorithm, Rule(run with { SpecificationVersion = specification }));
            Assert.Equal(QrRuleCodes.Algorithm, Rule(infinite with { SpecificationVersion = specification }));
        }
        Assert.Equal(QrRuleCodes.Integrity, Rule(infinite));
        // §5.3: v1.3 giữ phiên bản tiêu chí và dấu vân tay mặc định.
        Assert.Equal("QR-PASS-CRITERIA v1.1", new QrEligibilityService().CriteriaVersion);
        Assert.Matches("^00f2e3a2.*fc65$", new QrEligibilityService().ConfigFingerprint);
    }
}
