using System.Globalization;
using System.Text.Json;
using MSA.Analyzer.Core.ARR;
using MSA.Analyzer.Core.GRR;
using MSA.Analyzer.Core.Models;
using MSA.Analyzer.Core.Qr;
using MSA.Analyzer.Core.Studies;

namespace MSA.Analyzer.Tests.Task043;

/// <summary>
/// TASK-043: nạp dữ liệu chuẩn QR-PASS-CRITERIA v1.1 §9 (17 CSV + <c>expected_results.json</c> do script độc lập <c>qr_reference.js</c> sinh)
/// và dựng đầu vào cho <see cref="QrEligibilityService"/> từ bộ tính Core đã duyệt, như harness <c>app_core_harness</c> của msa-statistician.
/// </summary>
internal static class QrFixtures
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static string Directory => Path.Combine(AppContext.BaseDirectory, "Task043", "Fixtures");
    public static string HeightgauPath => Path.Combine(AppContext.BaseDirectory, "Heightgau.csv");

    public static readonly Lazy<JsonDocument> Expected =
        new(() => JsonDocument.Parse(File.ReadAllText(Path.Combine(Directory, "expected_results.json"))));

    /// <summary>Ca GR&amp;R §9.3: tên ca, tệp, LSL/USL, khóa trong <c>expected_results.json</c>.</summary>
    public sealed record GrrCase(string Name, string File, decimal? Lsl, decimal? Usl, string JsonKey);

    public static readonly IReadOnlyList<GrrCase> GrrCases =
    [
        new("G-HG", "", 0.32m, 0.42m, "G-HG"),
        new("G-P1", "G-P1_passed.csv", null, null, "G-P1 (không LSL/USL)"),
        new("G-P1-T1", "G-P1_passed.csv", 9.8m, 10.2m, "G-P1-T1 LSL 9.8 USL 10.2"),
        new("G-P1-T2", "G-P1_passed.csv", 9.9m, 10.1m, "G-P1-T2 LSL 9.9 USL 10.1"),
        new("G-P1-T3", "G-P1_passed.csv", 9.95m, 10.05m, "G-P1-T3 LSL 9.95 USL 10.05"),
        new("G-C1", "G-C1_cpassed.csv", null, null, "G-C1"),
        new("G-N5", "G-N5_ndc_lt5.csv", null, null, "G-N5 noiseAmp=1"),
        new("G-NE1", "G-NE1_constant.csv", null, null, "G-NE1 hằng số"),
        new("G-NE2", "G-NE2_sdgrr_zero.csv", null, null, "G-NE2 SD_GRR=0"),
    ];

    public static GrrCase Grr(string name) => GrrCases.Single(x => x.Name == name);

    public static GrrMeasurement[] ReadGrr(string path) => File.ReadLines(path).Skip(1).Where(l => l.Length > 0)
        .Select(l => l.Split(',').Select(f => f.Trim('"')).ToArray())
        .Select(x => new GrrMeasurement(x[0], x[1], int.Parse(x[2], Inv), double.Parse(x[3], Inv))).ToArray();

    public static string GrrPath(GrrCase c) => c.File.Length == 0 ? HeightgauPath : Path.Combine(Directory, c.File);

    /// <summary>Study hiện hành, chưa lưu trữ, cùng loại; run dựng từ bộ tính GR&amp;R và phân loại đã duyệt (giá trị thô).</summary>
    public static (QrStudyState Study, QrGrrRunInput Run, GrrResult Statistics) BuildGrr(GrrCase c)
    {
        var rows = ReadGrr(GrrPath(c));
        var statistics = new GrrAnovaCalculator().Calculate(rows, (double?)c.Lsl, (double?)c.Usl);
        var classification = new GrrAcceptanceClassificationService().Classify(new(statistics.GrrRatio, statistics.NdcRaw));
        var studyId = Guid.NewGuid();
        var token = Guid.NewGuid();
        var run = new QrGrrRunInput(Guid.NewGuid(), studyId, token, GrrResult.AlgorithmVersion, GrrResult.SpecificationVersion,
            rows.Select(x => x.Part).Distinct().Count(), rows.Select(x => x.Appraiser).Distinct().Count(),
            rows.Select(x => x.Trial).Distinct().Count(), c.Lsl, c.Usl, statistics, classification);
        return (new QrStudyState(studyId, StudyType.Grr, false, token), run, statistics);
    }

    public static IReadOnlyList<string> ArrFiles() => System.IO.Directory.GetFiles(Directory, "A-*.csv")
        .Select(Path.GetFileNameWithoutExtension).Order(StringComparer.Ordinal).ToArray()!;

    /// <summary>Tên ca trong JSON: phần trước dấu "_" (A-P1_all_correct → A-P1).</summary>
    public static string ArrCaseName(string file) => file[..file.IndexOf('_')];

    public static AttributeAssessment[] ReadArr(string file) => File.ReadLines(Path.Combine(Directory, file + ".csv")).Skip(1)
        .Where(l => l.Length > 0).Select(l => l.Split(','))
        .Select(x => new AttributeAssessment(x[0], x[1], int.Parse(x[2], Inv), x[3] == "OK", x[4] == "" ? null : x[4] == "OK")).ToArray();

    public static (QrStudyState Study, QrArrRunInput Run, AttributeResult Statistics) BuildArr(string file)
    {
        var statistics = new AttributeAgreementCalculator().Calculate(ReadArr(file));
        var studyId = Guid.NewGuid();
        var token = Guid.NewGuid();
        return (new QrStudyState(studyId, StudyType.Arr, false, token),
            new QrArrRunInput(Guid.NewGuid(), studyId, token, AttributeResult.AlgorithmVersion, statistics), statistics);
    }

    public static QrEligibilityService Service(bool allowConditional = false, bool arrEnabled = true, Func<QrCriteriaOptions, QrCriteriaOptions>? change = null)
    {
        var options = new QrCriteriaOptions
        {
            Grr = new QrGrrCriteriaOptions { AllowConditional = allowConditional },
            Arr = new QrArrCriteriaOptions { Enabled = arrEnabled, AllowConditional = allowConditional }
        };
        return new QrEligibilityService(change is null ? options : change(options));
    }
}
